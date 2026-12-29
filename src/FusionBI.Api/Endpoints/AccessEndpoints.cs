using FusionBI.Api.Infrastructure;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Access;
using FusionBI.Application.Uploads;
using FusionBI.Application.Catalog;
using FusionBI.Application.Users;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Users;

namespace FusionBI.Api.Endpoints;

/// <summary>角色裡的一個工具：同一個工具可能拆成好幾個資料集（例如 Tableau 的每個資料來源）。</summary>
public sealed record AccessTool(string Tool, IReadOnlyList<string> Datasets);

public sealed record AccessSource(string Id, string Name, string Kind, bool BuiltIn, bool Loading, string? Error, IReadOnlyList<AccessTool> Tools);

public sealed record AccessUser(string Id, string DisplayName, string Username, UserRole Role, bool Disabled,
    string? Email = null, string? ExternalProvider = null, DateTimeOffset? CreatedAt = null, DateTimeOffset? LastLoginAt = null);

public sealed record AccessOverview(IReadOnlyList<AccessRole> Roles, IReadOnlyList<AccessSource> Sources, IReadOnlyList<AccessUser> Users);

/// <summary>
/// 角色與工具權限（RBAC）：系統管理員與工具管理員可以新增角色、把使用者加進角色、勾選角色能用哪些工具。
/// 看不到連線網址、參數與金鑰；新增連線與工具仍然只有系統管理員能做。
/// </summary>
public sealed record AccessImportApplyRequest(List<AccessImportRow> Rows, bool CreateAccounts);

public sealed record CreatedAccount(string Username, string DisplayName, string Password);

public sealed record AccessImportResult(AccessSettings Access, IReadOnlyList<CreatedAccount> Created, IReadOnlyList<string> Skipped);

public static class AccessEndpoints
{
    public static RouteGroupBuilder MapAccessEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/access").WithTags("Access").RequireAuthorization(Policies.AccessAdmin);

        g.MapGet("/", async (ISettingsStore settings, CatalogService catalog, IUserStore users, bool? refresh, CancellationToken ct) =>
        {
            var s = await settings.GetAsync(ct);
            var cat = await catalog.GetAsync(refresh ?? false, ct, allTools: true);
            var byId = s.Sources.ToDictionary(x => x.Id);
            var sources = cat.Sources
                .Where(c => byId.ContainsKey(c.SourceId)) // 不含上傳的資料集（有自己的分享設定）
                .Select(c => new AccessSource(c.SourceId, c.SourceName, byId[c.SourceId].Kind.ToString(), byId[c.SourceId].BuiltIn, c.Loading, c.Error,
                    c.Datasets.GroupBy(d => d.FetchTool).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(x => new AccessTool(x.Key, x.Select(d => d.Name).ToList())).ToList()))
                .ToList();
            var people = (await users.ListAsync(ct))
                .Select(u => new AccessUser(u.Id, string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName, u.Username, u.Role, u.Disabled,
                    u.Email ?? (u.Username.Contains('@') ? u.Username : null), u.ExternalProvider, u.CreatedAt, u.LastLoginAt))
                .OrderBy(u => u.DisplayName, StringComparer.CurrentCulture).ToList();
            return new AccessOverview(s.Access?.Roles ?? [], sources, people);
        });

