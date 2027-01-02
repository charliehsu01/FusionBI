using System.Text.Json.Nodes;
using FusionBI.Api.Infrastructure;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Ai;
using FusionBI.Application.Catalog;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Application.Settings;
using FusionBI.Application.Sources;
using FusionBI.Infrastructure.Persistence;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.Api.Endpoints;

/// <param name="KeepDays">快照保存天數：1、3、7；省略 = 7 天</param>
public sealed record PublishRequest(int? KeepDays);

/// <summary>快照過期：410，說明要請擁有者重新發佈。</summary>
public static class SnapshotResults
{
    public static IResult Expired(FusionBI.Application.Reports.ReportSnapshot snap) =>
        Results.Problem(statusCode: StatusCodes.Status410Gone, title: "快照已過期",
            detail: FusionBI.Application.Reports.SnapshotRetention.ExpiredMessage(snap.ExpiresAt!.Value));
}

public sealed record RunReportRequest(
    Dictionary<string, JsonNode?>? Parameters,
    List<FilterSpec>? Filters,
    string? PageId,
    bool Refresh = false);

public sealed record RunDraftRequest(ReportSpec Spec, Dictionary<string, JsonNode?>? Parameters, List<FilterSpec>? Filters, string? PageId, bool Refresh = false);

public sealed record PreviewRequest(string Source, string Tool, JsonObject? Args, string? Sql, string? DataPath = null);
public sealed record ExploreRequest(string Source, string Tool, JsonObject? Args);

public sealed record QueryRequest(List<DatasetSpec> Datasets, string Sql, Dictionary<string, JsonNode?>? Parameters, List<DerivedTable>? Views = null);

public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/status", async (ISettingsStore store, ILlmClientFactory llm, CancellationToken ct) =>
        {
            var s = await store.GetAsync(ct);
            var client = await llm.CreateAsync(ct);
            return Results.Ok(new
            {
                version = typeof(Program).Assembly.GetName().Version?.ToString(),
                llm = new { configured = client is not null, provider = s.Llm.Provider, model = client?.DisplayName },
                sources = s.Sources.Select(x => new { x.Id, x.Name, x.Kind, x.Enabled, x.BuiltIn }),
            });
        }).WithTags("System");
        return api;
    }
}

public static class SettingsEndpoints
{
    public static RouteGroupBuilder MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        // 資料來源連線、AI 模型與金鑰：只有管理員能查看與修改
        var g = api.MapGroup("/settings").WithTags("Settings").RequireAuthorization(Policies.Admin);

