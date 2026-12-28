using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Reports;
using FusionBI.Application.Settings;
using FusionBI.Domain.Settings;
using Microsoft.AspNetCore.DataProtection;

namespace FusionBI.Api.Endpoints;

/// <summary>其他系統換 token：內容可以省略；選填報表 id（回傳完整網址）與使用者名稱（只記在紀錄裡）。</summary>
public sealed record EmbedTokenRequest(string? ReportId, string? User);

public sealed record EmbedSessionRequest(string Token);

public sealed record EmbedAskRequest(
    string? Question,
    IReadOnlyList<FusionBI.Application.Ai.ChatTurn>? History,
    FusionBI.Application.Ai.AskFocus? Focus,
    IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? Parameters,
    /// <summary>快照畫面：根據發佈當時的結果回答</summary>
    bool? Snapshot);

/// <summary>
/// 讓其他系統用 iframe 嵌入報表：
/// 1. 其他系統的後端：POST /api/embed/token（X-Api-Key，不用帶內容）→ 短效、只能用一次的 token。
/// 2. iframe 打開 /embed/{報表}?token=…（或常駐畫面 /view/{報表}?token=…） → 前端呼叫 POST /api/embed/{報表}/session 換成「嵌入連線」（cookie）。
/// 3. 之後只能用 /api/embed/{報表}/report、/run、/snapshot 看這一份報表（唯讀），閒置太久或超過最長時間就失效。
/// 嵌入連線和登入是分開的：拿不到其他報表、設定、Copilot 或任何其他 API。
/// </summary>
public static class EmbedEndpoints
{
    /// <summary>token：沒有綁定報表時（ReportId = null），可以打開任何一份報表（由 iframe 的網址決定）。</summary>
    private sealed record Ticket(string AppId, string? ReportId, string? User, DateTimeOffset Expires);