        g.MapPut("/", async (AccessSettings body, ISettingsStore settings, IUserStore users, ILoggerFactory log, HttpContext http, CancellationToken ct) =>
        {
            var errors = AccessRules.Validate(body);
            if (errors.Count > 0) return Validation.Problem(errors);

            // 不存在的使用者不保留；角色 Id 由伺服器產生
            var known = (await users.ListAsync(ct)).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in body.Roles)
            {
                r.Members = r.Members.Where(known.Contains).ToList();
                if (string.IsNullOrWhiteSpace(r.Id) || !System.Text.RegularExpressions.Regex.IsMatch(r.Id, "^[a-z0-9-]{1,40}$") || !taken.Add(r.Id))
                {
                    r.Id = "role-" + Guid.NewGuid().ToString("N")[..10];
                    taken.Add(r.Id);
                }
            }

            var s = await settings.GetAsync(ct);
            s.Access = new AccessSettings { Roles = body.Roles };
            await settings.SaveAsync(s, ct);
            log.CreateLogger("FusionBI.Access").LogInformation("{User} 更新角色與工具權限：{Count} 個角色",
                http.User.Identity?.Name, body.Roles.Count);
            return Results.Ok(s.Access);
        });

        // ---- 匯入組織成員（CSV / Excel）：先預覽，再套用 ----
        g.MapGet("/import/template", () =>
            Results.File(System.Text.Encoding.UTF8.GetBytes(AccessImport.TemplateCsv), "text/csv; charset=utf-8", "角色成員範本.csv"));

        g.MapPost("/import/preview", async (HttpRequest request, ISettingsStore settings, IUserStore users, CancellationToken ct) =>
        {
            // 自訂標頭：確認是 App 自己送的表單（跨站表單帶不了）
            if (!request.Headers.ContainsKey("X-FusionBI-Upload")) return Results.BadRequest(new { detail = "缺少上傳標頭。" });
            if (!request.HasFormContentType) return Results.BadRequest(new { detail = "請用表單上傳檔案。" });
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Results.BadRequest(new { detail = "沒有收到檔案。" });
            if (file.Length > 10 * 1024 * 1024) return Validation.Problem(["名單檔案最大 10 MB。"]);
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var (rows, warnings) = AccessImport.Parse(TabularFileReader.Read(ms.ToArray(), file.FileName));
            var s = await settings.GetAsync(ct);
            return Results.Ok(AccessImport.Plan(rows, s.Access ?? new(), await users.ListAsync(ct), warnings));
        }).DisableAntiforgery();

        g.MapPost("/import/apply", async (AccessImportApplyRequest body, ISettingsStore settings, IUserStore users, UserService userService,
            HttpContext http, ILoggerFactory log, CancellationToken ct) =>
        {
            if (body.Rows is not { Count: > 0 }) return Validation.Problem(["名單裡沒有資料。"]);
            if (body.Rows.Count > AccessImport.MaxRows) return Validation.Problem([$"名單最多 {AccessImport.MaxRows:N0} 列。"]);
            var rows = body.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Role) && !string.IsNullOrWhiteSpace(r.Username))
                .Select(r => r with { Role = r.Role.Trim(), Username = r.Username.Trim() }).ToList();
            var skipped = new List<string>();
            var created = new List<CreatedAccount>();

            // 沒有帳號的人：只有系統管理員能建立帳號；工具管理員匯入時這些人先略過
            var all = await users.ListAsync(ct);
            var invalid = rows.Where(r => AccessImport.Match(all, r.Username) is null && !AccessImport.ValidUsername(r.Username))
                .Select(r => r.Username).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (invalid.Count > 0) skipped.Add($"{invalid.Count} 個帳號格式不正確，已略過：{string.Join("、", invalid.Take(20))}");
            var missing = rows.Where(r => AccessImport.Match(all, r.Username) is null && AccessImport.ValidUsername(r.Username))
                .GroupBy(r => r.Username, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
            if (missing.Count > 0)
            {
                var isAdmin = http.User.IsInRole(nameof(FusionBI.Domain.Users.UserRole.Admin));
                if (body.CreateAccounts && isAdmin)
                {
                    var (made, errors) = await userService.CreateManyAsync(missing.Select(r => (r.Username, r.DisplayName ?? r.Username)), ct);
                    created.AddRange(made.Select(x => new CreatedAccount(x.User.Username, x.User.DisplayName, x.Password)));
                    skipped.AddRange(errors);
                    all = await users.ListAsync(ct);
                }
                else
                {
                    skipped.Add($"{missing.Count} 位還沒有帳號，沒有加入角色：{string.Join("、", missing.Take(20).Select(r => r.Username))}{(missing.Count > 20 ? " …" : "")}" +
                                (isAdmin ? "" : "。建立帳號需要系統管理員；等他們用公司帳號登入過一次後再匯入即可。"));
                }
            }

            var s = await settings.GetAsync(ct);
            var next = AccessImport.Apply(rows, s.Access ?? new(), all);
            var errorsAfter = AccessRules.Validate(next);
            if (errorsAfter.Count > 0) return Validation.Problem(errorsAfter);
            s.Access = next;
            await settings.SaveAsync(s, ct);
            log.CreateLogger("FusionBI.Access").LogInformation("{User} 匯入角色成員：{Rows} 列，新建 {Created} 個帳號",
                http.User.Identity?.Name, rows.Count, created.Count);
            return Results.Ok(new AccessImportResult(next, created, skipped));
        });

        return api;
    }
}