        g.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetMaskedAsync(ct));

        g.MapPut("/llm", (LlmSettings body, SettingsService s, CancellationToken ct) => s.UpdateLlmAsync(body, ct));

        g.MapPost("/llm/test", async (LlmSettings body, SettingsService s, ILlmClientFactory factory, CancellationToken ct) =>
        {
            var merged = await s.MergeLlmAsync(body, ct);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var client = factory.Create(merged);
                var r = await client.CompleteAsync(new LlmRequest(
                    "你是連線測試程式。", [LlmMessage.User("請只回覆兩個字：成功")], []), ct);

                // Copilot 與 AI 建立報表都靠工具呼叫（function calling），不是每個模型都支援，順便測一下
                string? toolWarning = null;
                try
                {
                    var schema = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new System.Text.Json.Nodes.JsonObject { ["text"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" } },
                        ["required"] = new System.Text.Json.Nodes.JsonArray("text"),
                    };
                    var t = await client.CompleteAsync(new LlmRequest(
                        "你是連線測試程式。一定要呼叫 echo 工具。",
                        [LlmMessage.User("請呼叫 echo 工具，text 填「ok」。")],
                        [new LlmToolDefinition("echo", "回傳文字", schema)]), ct);
                    if (t.ToolCalls.Count == 0) toolWarning = "這個模型沒有呼叫工具，Copilot 與 AI 建立報表可能無法正常運作。建議改用支援工具呼叫（function calling）的模型。";
                }
                catch (LlmProviderException ex)
                {
                    toolWarning = "這個模型不支援工具呼叫（function calling），Copilot 與 AI 建立報表無法使用：" + ex.Message;
                }
                return Results.Ok(new { ok = true, model = client.DisplayName, reply = r.Text, toolWarning, elapsedMs = sw.ElapsedMilliseconds });
            }
            catch (Exception ex) when (ex is LlmProviderException or LlmNotConfiguredException or HttpRequestException or TaskCanceledException)
            {
                return Results.Ok(new { ok = false, error = ex.Message, elapsedMs = sw.ElapsedMilliseconds });
            }
        });

        // 後台資料庫：本機 SQLite（預設）/ SQL Server。切換後需要重新啟動服務才會生效。
        g.MapGet("/database", (DatabaseConfig active, IConfiguration config, Microsoft.Extensions.Options.IOptions<StorageOptions> storage) =>
        {
            var dir = storage.Value.DataDirectory;
            var configured = DatabaseConfigLoader.Load(config, dir);
            return Results.Ok(new
            {
                provider = active.Provider,
                source = active.Source,
                connection = DatabaseConfigLoader.Mask(active),
                schema = active.Provider == DatabaseProvider.SqlServer ? active.Schema : null,
                configured = new
                {
                    provider = configured.Provider, source = configured.Source, connection = DatabaseConfigLoader.Mask(configured),
                    schema = configured.Provider == DatabaseProvider.SqlServer ? configured.Schema : null,
                },
                defaultSchema = DatabaseConfig.DefaultSchema,
                restartRequired = configured.Provider != active.Provider || configured.ConnectionString != active.ConnectionString
                                  || (configured.Provider == DatabaseProvider.SqlServer && !configured.Schema.Equals(active.Schema, StringComparison.OrdinalIgnoreCase)),
                lockedByEnvironment = active.Source == "environment",
                dataDirectory = dir,
            });
        });
        // 切換前先看會搬哪些資料：每種各幾份，以及不會搬進資料庫、留在資料夾的自訂資料集檔案
        g.MapGet("/database/summary", async (IDocumentStorage current, Microsoft.Extensions.Options.IOptions<StorageOptions> storage, CancellationToken ct) =>
        {
            var counts = await DocumentCopier.CountAsync(current, ct);
            var users = 0;
            if (await current.GetAsync(DocKinds.Users, DocKinds.Main, ct) is { } u)
                try { users = System.Text.Json.Nodes.JsonNode.Parse(u.Content) is System.Text.Json.Nodes.JsonArray a ? a.Count : 0; }
                catch (System.Text.Json.JsonException) { }
            var uploadDir = Path.Combine(storage.Value.DataDirectory, "uploads");
            var files = Directory.Exists(uploadDir) ? new DirectoryInfo(uploadDir).GetFiles("*.json.gz") : [];
            return Results.Ok(new
            {
                total = counts.Values.Sum(),
                reports = counts.GetValueOrDefault(DocKinds.Report),
                snapshots = counts.GetValueOrDefault(DocKinds.Snapshot),
                uploads = counts.GetValueOrDefault(DocKinds.Upload),
                users,
                keys = counts.GetValueOrDefault(DocKinds.DataProtectionKey),
                uploadFiles = files.Length,
                uploadBytes = files.Sum(f => f.Length),
                uploadDirectory = uploadDir,
            });
        });
        g.MapPost("/database/test", async (DatabaseRequest body, Microsoft.Extensions.Options.IOptions<StorageOptions> storage, CancellationToken ct) =>
        {
            var dir = storage.Value.DataDirectory;
            var r = await DatabaseConfigLoader.TestAsync(body.Provider, body.ConnectionString ?? "", dir, ct, body.Schema);
            long? existing = r.Ok ? await DatabaseConfigLoader.ExistingDocumentsAsync(body.Provider, body.ConnectionString ?? "", dir, ct, body.Schema) : null;
            return Results.Ok(new { r.Ok, r.Message, existing });
        });
        // 資料庫轉移：把目前資料庫的資料複製到目標並逐筆檢查，不切換（切換用「儲存並切換」）。
        // 可以重複執行：同 id 的資料會更新成目前的內容，目標裡其他的資料不動。
        g.MapPost("/database/migrate", async (DatabaseRequest body, DatabaseConfig active, IDocumentStorage current,
            Microsoft.Extensions.Options.IOptions<StorageOptions> storage, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var dir = storage.Value.DataDirectory;
            var test = await DatabaseConfigLoader.TestAsync(body.Provider, body.ConnectionString ?? "", dir, ct, body.Schema);
            if (!test.Ok) return Results.Ok(new { ok = false, message = test.Message });
            var target = DatabaseConfigLoader.Normalize(new DatabaseConfig(body.Provider, EnvExpander.Expand(body.ConnectionString) ?? "", "file",
                DatabaseConfigLoader.NormalizeSchema(body.Schema)), dir);
            var same = target.Provider == active.Provider && target.ConnectionString == active.ConnectionString
                       && (target.Provider != DatabaseProvider.SqlServer || target.Schema.Equals(active.Schema, StringComparison.OrdinalIgnoreCase));
            if (same) return Results.Ok(new { ok = false, message = "目標就是目前使用中的資料庫，不需要轉移。" });
            try
            {
                var targetStorage = new SqlDocumentStorage(target);
                await targetStorage.EnsureSchemaAsync(ct);
                var result = await DocumentCopier.CopyAndVerifyAsync(current, targetStorage, ct);
                if (result.Mismatched.Count > 0)
                    return Results.Ok(new
                    {
                        ok = false,
                        message = $"複製後檢查有 {result.Mismatched.Count} 份資料和原本不一樣（例如 {string.Join("、", result.Mismatched.Take(5))}），請再轉移一次；還是不行請檢查目標資料庫。",
                    });
                loggers.CreateLogger("Database").LogWarning("資料庫轉移：已把 {Count} 份資料複製到 {Provider} 並檢查完成（尚未切換）。", result.Copied, body.Provider);
                var existing = await DatabaseConfigLoader.ExistingDocumentsAsync(body.Provider, body.ConnectionString ?? "", dir, ct, body.Schema);
                return Results.Ok(new { ok = true, copied = result.Copied, perKind = result.PerKind, existing, migratedAt = DateTimeOffset.Now });
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or IOException or ArgumentException)
            {
                return Results.Ok(new { ok = false, message = "建立資料表或複製資料失敗：" + ex.Message });
            }
        });
        g.MapPut("/database", async (DatabaseRequest body, DatabaseConfig active, IDocumentStorage current,
            Microsoft.Extensions.Options.IOptions<StorageOptions> storage, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var dir = storage.Value.DataDirectory;
            if (active.Source == "environment")
                return Results.Ok(new { ok = false, message = "目前由環境變數 FUSIONBI_DB_PROVIDER / FUSIONBI_DB_CONNECTION / FUSIONBI_DB_SCHEMA 指定資料庫，請改環境變數。" });

            var test = await DatabaseConfigLoader.TestAsync(body.Provider, body.ConnectionString ?? "", dir, ct, body.Schema);
            if (!test.Ok) return Results.Ok(new { ok = false, message = test.Message });

            var target = DatabaseConfigLoader.Normalize(new DatabaseConfig(body.Provider, EnvExpander.Expand(body.ConnectionString) ?? "", "file",
                DatabaseConfigLoader.NormalizeSchema(body.Schema)), dir);
            var copied = 0;
            IReadOnlyDictionary<string, int>? perKind = null;
            try
            {
                var targetStorage = new SqlDocumentStorage(target);
                await targetStorage.EnsureSchemaAsync(ct);
                var same = target.Provider == active.Provider && target.ConnectionString == active.ConnectionString
                           && (target.Provider != DatabaseProvider.SqlServer || target.Schema.Equals(active.Schema, StringComparison.OrdinalIgnoreCase));
                if (body.CopyData && !same)
                {
                    // 複製後逐筆讀回來比對；有任何一筆不一樣就不切換（設定檔不改，繼續用原本的資料庫）
                    var result = await DocumentCopier.CopyAndVerifyAsync(current, targetStorage, ct);
                    if (result.Mismatched.Count > 0)
                        return Results.Ok(new
                        {
                            ok = false,
                            message = $"複製後檢查有 {result.Mismatched.Count} 份資料和原本不一樣（例如 {string.Join("、", result.Mismatched.Take(5))}），所以沒有切換，仍然使用原本的資料庫。",
                        });
                    copied = result.Copied;
                    perKind = result.PerKind;
                }
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or IOException or ArgumentException)
            {
                return Results.Ok(new { ok = false, message = "建立資料表或複製資料失敗：" + ex.Message });
            }

            DatabaseConfigLoader.Save(dir, body.Provider, body.ConnectionString ?? "", body.Schema);
            loggers.CreateLogger("Database").LogWarning("後台資料庫設定已改為 {Provider}，複製了 {Count} 份資料；重新啟動後生效。", body.Provider, copied);
            return Results.Ok(new { ok = true, copied, verified = perKind is not null, perKind, restartRequired = true, message = test.Message });
        });

        // 金鑰狀態：只回傳來源與遮罩後的提示（前 7 碼 + 末 4 碼），完整金鑰永遠不會送到瀏覽器
        g.MapGet("/llm/key-status", async (ISettingsStore store, CancellationToken ct) =>
        {
            var llm = (await store.GetAsync(ct)).Llm;
            return Results.Ok(new
            {
                anthropic = KeyStatus.Of(llm.Anthropic.ApiKey, "ANTHROPIC_API_KEY"),
                azureOpenAi = KeyStatus.Of(llm.AzureOpenAi.ApiKey, "AZURE_OPENAI_API_KEY"),
                azureFoundry = KeyStatus.Of(llm.AzureFoundry.ApiKey, "AZURE_FOUNDRY_API_KEY"),
                openAi = KeyStatus.Of(llm.OpenAi?.ApiKey, "OPENAI_API_KEY"),
            });
        });

        // 單一登入（Entra ID）
        g.MapPut("/entra", (EntraIdSettings body, SettingsService s, CancellationToken ct) => s.UpdateEntraIdAsync(body, ct));
        g.MapPost("/entra/test", async (EntraIdSettings body, HttpContext http, SettingsService s, FusionBI.Infrastructure.Auth.EntraIdClient entra, CancellationToken ct) =>
        {
            var merged = await s.MergeEntraIdAsync(body, ct);
            var redirectUri = AuthEndpoints.EntraRedirectUri(http.Request, merged);
            if (!merged.IsConfigured)
                return Results.Ok(new { ok = false, message = merged.Mode == EntraLoginMode.Spa ? "請先填寫租用戶識別碼與應用程式（用戶端）識別碼。" : "請先填寫租用戶識別碼、應用程式（用戶端）識別碼與用戶端密碼。", redirectUri });
            try
            {
                return Results.Ok(new { ok = true, message = await entra.TestAsync(merged, ct), redirectUri });
            }
            catch (FusionBI.Infrastructure.Auth.EntraLoginException e)
            {
                return Results.Ok(new { ok = false, message = e.Message, redirectUri });
            }
        });

        // 品牌：網站名稱與圖示
        g.MapPut("/branding", (BrandingSettings body, SettingsService s, CancellationToken ct) => s.UpdateBrandingAsync(body, ct));
        g.MapDelete("/branding/logo", (SettingsService s, CancellationToken ct) => s.RemoveBrandingLogoAsync(ct));

        // 快照：浮水印文字與字的大小
        g.MapPut("/snapshot", (SnapshotSettings body, SettingsService s, CancellationToken ct) => s.UpdateSnapshotAsync(body, ct));

        // 嵌入：其他系統用 iframe 嵌入報表（API 金鑰只在新增 / 重新產生時回傳一次）
        g.MapPut("/embed", (EmbedSettings body, SettingsService s, CancellationToken ct) => s.UpdateEmbedAsync(body, ct));
        g.MapPost("/embed/apps", async (EmbedApp body, SettingsService s, CancellationToken ct) =>
        {
            var (app, key) = await s.CreateEmbedAppAsync(body, ct);
            return Results.Ok(new { app, key });
        });
        g.MapPut("/embed/apps/{id}", async (string id, EmbedApp body, SettingsService s, CancellationToken ct) =>
            await s.UpdateEmbedAppAsync(id, body, ct) is { } app ? Results.Ok(app) : Results.NotFound());
        g.MapPost("/embed/apps/{id}/key", async (string id, SettingsService s, CancellationToken ct) =>
            await s.RegenerateEmbedKeyAsync(id, ct) is { } r ? Results.Ok(new { app = r.App, key = r.Key }) : Results.NotFound());
        g.MapDelete("/embed/apps/{id}", async (string id, SettingsService s, CancellationToken ct) =>
            await s.DeleteEmbedAppAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // 登入方式：本機帳號密碼 / Entra ID / 公司內部登入
        g.MapPut("/login", (LoginSettings body, SettingsService s, CancellationToken ct) => s.UpdateLoginAsync(body, ct));

        // 公司內部登入（自訂 token 驗證）
        g.MapPut("/company-sso", (CompanySsoSettings body, SettingsService s, CancellationToken ct) => s.UpdateCompanySsoAsync(body, ct));
        g.MapPost("/company-sso/test", async (CompanySsoTestRequest body, HttpContext http, SettingsService s,
            FusionBI.Infrastructure.Auth.CompanySsoClient client, CancellationToken ct) =>
        {
            var merged = await s.MergeCompanySsoAsync(body.Settings, ct);
            var callbackUrl = AuthEndpoints.SsoCallbackUrl(http.Request, merged);
            var errors = CompanySsoValidator.Validate(merged, forTest: true);
            if (errors.Count > 0) return Results.Ok(new { ok = false, message = string.Join("\n", errors), callbackUrl, result = (object?)null });
            var r = await client.ProbeAsync(merged, body.Token?.Trim() ?? "", http.Connection.RemoteIpAddress?.ToString(), ct);
            return Results.Ok(new { ok = r.Ok, message = r.Message, callbackUrl, result = r });
        });
        // 檢查這個瀏覽器的 cookie：管理員先在同一個瀏覽器登入公司系統，再按這個按鈕。
        // 只回傳 cookie 名稱（不回傳值）；找到設定的 cookie 就直接用它呼叫驗證 API。
        g.MapPost("/company-sso/check-cookie", async (CompanySsoSettings body, HttpContext http, SettingsService s,
            FusionBI.Infrastructure.Auth.CompanySsoClient client, CancellationToken ct) =>
        {
            var merged = await s.MergeCompanySsoAsync(body, ct);
            var own = new[] { "fusionbi.", ".AspNetCore." };
            var names = http.Request.Cookies.Keys
                .Where(k => !own.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
            var token = merged.TokenName.Length > 0 ? http.Request.Cookies[merged.TokenName] : null; // 名稱不分大小寫（和登入時一樣）
            FusionBI.Infrastructure.Auth.CompanySsoProbe? result = null;
            string? apiProblem = null;
            if (token is not null)
            {
                var errors = CompanySsoValidator.Validate(merged, forTest: true);
                if (errors.Count > 0) apiProblem = string.Join("\n", errors);
                else result = await client.ProbeAsync(merged, token, http.Connection.RemoteIpAddress?.ToString(), ct);
            }
            return Results.Ok(new
            {
                host = http.Request.Host.Host,
                tokenName = merged.TokenName,
                found = token is not null,
                tokenLength = token?.Length ?? 0,
                cookieNames = names,
                apiProblem,
                result,
            });
        });

        // 「實際登入測試」的結果（只有發起測試的管理員看得到）
        g.MapGet("/company-sso/probe/{id}", (string id, HttpContext http) =>
            AuthEndpoints.TakeProbe(id, AuthEndpoints.CurrentUserId(http)) is { } r ? Results.Ok(r) : Results.NotFound());

        g.MapPut("/general", (GeneralSettings body, SettingsService s, CancellationToken ct) => s.UpdateGeneralAsync(body, ct));
        return api;
    }
}