    /// <summary>嵌入連線（存在 cookie，以 Data Protection 加密簽章）。</summary>
    private sealed record Session(string AppId, string ReportId, string? User, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

    private static readonly ConcurrentDictionary<string, Ticket> Tickets = new(StringComparer.Ordinal);
    private const string Purpose = "FusionBI.Embed.v1";

    /// <summary>每份報表一個 cookie：同一個頁面嵌入多份報表時互不影響。報表 id 只有小寫英數與 -，可以直接當 cookie 名稱。</summary>
    private static string CookieName(string reportId) => "fusionbi.embed." + reportId;

    private static CookieOptions CookieOptionsFor(HttpRequest req, TimeSpan maxAge) => new()
    {
        HttpOnly = true,
        Secure = req.IsHttps,
        // https 時用 None：嵌入的網站和 FusionBI 不同網域也帶得到；http（內網 / 本機）只能用 Lax（同網域的 iframe 可以）
        SameSite = req.IsHttps ? SameSiteMode.None : SameSiteMode.Lax,
        Path = (req.PathBase.HasValue ? req.PathBase.Value : "") + "/",
        MaxAge = maxAge,
        IsEssential = true,
    };

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void Sweep()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (k, v) in Tickets) if (v.Expires < now) Tickets.TryRemove(k, out _);
    }

    private static IResult Denied(string message) =>
        Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "嵌入連線無效", detail: message);

    /// <summary>讀取並檢查這份報表的嵌入連線；有效就延長閒置時間。</summary>
    private static async Task<(Session? Session, EmbedApp? App, string? Error)> ReadSessionAsync(
        HttpContext http, string reportId, ISettingsStore settings, IDataProtectionProvider dp, CancellationToken ct, bool slide = true)
    {
        var raw = http.Request.Cookies[CookieName(reportId)];
        if (raw is null) return (null, null, "沒有嵌入連線，請從原系統開啟這份報表。");
        Session? s;
        try { s = JsonSerializer.Deserialize<Session>(dp.CreateProtector(Purpose).Unprotect(raw)); }
        catch (Exception e) when (e is CryptographicException or JsonException) { return (null, null, "嵌入連線無效，請從原系統重新開啟。"); }
        if (s is null || s.ReportId != reportId) return (null, null, "嵌入連線無效，請從原系統重新開啟。");

        var embed = (await settings.GetAsync(ct)).Embed ?? new EmbedSettings();
        var now = DateTimeOffset.UtcNow;
        if (s.ExpiresAt < now) return (null, null, "嵌入連線已過期（閒置太久），請從原系統重新開啟。");
        if (embed.MaxHours > 0 && s.IssuedAt.AddHours(embed.MaxHours) < now) return (null, null, "嵌入連線已超過最長時間，請從原系統重新開啟。");
        // 系統被停用、刪除或不再開放這份報表：已經開著的畫面也立即失效
        var app = embed.Apps.FirstOrDefault(a => a.Id == s.AppId);
        if (app is null || !app.Enabled) return (null, null, "這個系統已經不能嵌入報表，請聯絡 FusionBI 管理員。");

        // 閒置時間：剩不到一半就延長（不必每次都換 cookie）
        var idle = TimeSpan.FromMinutes(embed.IdleMinutes);
        if (slide && s.ExpiresAt - now < idle / 2)
        {
            s = s with { ExpiresAt = now + idle };
            Write(http, dp, s, idle);
        }
        return (s, app, null);
    }

    private static void Write(HttpContext http, IDataProtectionProvider dp, Session s, TimeSpan idle) =>
        http.Response.Cookies.Append(CookieName(s.ReportId), dp.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(s)), CookieOptionsFor(http.Request, idle));

    public static void MapEmbedEndpoints(this IEndpointRouteBuilder routes)
    {
        var g = routes.MapGroup("/api/embed").WithTags("Embed").AllowAnonymous();

        // 1. 其他系統的後端換 token（只在伺服器之間；API 金鑰不能放在網頁裡）。不用帶內容
        g.MapPost("/token", async (HttpContext http, SettingsService service, ISettingsStore settings,
            IReportRepository reports, ILoggerFactory logs, CancellationToken ct) =>
        {
            var log = logs.CreateLogger("FusionBI.Embed");
            var key = http.Request.Headers["X-Api-Key"].ToString();
            if (key.Length == 0 && http.Request.Headers.Authorization.ToString() is { } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                key = auth[7..].Trim();
            var app = await service.FindEmbedAppByKeyAsync(key, ct);
            if (app is null) return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "API 金鑰無效", detail: "請在標頭 X-Api-Key 帶入 FusionBI「設定 → 嵌入」產生的金鑰（系統可能已被停用或金鑰已重新產生）。");

            // 只允許設定的位址來換 token（對方系統後端的 IP / 範圍 / 主機名稱）
            var caller = http.Connection.RemoteIpAddress;
            if (app.AllowedCallers.Count > 0 && (caller is null || !await CallerAllowedAsync(app, caller, ct)))
            {
                log.LogWarning("嵌入 token 被拒：系統「{App}」，呼叫端 {Ip} 不在允許的位址", app.Name, caller);
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "這個位址不能換 token",
                    detail: $"呼叫端位址 {caller} 不在「{app.Name}」允許的位址中，請 FusionBI 管理員到「設定 → 嵌入」加入。");
            }

            // 內容可以省略；有帶報表 id 就順便檢查並回傳完整網址
            EmbedTokenRequest? body = null;
            if (http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0)
            {
                try { body = await http.Request.ReadFromJsonAsync<EmbedTokenRequest>(ct); }
                catch (JsonException) { return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "內容格式不正確", detail: "內容可以省略；要帶的話請用 JSON，例如 {\"reportId\": \"sales-overview\"}。"); }
            }
            var reportId = body?.ReportId?.Trim() is { Length: > 0 } r ? r : null;
            if (reportId is not null && await reports.GetAsync(reportId, ct) is null)
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "找不到報表", detail: $"找不到報表「{reportId}」。");

            Sweep();
            var embed = (await settings.GetAsync(ct)).Embed ?? new EmbedSettings();
            var user = body?.User is { Length: > 0 } u ? (u.Length > 100 ? u[..100] : u) : null;
            var token = NewToken();
            var expires = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(app.TokenSeconds, 10, 600));
            Tickets[token] = new Ticket(app.Id, reportId, user, expires);
            log.LogInformation("嵌入 token：系統「{App}」、呼叫端 {Ip}、報表 {Report}", app.Name, caller, reportId ?? "（由網址決定）");

            var baseUrl = embed.PublicBaseUrl.Length > 0 ? embed.PublicBaseUrl : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            return Results.Ok(new
            {
                token,
                expiresAt = expires,
                // iframe 網址：{embedUrl}{報表 id}?token=…（有帶報表 id 時直接給完整網址）
                embedUrl = baseUrl + "/embed/",
                url = reportId is null ? null : $"{baseUrl}/embed/{Uri.EscapeDataString(reportId)}?token={token}",
            });
        });

        // 1b. 管理員在「發佈」視窗直接幫某個系統產生 token（預覽、貼到電視牆用；已登入管理員，不檢查呼叫端位址）
        //     appId = "publish"：內建的「發佈視窗」系統，第一次使用時自動建立（不用先到設定新增、沒有金鑰）
        routes.MapPost("/api/settings/embed/apps/{appId}/token", async (string appId, EmbedTokenRequest? body, HttpContext http,
            ISettingsStore settings, SettingsService service, IReportRepository reports, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (appId == EmbedApp.PublishId) await service.EnsurePublishEmbedAppAsync(ct);
            var embed = (await settings.GetAsync(ct)).Embed ?? new EmbedSettings();
            var app = embed.Apps.FirstOrDefault(a => a.Id == appId);
            if (app is null) return Results.NotFound();
            if (!app.Enabled) return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "這個系統已停用", detail: $"「{app.Name}」已停用，請先到「設定 → 嵌入」啟用。");
            var reportId = body?.ReportId?.Trim() is { Length: > 0 } r ? r : null;
            if (reportId is not null && await reports.GetAsync(reportId, ct) is null)
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "找不到報表", detail: $"找不到報表「{reportId}」，請先儲存報表。");

            Sweep();
            var token = NewToken();
            var expires = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(app.TokenSeconds, 10, 600));
            Tickets[token] = new Ticket(app.Id, reportId, null, expires);
            logs.CreateLogger("FusionBI.Embed").LogInformation("管理員 {Admin} 在發佈視窗產生嵌入 token：系統「{App}」、報表 {Report}",
                http.User.Identity?.Name ?? "?", app.Name, reportId ?? "（由網址決定）");
            return Results.Ok(new { token, expiresAt = expires, seconds = Math.Clamp(app.TokenSeconds, 10, 600) });
        }).WithTags("Settings").RequireAuthorization(Policies.Admin);

        // 2. iframe 的網頁用 token 換成嵌入連線（token 用過就作廢）
        g.MapPost("/{reportId}/session", async (string reportId, EmbedSessionRequest body, HttpContext http, ISettingsStore settings,
            IReportRepository reports, IDataProtectionProvider dp, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(body.Token) || !Tickets.TryRemove(body.Token, out var t) || t.Expires < DateTimeOffset.UtcNow)
                return Denied("這個嵌入網址已經用過或過期了（token 只能用一次，而且只在幾十秒內有效）。請從原系統重新開啟。");
            if (t.ReportId is not null && t.ReportId != reportId) return Denied("token 和報表不符。");
            var embed = (await settings.GetAsync(ct)).Embed ?? new EmbedSettings();
            var app = embed.Apps.FirstOrDefault(a => a.Id == t.AppId);
            if (app is null || !app.Enabled) return Denied("這個系統已經不能嵌入報表。");
            if (await reports.GetAsync(reportId, ct) is null) return Denied($"找不到報表「{reportId}」，請確認網址裡的報表 id。");

            var idle = TimeSpan.FromMinutes(embed.IdleMinutes);
            var now = DateTimeOffset.UtcNow;
            var s = new Session(app.Id, reportId, t.User, now, now + idle);
            Write(http, dp, s, idle);
            logs.CreateLogger("FusionBI.Embed").LogInformation("嵌入連線開始：系統「{App}」、報表 {Report}、使用者 {User}", app.Name, reportId, t.User ?? "（未提供）");
            return Results.Ok(new { app = app.Name, expiresAt = s.ExpiresAt, maxUntil = embed.MaxHours > 0 ? now.AddHours(embed.MaxHours) : (DateTimeOffset?)null });
        });

        // 3. 嵌入連線只能看這一份報表：規格與執行結果（唯讀）
        g.MapGet("/{reportId}/report", async (string reportId, HttpContext http, ISettingsStore settings, IDataProtectionProvider dp,
            IReportRepository reports, CancellationToken ct) =>
        {
            var (s, _, error) = await ReadSessionAsync(http, reportId, settings, dp, ct);
            if (s is null) return Denied(error!);
            var spec = await reports.GetAsync(reportId, ct);
            if (spec is null) return Results.NotFound();
            spec.Brief = null; // 製作說明是內部用的，不給嵌入畫面
            return Results.Ok(spec);
        });

        // 常駐畫面的快照模式（/view/{報表}?mode=snapshot）：最後一次「發佈」保存的結果
        g.MapGet("/{reportId}/snapshot", async (string reportId, HttpContext http, ISettingsStore settings, IDataProtectionProvider dp,
            ISnapshotStore snapshots, CancellationToken ct) =>
        {
            var (s, _, error) = await ReadSessionAsync(http, reportId, settings, dp, ct);
            if (s is null) return Denied(error!);
            if (await snapshots.GetAsync(reportId, ct) is not { } snap) return Results.NotFound();
            if (snap.IsExpired(DateTimeOffset.Now)) return SnapshotResults.Expired(snap);
            snap.Spec.Brief = null;
            return Results.Ok(snap);
        });

        g.MapPost("/{reportId}/run", async (string reportId, RunReportRequest? body, HttpContext http, ISettingsStore settings, IDataProtectionProvider dp,
            IReportRepository reports, ReportExecutionService exec, CancellationToken ct) =>
        {
            var (s, _, error) = await ReadSessionAsync(http, reportId, settings, dp, ct);
            if (s is null) return Denied(error!);
            var spec = await reports.GetAsync(reportId, ct);
            if (spec is null) return Results.NotFound();
            // 一律執行已儲存的報表規格（不接受前端送來的規格或 SQL），篩選條件是結構化的欄位 / 值
            return Results.Ok(await exec.RunAsync(spec, new RunOptions(body?.Parameters, body?.Filters, body?.PageId, body?.Refresh ?? false), ct));
        });

        // 這個畫面能不能用 Copilot（系統有沒有設定 AI）
        g.MapGet("/{reportId}/copilot", async (string reportId, HttpContext http, ISettingsStore settings, IDataProtectionProvider dp,
            ILlmClientFactory llm, CancellationToken ct) =>
        {
            var (s, _, error) = await ReadSessionAsync(http, reportId, settings, dp, ct);
            if (s is null) return Denied(error!);
            return Results.Ok(new { available = await llm.CreateAsync(ct) is not null, perHour = AskQuota.PerHour });
        });

        // 唯讀 Copilot：只能問這份報表的資料（不能修改）；快照畫面只根據發佈當時的結果回答
        g.MapPost("/{reportId}/ask", async (string reportId, EmbedAskRequest body, HttpContext http, ISettingsStore settings, IDataProtectionProvider dp,
            IReportRepository reports, ISnapshotStore snapshots, FusionBI.Application.Ai.AskService ask, CancellationToken ct) =>
        {
            var (s, _, error) = await ReadSessionAsync(http, reportId, settings, dp, ct);
            if (s is null) return Denied(error!);
            var question = body.Question?.Trim() ?? "";
            if (question.Length == 0) return FusionBI.Api.Infrastructure.Validation.Problem(["請輸入問題。"]);
            if (question.Length > MaxQuestionLength) return FusionBI.Api.Infrastructure.Validation.Problem([$"問題太長了（最多 {MaxQuestionLength} 字）。"]);
            if (!AskQuota.TryTake($"{s.AppId}|{http.Connection.RemoteIpAddress}", out var retry))
                return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "提問次數太多",
                    detail: $"這個畫面每小時最多問 {AskQuota.PerHour} 次，請 {Math.Max(1, (int)Math.Ceiling(retry.TotalMinutes))} 分鐘後再試。");

            var spec = await reports.GetAsync(reportId, ct);
            if (spec is null) return Results.NotFound();
            spec.Brief = null;
            spec.Access = null;
            ReportSnapshot? snap = null;
            if (body.Snapshot == true && (snap = await snapshots.GetAsync(reportId, ct)) is null)
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "找不到快照", detail: "這份報表還沒有發佈快照。");
            if (snap?.IsExpired(DateTimeOffset.Now) == true) return SnapshotResults.Expired(snap);

            var history = (body.History ?? []).TakeLast(12)
                .Select(t => t with { Content = t.Content.Length > 4000 ? t.Content[..4000] : t.Content })
                .ToList();
            var request = new FusionBI.Application.Ai.AskRequest(question, history, spec, body.Focus, body.Parameters);
            return Results.Ok(await ask.AskAsync(request, ct, new FusionBI.Application.Ai.AskLock(snap?.Spec ?? spec, snap)));
        });
    }

    private const int MaxQuestionLength = 1000;

    /// <summary>沒有登入的畫面也能用 Copilot：每個系統 + 來源位址每小時最多問 30 次（AI 用量算在系統上）。</summary>
    private static class AskQuota
    {
        public const int PerHour = 30;
        private static readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> Calls = new();

        public static bool TryTake(string key, out TimeSpan retryAfter)
        {
            var now = DateTimeOffset.UtcNow;
            var q = Calls.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
            lock (q)
            {
                while (q.Count > 0 && now - q.Peek() > TimeSpan.FromHours(1)) q.Dequeue();
                if (q.Count >= PerHour)
                {
                    retryAfter = q.Peek().AddHours(1) - now;
                    return false;
                }
                q.Enqueue(now);
                retryAfter = TimeSpan.Zero;
                return true;
            }
        }
    }

    /// <summary>呼叫端是否在允許的位址：IP、IP 範圍，或主機名稱（解析成 IP 比對，結果快取 5 分鐘）。</summary>
    private static async Task<bool> CallerAllowedAsync(EmbedApp app, System.Net.IPAddress caller, CancellationToken ct)
    {
        foreach (var entry in app.AllowedCallers)
        {
            IEnumerable<System.Net.IPAddress>? resolved = null;
            if (CallerAddress.IsHostName(entry)) resolved = await ResolveAsync(entry, ct);
            if (CallerAddress.Matches(entry, caller, resolved)) return true;
        }
        return false;
    }

    private static readonly ConcurrentDictionary<string, (System.Net.IPAddress[] Ips, DateTimeOffset At)> Dns = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<System.Net.IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (Dns.TryGetValue(host, out var hit) && hit.At > DateTimeOffset.UtcNow.AddMinutes(-5)) return hit.Ips;
        System.Net.IPAddress[] ips;
        try { ips = await System.Net.Dns.GetHostAddressesAsync(host, ct); }
        catch (System.Net.Sockets.SocketException) { ips = []; }
        Dns[host] = (ips, DateTimeOffset.UtcNow);
        return ips;
    }

    /// <summary>
    /// /embed/{報表} 網頁：只允許這個系統設定的網站用 iframe 嵌入（Content-Security-Policy: frame-ancestors）。
    /// 由網址上的 token（第一次開啟）或嵌入連線（重新整理）判斷是哪個系統。判斷不出來（沒有 token、已過期）時不限制，
    /// 讓畫面顯示「請從原系統開啟」——這時沒有任何資料。
    /// </summary>
    public static IApplicationBuilder UseEmbedFrameGuard(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        // /embed/{報表}（iframe）和 /view/{報表}（常駐畫面）都用 token 開啟
        PathString rest = default;
        if ((http.Request.Path.StartsWithSegments("/embed", out rest) || http.Request.Path.StartsWithSegments("/view", out rest)) && rest.Value is { Length: > 1 } r)
        {
            var reportId = Uri.UnescapeDataString(r.TrimStart('/').Split('/')[0]);
            var settings = http.RequestServices.GetRequiredService<ISettingsStore>();
            var embed = (await settings.GetAsync(http.RequestAborted)).Embed ?? new EmbedSettings();
            string? appId = null;
            if (http.Request.Query["token"].ToString() is { Length: > 0 } token && Tickets.TryGetValue(token, out var t) && (t.ReportId is null || t.ReportId == reportId))
                appId = t.AppId;
            else
            {
                var (s, _, _) = await ReadSessionAsync(http, reportId, settings, http.RequestServices.GetRequiredService<IDataProtectionProvider>(), http.RequestAborted, slide: false);
                appId = s?.AppId;
            }
            var target = embed.Apps.FirstOrDefault(a => a.Id == appId);
            var ancestors = target is null || target.AllowedOrigins.Count == 0 ? "*" : "'self' " + string.Join(' ', target.AllowedOrigins);
            http.Response.Headers.ContentSecurityPolicy = $"frame-ancestors {ancestors}";
            http.Response.Headers["Referrer-Policy"] = "no-referrer"; // 網址上的 token 不外流
        }
        await next();
    });
}