public static class SourceEndpoints
{
    public static RouteGroupBuilder MapSourceEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/sources").WithTags("Data sources");

        g.MapPost("/", (DataSourceConnection body, SettingsService s, CancellationToken ct) => s.UpsertSourceAsync(body, ct))
            .RequireAuthorization(Policies.Admin);

        g.MapPut("/{id}", (string id, DataSourceConnection body, SettingsService s, CancellationToken ct) =>
        {
            body.Id = id;
            return s.UpsertSourceAsync(body, ct);
        }).RequireAuthorization(Policies.Admin);

        g.MapDelete("/{id}", async (string id, SettingsService s, CancellationToken ct) =>
            await s.DeleteSourceAsync(id, ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(Policies.Admin);

        // 測試尚未儲存的設定（會合併已存的機密）
        g.MapPost("/test", async (DataSourceConnection body, SettingsService s, DataSourceService sources, CancellationToken ct) =>
            await sources.TestAsync(await s.MergeSourceAsync(body, ct), ct))
            .RequireAuthorization(Policies.Admin);

        g.MapGet("/{id}/tools", (string id, DataSourceService sources, CancellationToken ct) => sources.ListToolsAsync(id, ct))
            .RequireAuthorization(Policies.Admin);

        // 資料庫直接連線（管理員）：列出資料表 / 檢視表，讓管理員勾選要開放哪些（用畫面上還沒存檔的設定，密碼沿用已存的）
        g.MapPost("/db-objects", async (DataSourceConnection body, SettingsService s, IDatabaseBrowser db, CancellationToken ct) =>
        {
            if (body.Kind != DataSourceKind.Database || body.Database is null) return Validation.Problem(["請先填寫資料庫連線設定。"]);
            try
            {
                return Results.Ok(await db.ListObjectsAsync(await s.MergeSourceAsync(body, ct), ct));
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or ArgumentException or InvalidOperationException)
            {
                return Validation.Problem([$"讀取資料表清單失敗：{ex.Message}"]);
            }
        }).RequireAuthorization(Policies.Admin);

        // 資料庫直接連線（管理員）：預覽資料表或還沒存檔的自訂查詢（前 50 列）
        g.MapPost("/db-preview", async (DatabasePreviewRequest body, SettingsService s, IDatabaseBrowser db, CancellationToken ct) =>
        {
            if (body.Source.Kind != DataSourceKind.Database || body.Source.Database is null) return Validation.Problem(["請先填寫資料庫連線設定。"]);
            try
            {
                return Results.Ok(await db.PreviewAsync(await s.MergeSourceAsync(body.Source, ct), body.Table, body.Query, body.Args ?? new JsonObject(), 50, ct));
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or ArgumentException or InvalidOperationException or FormatException)
            {
                return Validation.Problem([ex.Message]);
            }
        }).RequireAuthorization(Policies.Admin);

        // REST API（OpenAPI，管理員）：讀規格，列出可以開放的 GET 端點（用畫面上還沒存檔的設定，金鑰沿用已存的）
        g.MapPost("/openapi-inspect", async (DataSourceConnection body, SettingsService s, IOpenApiBrowser openApi, CancellationToken ct) =>
        {
            if (body.Kind != DataSourceKind.OpenApi || body.OpenApi is null) return Validation.Problem(["請先填寫 REST API 的設定。"]);
            if (string.IsNullOrWhiteSpace(body.OpenApi.SpecText) && string.IsNullOrWhiteSpace(body.OpenApi.SpecUrl))
                return Validation.Problem(["請填寫規格檔網址，或上傳規格檔。"]);
            try
            {
                return Results.Ok(await openApi.InspectAsync(await s.MergeSourceAsync(body, ct), ct));
            }
            catch (Exception ex) when (ex is HttpRequestException or ArgumentException or InvalidOperationException or FormatException)
            {
                return Validation.Problem([$"讀取規格失敗：{ex.Message}"]);
            }
        }).RequireAuthorization(Policies.Admin);

        // REST API（OpenAPI，管理員）：預覽一個端點（前 50 列）
        g.MapPost("/openapi-preview", async (OpenApiPreviewRequest body, SettingsService s, IOpenApiBrowser openApi, CancellationToken ct) =>
        {
            if (body.Source.Kind != DataSourceKind.OpenApi || body.Source.OpenApi is null) return Validation.Problem(["請先填寫 REST API 的設定。"]);
            try
            {
                return Results.Ok(await openApi.PreviewAsync(await s.MergeSourceAsync(body.Source, ct), body.Operation, body.Args ?? new JsonObject(), 50, ct));
            }
            catch (Exception ex) when (ex is HttpRequestException or ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                return Validation.Problem([ex.Message]);
            }
        }).RequireAuthorization(Policies.Admin);

        // 一般員工也可以：用管理員定義好的連線預覽資料

        // 資料位置：回傳內容的結構，讓使用者像選資料夾一樣挑要用哪一層
        g.MapPost("/explore", async (ExploreRequest body, DataSourceService sources, CancellationToken ct) =>
        {
            if (body.Source == FusionBI.Domain.Uploads.UploadSource.Id) return Validation.Problem(["上傳的資料集已經是表格，不需要選資料位置。"]);
            return Results.Ok(await sources.ExploreAsync(body.Source, body.Tool, body.Args ?? new JsonObject(), ct));
        });

        // 資料檢視：直接取一次資料（可選擇在結果上跑 SQL）
        g.MapPost("/preview", async (PreviewRequest body, ReportExecutionService exec, CancellationToken ct) =>
        {
            var ds = new DatasetSpec { Name = "data", Source = body.Source, Tool = body.Tool, Args = body.Args ?? new JsonObject(), DataPath = body.DataPath };
            var sql = string.IsNullOrWhiteSpace(body.Sql) ? "SELECT * FROM data LIMIT 500" : body.Sql;
            var (result, datasets) = await exec.QueryAsync(new AdHocQuery([ds], sql), 500, ct);
            return Results.Ok(new { result, datasets });
        });

        return api;
    }
}

public static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/catalog", (CatalogService c, bool? refresh, CancellationToken ct) => c.GetAsync(refresh ?? false, ct))
            .WithTags("Catalog");

        api.MapGet("/model", (IModelStore m, CancellationToken ct) => m.GetAsync(ct)).WithTags("Catalog");
        api.MapPut("/model", async (SemanticModel body, IModelStore m, CancellationToken ct) =>
        {
            await m.SaveAsync(body, ct);
            return Results.Ok(body);
        }).WithTags("Catalog");

        return api;
    }
}

/// <summary>預覽資料庫的資料表（Table）或自訂查詢（Query，二選一）；Args 是查詢參數。</summary>
public sealed record DatabasePreviewRequest(DataSourceConnection Source, string? Table, DatabaseQuery? Query, JsonObject? Args);

public sealed record ReportSharingRequest(ReportPermission Everyone, List<ReportShare>? Users);

public sealed record OpenApiPreviewRequest(DataSourceConnection Source, OpenApiOperation Operation, JsonObject? Args);

/// <summary>複製報表：title 留空 =「原名（副本）」；spec 選填（複製畫面上含未儲存修改的內容）。</summary>
public sealed record DuplicateReportRequest(string? Title, ReportSpec? Spec);

public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/reports").WithTags("Reports");

        // 內建組件（熱力圖、甘特圖…）的欄位角色與設定：前端依此自動產生屬性面板
        api.MapGet("/visuals", () => VisualComponents.All).WithTags("Reports");

        // 每個人只看得到自己能存取的報表（管理員看得到全部；「平台總覽」不列出）
        g.MapGet("/", async (IReportRepository repo, ReportGuard guard, FusionBI.Application.Reports.ISnapshotStore snapshots, CancellationToken ct) =>
        {
            var snaps = (await snapshots.ListAsync(ct)).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.MaxBy(s => s.PublishedAt)!, StringComparer.Ordinal);
            // 「平台總覽」從左側選單進入，不放在報表清單裡
            return guard.Filter((await repo.ListAsync(ct)).Where(r => r.Id != FusionBI.Application.Platform.PlatformOverviewReport.Id), snaps);
        });

        // 內建的「平台總覽」被刪掉時重新建立（只有系統管理員；已經有就不動）
        api.MapPost("/platform/overview", async (IReportRepository repo, CancellationToken ct) =>
        {
            var id = FusionBI.Application.Platform.PlatformOverviewReport.Id;
            if (await repo.GetAsync(id, ct) is null) await repo.SaveAsync(FusionBI.Application.Platform.PlatformOverviewReport.Build(), ct);
            return Results.Ok(new { id });
        }).WithTags("Platform").RequireAuthorization(Policies.Admin);

        // 首頁「示範報表」：內建範例，標出被刪掉或改過的，並可以還原成內建版本
        api.MapGet("/samples/reports", (FusionBI.Infrastructure.Persistence.SampleReports samples, CancellationToken ct) => samples.ListAsync(ct)).WithTags("Reports");
        api.MapPost("/samples/reports/{id}/restore", async (string id, FusionBI.Infrastructure.Persistence.SampleReports samples, CancellationToken ct) =>
            await samples.RestoreAsync(id, ct) ? Results.NoContent() : Results.NotFound()).WithTags("Reports").RequireAuthorization(Policies.Admin);

        g.MapGet("/{id}", async (string id, ReportGuard guard, CancellationToken ct) =>
        {
            var (spec, _, error) = await guard.LoadAsync(id, ReportAccessLevel.View, ct);
            return error ?? Results.Ok(spec);
        });

        // 分享：只有擁有者與系統管理員可以修改（可以分享給多個人，各自選「只能看」或「可以編輯」，也可以分享給所有人）
        g.MapPut("/{id}/sharing", async (string id, ReportSharingRequest body, ReportGuard guard, IReportRepository repo,
            FusionBI.Application.Users.IUserStore users, CancellationToken ct) =>
        {
            var (spec, _, error) = await guard.LoadAsync(id, ReportAccessLevel.Manage, ct);
            if (error is not null) return error;
            var access = spec!.Access ?? new ReportSharing();
            // 分享只有一層：從別人分享的報表另存的副本不能再分享（取消分享、改成不分享仍然可以）
            var sharing = body.Everyone != ReportPermission.None || (body.Users?.Any(u => u.Permission != ReportPermission.None) ?? false);
            if (sharing && !ReportAccessRules.CanShare(access, guard.IsAdmin))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "不能再分享",
                    detail: $"「{spec.Title}」是從 {access.CopiedFromOwnerName ?? "別人"} 分享給你的報表另存的副本，只能自己使用，不能再分享給別人。");
            // 用到「平台資料」的報表只給系統管理員看（系統管理員本來就看得到全部報表），不用分享
            if (sharing && spec.Datasets.Any(d => d.Source == FusionBI.Domain.Sources.PlatformSource.Id))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "不能分享",
                    detail: "這份報表用到「平台資料」（只有系統管理員能看），不能分享。其他系統管理員本來就看得到這份報表。");
            var known = (await users.ListAsync(ct)).Where(u => !u.Disabled).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
            var shares = ReportAccessRules.Normalize(body.Users, access.OwnerId);
            var unknown = shares.Where(s => !known.Contains(s.UserId)).ToList();
            if (unknown.Count > 0) return Validation.Problem([$"找不到 {unknown.Count} 位要分享的使用者（可能已停用或刪除），請重新選擇。"]);
            if (shares.Count > ReportAccessRules.MaxShares) return Validation.Problem([$"最多分享給 {ReportAccessRules.MaxShares} 人；要給更多人請用「所有人」。"]);
            access.Users = shares;
            access.Everyone = body.Everyone;
            spec.Access = access;
            await repo.SaveAsync(spec, ct);
            return Results.Ok(new { access, owner = ReportGuard.Owner(access) });
        });

        // 複製報表：伺服器挑一個不重複的識別碼（不會覆蓋現有報表）。
        // 有傳 spec（例如報表畫面上含未儲存的修改）就複製它，否則複製已儲存的版本。
        g.MapPost("/{id}/duplicate", async (string id, DuplicateReportRequest? body, IReportRepository repo, ISettingsStore settings, ReportGuard guard,
            FusionBI.Infrastructure.Persistence.SampleReports samples, CancellationToken ct) =>
        {
            // 看得到就能另存副本；副本是自己的（不帶原本的分享）
            var (saved, _, error) = await guard.LoadAsync(id, ReportAccessLevel.View, ct);
            if (error is not null) return error;
            var source = body?.Spec ?? saved;
            if (source is null) return Results.NotFound();
            var copy = FusionJson.Clone(source)!;
            copy.Id = await ReportCopies.NewIdAsync(id, async x => await repo.GetAsync(x, ct) is not null);
            var title = body?.Title?.Trim();
            copy.Title = string.IsNullOrEmpty(title) ? ReportCopies.DefaultTitle(source.Title) : title;
            if (copy.Title.Length > ReportCopies.MaxTitleLength) return Validation.Problem([$"報表名稱最多 {ReportCopies.MaxTitleLength} 字。"]);
            copy.Version = ReportSpec.CurrentVersion;
            copy.Access = guard.NewOwner();
            // 複製別人分享給自己的報表：副本只能自己用，不能再分享（分享只有一層）
            (copy.Access.CopiedFromOwnerId, copy.Access.CopiedFromOwnerName) =
                ReportAccessRules.CopiedFrom(saved!.Access, guard.UserId, guard.IsAdmin, samples.IsSample(id));
            copy.Brief?.ClipPrompt();
            var sources = (await settings.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var errors = SpecValidator.Validate(copy, sources);
            if (errors.Count > 0) return Validation.Problem(errors);
            copy.SavedAt = DateTimeOffset.UtcNow;
            await repo.SaveAsync(copy, ct);
            copy.MyAccess = ReportAccessLevel.Manage;
            return Results.Ok(copy);
        });

        g.MapPut("/{id}", async (string id, ReportSpec spec, bool? force, IReportRepository repo, ISettingsStore settings,
            FusionBI.Infrastructure.Persistence.SampleReports samples, ReportGuard guard, CancellationToken ct) =>
        {
            // 示範報表是大家共用的範例：不能修改，只能「另存副本」複製一份再改
            if (samples.IsSample(id))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "示範報表不能修改",
                    detail: "示範報表是大家共用的範例，不能修改。請按「另存副本」複製一份，在自己的副本上修改。");
            spec.Id = id;
            spec.Version = ReportSpec.CurrentVersion;
            spec.Brief?.ClipPrompt();
            var sources = (await settings.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var errors = SpecValidator.Validate(spec, sources);
            if (errors.Count > 0) return Validation.Problem(errors);

            // 已存在：要有編輯權限；擁有者與分享沿用已存的（不採用前端送來的）。新報表：擁有者是自己
            var existing = await repo.GetAsync(id, ct);
            ReportAccessLevel level;
            if (existing is not null)
            {
                level = guard.LevelOf(id, existing.Access);
                if (level < ReportAccessLevel.Edit)
                    return level == ReportAccessLevel.None
                        ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "報表識別碼已被使用", detail: $"識別碼「{id}」已經被別人的報表使用，請換一個名稱或識別碼。")
                        : (await guard.LoadAsync(id, ReportAccessLevel.Edit, ct)).Error!;
                spec.Access = existing.Access;
            }
            else
            {
                level = ReportAccessLevel.Manage;
                spec.Access = guard.NewOwner();
                if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.Action = "建立報表";
            }

            // 開啟之後別人已經存過：不要默默覆蓋，讓使用者決定
            if (force != true && spec.SavedAt is { } mine && existing is { SavedAt: { } theirs } && theirs != mine)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "報表已被修改",
                    detail: $"這份報表在你開啟之後，已經在 {theirs.ToLocalTime():yyyy-MM-dd HH:mm} 被修改過。");

            spec.SavedAt = DateTimeOffset.UtcNow;
            await repo.SaveAsync(spec, ct);
            spec.MyAccess = level;
            return Results.Ok(spec);
        });

        g.MapDelete("/{id}", async (string id, HttpContext http, IReportRepository repo, FusionBI.Infrastructure.Persistence.SampleReports samples, ReportGuard guard, CancellationToken ct) =>
        {
            // 只有擁有者與系統管理員可以刪除（被分享「可以編輯」的人也不行）
            if (!samples.IsSample(id) && (await guard.LoadAsync(id, ReportAccessLevel.Manage, ct)).Error is { } denied) return denied;
            // 示範報表只有系統管理員能移除（之後也能在首頁還原）
            if (samples.IsSample(id) && !http.User.IsInRole(nameof(FusionBI.Domain.Users.UserRole.Admin)))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "示範報表不能刪除", detail: "示範報表只有系統管理員能移除。");
            return await repo.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound();
        });

        g.MapPost("/{id}/run", async (string id, RunReportRequest? body, ReportGuard guard, ReportExecutionService exec, CancellationToken ct) =>
        {
            var (spec, _, error) = await guard.LoadAsync(id, ReportAccessLevel.View, ct);
            if (error is not null) return error;
            return Results.Ok(await exec.RunAsync(spec, new RunOptions(body?.Parameters, body?.Filters, body?.PageId, body?.Refresh ?? false), ct));
        });

        // ---------- 發佈：快照 JSON、常駐顯示 ----------
        // 發佈快照：只有擁有者與系統管理員（快照會凍結資料給所有能看這份報表的人，被分享「可以編輯」的人也不行）
        g.MapPost("/{id}/publish", async (string id, PublishRequest? body, PublishService publish, ReportGuard guard, CancellationToken ct) =>
        {
            if ((await guard.LoadAsync(id, ReportAccessLevel.Manage, ct)).Error is { } denied) return denied;
            var days = body?.KeepDays ?? SnapshotRetention.DefaultDays;
            if (!SnapshotRetention.IsAllowed(days)) return Validation.Problem(["保存期限只能選 1、3、7 天。"]);
            var snap = await publish.PublishAsync(id, ct, days);
            return Results.Ok(new { id, snap.PublishedAt, snap.ExpiresAt, pages = snap.Pages.Count });
        });

        // 這份報表目前的快照狀態（發佈視窗用；不含查詢結果）
        g.MapGet("/{id}/snapshot-info", async (string id, ISnapshotStore store, ReportGuard guard, TimeProvider clock, CancellationToken ct) =>
        {
            if ((await guard.LoadAsync(id, ReportAccessLevel.View, ct)).Error is { } denied) return denied;
            var info = (await store.ListAsync(ct)).FirstOrDefault(s => s.Id == id);
            return info is null ? Results.Ok(new { exists = false })
                : Results.Ok(new { exists = true, info.PublishedAt, info.ExpiresAt, expired = info.ExpiresAt is { } e && clock.GetLocalNow() >= e });
        });

        g.MapGet("/{id}/snapshot", async (string id, ISnapshotStore store, ReportGuard guard, CancellationToken ct) =>
        {
            if ((await guard.LoadAsync(id, ReportAccessLevel.View, ct)).Error is { } denied) return denied;
            if (await store.GetAsync(id, ct) is not { } snap) return Results.NotFound();
            return snap.IsExpired(DateTimeOffset.Now) ? SnapshotResults.Expired(snap) : Results.Ok(snap);
        });

        // 登入後看快照時問 Copilot：只根據快照內容回答（和 token 畫面一樣鎖定，不會查即時資料、不會修改報表）
        g.MapPost("/{id}/snapshot/ask", async (string id, EmbedAskRequest body, ISnapshotStore store, ReportGuard guard, AskService ask, CancellationToken ct) =>
        {
            if ((await guard.LoadAsync(id, ReportAccessLevel.View, ct)).Error is { } denied) return denied;
            var question = body.Question?.Trim() ?? "";
            if (question.Length == 0) return Validation.Problem(["請輸入問題。"]);
            if (await store.GetAsync(id, ct) is not { } snap) return Results.NotFound();
            if (snap.IsExpired(DateTimeOffset.Now)) return SnapshotResults.Expired(snap);
            var spec = snap.Spec;
            spec.Brief = null;
            spec.Access = null;
            var history = (body.History ?? []).TakeLast(12)
                .Select(t => t with { Content = t.Content.Length > 4000 ? t.Content[..4000] : t.Content })
                .ToList();
            return Results.Ok(await ask.AskAsync(new AskRequest(question, history, spec, body.Focus, body.Parameters), ct, new AskLock(spec, snap)));
        });

        g.MapGet("/snapshots", async (ISnapshotStore store, IReportRepository repo, ReportGuard guard, CancellationToken ct) =>
        {
            var visible = guard.Filter(await repo.ListAsync(ct)).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            return (await store.ListAsync(ct)).Where(s => visible.Contains(s.Id)).ToList();
        });

        // 執行尚未存檔的規格（編輯中 / AI 草稿預覽）
        g.MapPost("/run-draft", async (RunDraftRequest body, ReportExecutionService exec, CancellationToken ct) =>
        {
            var errors = SpecValidator.Validate(body.Spec, forExecution: true);
            if (errors.Count > 0) return Validation.Problem(errors);
            return Results.Ok(await exec.RunAsync(body.Spec, new RunOptions(body.Parameters, body.Filters, body.PageId, body.Refresh), ct));
        });

        // HTML 區塊編輯器的即時預覽：把範本套上目前的查詢結果（不重新查詢）
        g.MapPost("/render-html", (RenderHtmlRequest body) =>
        {
            var r = HtmlTemplate.Render(body.Html ?? "", body.Rows ?? []);
            return Results.Ok(new { html = HtmlTemplate.Document(r.Html, body.Theme), warnings = r.Warnings });
        });

        // 單一 SQL 查詢（視覺效果編輯器的 SQL 試跑）
        g.MapPost("/query", async (QueryRequest body, ReportExecutionService exec, ISettingsStore settings, CancellationToken ct) =>
        {
            if (!SqlGuard.IsSingleSelect(body.Sql)) return Validation.Problem(["SQL 只能是單一 SELECT / WITH 查詢。"]);
            var max = (await settings.GetAsync(ct)).General.MaxRowsPerVisual;
            var (result, datasets) = await exec.QueryAsync(new AdHocQuery(body.Datasets, body.Sql, body.Parameters, body.Views), max, ct);
            return Results.Ok(new { result, datasets });
        });

        return api;
    }
}

public static class AiEndpoints
{
    public static RouteGroupBuilder MapAiEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/ai").WithTags("AI");

        // Copilot 的模型：這個人可以選哪些（一般使用者只有預設模型；報表管理員是允許的清單；系統管理員是全部）
        g.MapGet("/models", async (ISettingsStore store, FusionBI.Application.Uploads.IUserContext user, CancellationToken ct) =>
        {
            var s = FusionBI.Infrastructure.Llm.LlmClientFactory.Resolve((await store.GetAsync(ct)).Llm);
            var available = LlmModels.Available(s);
            var pickable = LlmModels.Pickable(s, available, user.IsAdmin, user.IsReportAdmin);
            var current = LlmModels.Pick(s, user.RequestedModel, user.IsAdmin, user.IsReportAdmin);
            return Results.Ok(new
            {
                canPick = (user.IsAdmin || user.IsReportAdmin) && pickable.Count > 1,
                defaultModel = LlmModels.Default(s, available)?.Id,
                current = current?.Id,
                models = pickable.Select(c => new { c.Id, c.Label, provider = c.Provider, c.Model }),
            });
        });

        g.MapPost("/ask", async (AskRequest body, AskService ask, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Question)) return Validation.Problem(["請輸入問題。"]);
            return Results.Ok(await ask.AskAsync(body, ct));
        });

        g.MapPost("/generate-report", async (GenerateReportRequest body, ReportAuthoringService authoring, HttpContext http, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Prompt)) return Validation.Problem(["請描述想要的報表。"]);
            if (!http.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                return Results.Ok(await authoring.GenerateAsync(body, ct));
            await GenerationStream.RunAsync(http, ct, loggers.CreateLogger("GenerationStream"),
                onStep => authoring.GenerateAsync(body, ct, onStep));
            return Results.Empty;
        });

        // 版面風格（建立報表 / 新增頁面時挑選）
        g.MapGet("/layouts", () => Results.Ok(FusionBI.Domain.Reports.ReportLayouts.All));
        g.MapGet("/design-guide", () => Results.Ok(new { Default = DesignGuide.Default }));

        // 提示詞優化：把「對象、目的、說明、風格」整理成具體的報表製作指示，給使用者確認後再產生
        g.MapPost("/refine-brief", async (RefineBriefRequest body, BriefService briefs, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Audience) && string.IsNullOrWhiteSpace(body.Purpose) && string.IsNullOrWhiteSpace(body.Description)
                && body.Images is not { Count: > 0 })
                return Validation.Problem(["請至少填寫報告對象、目的、說明其中一項，或附上參考圖片。"]);
            if (new[] { body.Audience, body.Purpose, body.Description }.Any(x => x?.Length > FusionBI.Domain.Reports.ReportBrief.MaxLength))
                return Validation.Problem([$"每一欄最多 {FusionBI.Domain.Reports.ReportBrief.MaxLength} 字。"]);
            if (!string.IsNullOrWhiteSpace(body.LayoutId) && FusionBI.Domain.Reports.ReportLayouts.Find(body.LayoutId) is null)
                return Validation.Problem([$"找不到版面風格「{body.LayoutId}」。"]);
            return Results.Ok(await briefs.RefineAsync(body, ct));
        });

        // 用一句話請 AI 修改 HTML 區塊的範本
        g.MapPost("/edit-html", async (EditHtmlRequest body, HtmlAssistService assist, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Instruction)) return Validation.Problem(["請描述想怎麼修改。"]);
            if (body.Instruction.Length > 2000) return Validation.Problem(["修改需求太長了（最多 2000 字）。"]);
            return Results.Ok(await assist.EditAsync(body, ct));
        });

        return api;
    }
}


/// <summary>描述 LLM 金鑰從哪裡來（設定頁 / ${ENV} / 預設環境變數），以遮罩提示呈現。</summary>
public sealed record KeyStatus(string Source, string? EnvVar, string? Hint, int Length)
{
    public static KeyStatus Of(string? stored, string fallbackEnv)
    {
        if (!string.IsNullOrWhiteSpace(stored))
        {
            var m = System.Text.RegularExpressions.Regex.Match(stored, @"^\$\{([A-Za-z_][A-Za-z0-9_]*)\}$");
            if (m.Success)
            {
                var v = Environment.GetEnvironmentVariable(m.Groups[1].Value);
                return string.IsNullOrWhiteSpace(v) ? new("missing", m.Groups[1].Value, null, 0) : new("env", m.Groups[1].Value, Mask(v), v.Length);
            }
            var expanded = EnvExpander.Expand(stored) ?? "";
            return new("settings", null, Mask(expanded), expanded.Length);
        }
        var env = Environment.GetEnvironmentVariable(fallbackEnv);
        return string.IsNullOrWhiteSpace(env) ? new("none", fallbackEnv, null, 0) : new("env", fallbackEnv, Mask(env), env.Length);
    }

    private static string Mask(string v)
    {
        v = v.Trim();
        return v.Length <= 12 ? new string('•', v.Length) : $"{v[..7]}…{v[^4..]}";
    }
}

public sealed record RenderHtmlRequest(string? Html, List<System.Text.Json.Nodes.JsonObject>? Rows, ReportTheme? Theme = null);

/// <param name="Schema">SQL Server 的 schema；留空用預設 fusionbi。</param>
public sealed record DatabaseRequest(DatabaseProvider Provider, string? ConnectionString, bool CopyData = true, string? Schema = null);

/// <summary>公司內部登入的「用 token 測試」：管理員貼一個 token，看驗證 API 回傳什麼。</summary>
public sealed record CompanySsoTestRequest(CompanySsoSettings Settings, string? Token);
