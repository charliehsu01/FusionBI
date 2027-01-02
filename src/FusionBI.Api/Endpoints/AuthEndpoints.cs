using System.Security.Claims;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Users;
using FusionBI.Domain.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using FusionBI.Domain.Settings;
using FusionBI.Infrastructure.Auth;
using FusionBI.Application.Common;

namespace FusionBI.Api.Endpoints;

/// <summary>授權政策名稱。</summary>
public static class Policies
{
    public const string Admin = "Admin";
    /// <summary>角色與工具權限：系統管理員或工具管理員</summary>
    public const string AccessAdmin = "AccessAdmin";
    public const string StampClaim = "fusionbi:stamp";
}

/// <summary>登入、登出、第一次建立管理員、修改自己的密碼。</summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth").WithTags("Auth");

        // 前端啟動時呼叫：是否已登入、是否需要建立第一位管理員
        g.MapGet("/me", async (HttpContext http, UserService users, ISettingsStore settings, DefaultAdmin admin, CancellationToken ct) =>
        {
            var needsSetup = await users.NeedsSetupAsync(ct);
            var id = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            var user = id is null ? null : await users.FindAsync(id, ct);
            var all = await settings.GetAsync(ct);
            var general = all.General;
            var entra = all.EntraId;
            // Demo 模式：登入頁顯示預設管理員帳號（只在預設密碼仍有效時）
            var demo = general.DemoMode ? await users.DemoAccountAsync(admin, ct) : null;
            var login = LoginSettings.Effective(all);
            var company = all.CompanySso ?? new CompanySsoSettings();
            return Results.Ok(new
            {
                needsSetup,
                openLogin = true, // 帳號密碼一律開放註冊（是否允許一般員工用帳號密碼，由登入方式決定）
                demoMode = general.DemoMode,
                demoAccount = demo is null ? null : new { username = demo.Username, password = demo.Password },
                entra = new { enabled = login.Method == LoginMethod.EntraId && entra.IsConfigured, buttonText = entra.ButtonText, mode = entra.Mode },
                companySso = new { enabled = login.Method == LoginMethod.CompanySso && company.IsConfigured, buttonText = company.ButtonText },
                login = new { method = login.Method, allowMemberPassword = login.MembersMayUsePassword, autoRedirect = login.AutoRedirect },
                user = user is null || user.Disabled ? null : Info(user, general.DemoMode, IsSsoSession(http.User)),
                branding = PublicBranding(all.Branding),
                // 快照畫面的浮水印（看快照的人要先知道文字與大小）
                snapshot = new { watermark = (all.Snapshot ?? new SnapshotSettings()).EffectiveWatermark(), watermarkSize = (all.Snapshot ?? new SnapshotSettings()).EffectiveWatermarkSize() },
            });
        }).AllowAnonymous();

        // 上傳的 logo（登入前也要看得到）。SVG 一律當成圖片、禁止執行任何程式
        g.MapGet("/logo", async (HttpContext http, ISettingsStore settings, CancellationToken ct) =>
        {
            var b = (await settings.GetAsync(ct)).Branding;
            if (BrandingRules.Decode(b?.CustomLogo) is not { } logo) return Results.NotFound();
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.File(logo.Bytes, logo.ContentType);
        }).AllowAnonymous();

        // 分頁小圖示：內建圖示回傳 PNG（Safari 不吃 SVG favicon）；上傳的 logo 原樣回傳（SVG 的話 Safari 仍會顯示字母）
        g.MapGet("/favicon", async (HttpContext http, ISettingsStore settings, CancellationToken ct) =>
        {
            var b = (await settings.GetAsync(ct)).Branding;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "no-cache";
            if (b?.Icon == BrandingRules.Custom && BrandingRules.Decode(b.CustomLogo) is { } logo)
            {
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
                return Results.File(logo.Bytes, logo.ContentType);
            }
            return Results.File(FusionBI.Api.Infrastructure.BrandFavicons.Preset(b?.Icon), "image/png");
        }).AllowAnonymous();

        g.MapPost("/login", async (LoginRequest body, HttpContext http, UserService users, ISettingsStore settings, CancellationToken ct) =>
        {
            var all = await settings.GetAsync(ct);
            var general = all.General;
            var login = LoginSettings.Effective(all);
            // 新的帳號密碼第一次登入就自動建立成一般員工（沒有角色、看不到工具，由工具管理員分配）。
            // 使用單一登入、且沒有允許一般員工用帳號密碼時，不會自動建立帳號，帳號密碼只留給系統管理員
            var (user, error) = await users.LoginAsync(body, ct, login.MembersMayUsePassword);
            if (user is null)
            {
                // 事件紀錄：登入失敗（記下輸入的帳號，不記密碼）
                var name = body.Username?.Trim() ?? "";
                http.RequestServices.GetRequiredService<FusionBI.Application.Audit.IAuditLog>().Record(new(
                    DateTimeOffset.UtcNow, "登入", "登入失敗", "user", null, null, name.Length > 100 ? name[..100] : name, Detail: error));
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "登入失敗", detail: error);
            }
            if (user.Role != UserRole.Admin && !login.MembersMayUsePassword)
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "登入失敗",
                    detail: (login.Method == LoginMethod.EntraId ? "請用 Microsoft 帳號登入" : "請用公司帳號登入") + "（登入頁上的單一登入按鈕）。帳號密碼登入只開放給系統管理員。");
            await SignInAsync(http, user);
            return Results.Ok(Info(user, general.DemoMode));
        }).AllowAnonymous();

        g.MapPost("/setup", async (SetupRequest body, HttpContext http, UserService users, CancellationToken ct) =>
        {
            var user = await users.SetupAsync(body, ct);
            await SignInAsync(http, user);
            return Results.Ok(UserInfo.From(user));
        }).AllowAnonymous();

        g.MapPost("/logout", async (HttpContext http, ISettingsStore settings, UserService users, CancellationToken ct) =>
        {
            var id = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            var user = id is null ? null : await users.FindAsync(id, ct);
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            // 用公司帳號登入的人：一併登出公司登入中心，否則回到登入頁又會直接登入
            var all = await settings.GetAsync(ct);
            var company = all.CompanySso ?? new CompanySsoSettings();
            if (user?.ExternalProvider == CompanyProvider && company.LogoutUrl.Length > 0)
            {
                var back = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/login?loggedOut=1";
                return Results.Ok(new { redirect = CompanySsoUrls.WithReturnUrl(EnvExpander.Expand(company.LogoutUrl) ?? "", company.ReturnUrlParameter, back, appendWhenNoPlaceholder: false) });
            }
            return Results.Ok(new { redirect = (string?)null });
        }).AllowAnonymous();

        MapEntraEndpoints(g);
        MapCompanySsoEndpoints(g);

        g.MapPost("/password", async (ChangePasswordRequest body, HttpContext http, UserService users, CancellationToken ct) =>
        {
            var user = await users.ChangePasswordAsync(CurrentUserId(http), body, ct);
            await SignInAsync(http, user, audit: false); // 密碼變更後更新 cookie（舊裝置上的登入會失效）
            return Results.NoContent();
        });

        return api;
    }

    // ── Microsoft Entra ID（OpenID Connect 授權碼 + PKCE） ──

    private const string EntraCookie = "fusionbi.entra";
    private sealed record EntraState(string State, string Nonce, string Verifier, string ReturnUrl, DateTimeOffset Expires);

    private static string Random32() => EntraIdClient.Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>回呼網址：管理員有指定就用指定的，否則依目前網址（含 IIS 虛擬目錄）產生。</summary>
    public static string EntraRedirectUri(HttpRequest req, EntraIdSettings s) =>
        string.IsNullOrWhiteSpace(s.RedirectUri) ? $"{req.Scheme}://{req.Host}{req.PathBase}{s.CallbackPath}" : s.RedirectUri;

    public sealed record SpaCompleteRequest(string IdToken, string State);

    /// <summary>只允許站內相對路徑，避免被拿來轉址到外部網站。</summary>
    private static string SafeReturnUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal) ? url : "/";

    private static IResult ToLoginWithError(HttpRequest req, string message) =>
        Results.Redirect($"{req.PathBase}/login?entraError={Uri.EscapeDataString(message)}");

    /// <summary>這次登入的 state / nonce / PKCE verifier：加密後放在只有登入端點讀得到的 HttpOnly cookie。</summary>
    private static void AppendStateCookie(HttpContext http, IDataProtectionProvider dp, EntraState st) =>
        http.Response.Cookies.Append(EntraCookie, dp.CreateProtector("FusionBI.Entra.v1").Protect(JsonSerializer.Serialize(st)), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax, // Microsoft 轉回來是一般的 GET 導覽，Lax 會帶上 cookie
            Path = (http.Request.PathBase.Value ?? "") + "/api/auth/entra",
            MaxAge = TimeSpan.FromMinutes(10),
        });

    /// <summary>讀出並刪除 state cookie（每次登入只能用一次）。</summary>
    private static EntraState? ReadStateCookie(HttpContext http, IDataProtectionProvider dp)
    {
        var raw = http.Request.Cookies[EntraCookie];
        http.Response.Cookies.Delete(EntraCookie, new CookieOptions { Path = (http.Request.PathBase.Value ?? "") + "/api/auth/entra" });
        if (raw is null) return null;
        try
        {
            return JsonSerializer.Deserialize<EntraState>(dp.CreateProtector("FusionBI.Entra.v1").Unprotect(raw));
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static void MapEntraEndpoints(RouteGroupBuilder g)
    {
        // 登入頁按「使用 Microsoft 帳號登入」→ 轉到 Microsoft 登入
        g.MapGet("/entra/login", async (string? returnUrl, HttpContext http, ISettingsStore settings, EntraIdClient entra,
            IDataProtectionProvider dp, CancellationToken ct) =>
        {
            var s = (await settings.GetAsync(ct)).EntraId;
            if (!s.Enabled || !s.IsConfigured || s.Mode != EntraLoginMode.Web) return ToLoginWithError(http.Request, "Entra ID 登入目前沒有啟用。");
            var st = new EntraState(Random32(), Random32(), Random32() + Random32(), SafeReturnUrl(returnUrl), DateTimeOffset.UtcNow.AddMinutes(10));
            string url;
            try
            {
                url = await entra.BuildAuthorizeUrlAsync(s, EntraRedirectUri(http.Request, s), st.State, st.Nonce, st.Verifier, ct);
            }
            catch (EntraLoginException e)
            {
                return ToLoginWithError(http.Request, e.Message);
            }
            AppendStateCookie(http, dp, st);
            return Results.Redirect(url);
        }).AllowAnonymous();

        // ── SPA 模式 ──
        // ① 前端要開始登入：回傳端點、client id、回傳網址，以及這次登入的 state / nonce（同時寫進 HttpOnly cookie）
        g.MapPost("/entra/spa/start", async (HttpContext http, ISettingsStore settings, EntraIdClient entra, IDataProtectionProvider dp, CancellationToken ct) =>
        {
            var s = (await settings.GetAsync(ct)).EntraId;
            if (!s.Enabled || !s.IsConfigured || s.Mode != EntraLoginMode.Spa)
                return Results.Problem(statusCode: 400, title: "登入失敗", detail: "Entra ID（SPA 模式）登入目前沒有啟用。");
            (string authorize, string token) endpoints;
            try { endpoints = await entra.GetEndpointsAsync(s, ct); }
            catch (EntraLoginException e) { return Results.Problem(statusCode: 400, title: "登入失敗", detail: e.Message); }

            var st = new EntraState(Random32(), Random32(), "", "/", DateTimeOffset.UtcNow.AddMinutes(10));
            AppendStateCookie(http, dp, st);
            return Results.Ok(new
            {
                authorizationEndpoint = endpoints.authorize,
                tokenEndpoint = endpoints.token,
                clientId = s.ClientId,
                redirectUri = EntraRedirectUri(http.Request, s),
                state = st.State,
                nonce = st.Nonce,
            });
        }).AllowAnonymous();

        // ② 前端換到 ID token 後交回來：比對 state、驗證 token（nonce 必須是 ① 發給這個瀏覽器的），通過才登入
        g.MapPost("/entra/spa/complete", async (SpaCompleteRequest body, HttpContext http, ISettingsStore settings, EntraIdClient entra,
            UserService users, IDataProtectionProvider dp, ILoggerFactory logs, CancellationToken ct) =>
        {
            var st = ReadStateCookie(http, dp);
            if (st is null || st.Expires < DateTimeOffset.UtcNow || st.State != body.State)
                return Results.Problem(statusCode: 400, title: "登入失敗", detail: "登入逾時或驗證資訊不符，請重新按一次 Microsoft 登入。");

            var s = (await settings.GetAsync(ct)).EntraId;
            if (!s.Enabled || !s.IsConfigured || s.Mode != EntraLoginMode.Spa)
                return Results.Problem(statusCode: 400, title: "登入失敗", detail: "Entra ID（SPA 模式）登入目前沒有啟用。");

            EntraIdentity id;
            try
            {
                id = await entra.ValidateAsync(s, body.IdToken ?? "", st.Nonce, ct);
            }
            catch (EntraLoginException e)
            {
                logs.CreateLogger("FusionBI.EntraId").LogWarning("Entra ID（SPA）登入失敗：{Message}", e.Message);
                return Results.Problem(statusCode: 400, title: "登入失敗", detail: e.Message);
            }

            var (user, error) = await users.ExternalLoginAsync(
                new ExternalIdentity("entra", $"{id.TenantId}:{id.ObjectId}", id.Username, id.Email, id.DisplayName),
                s.AutoCreateUsers, s.AllowedDomains, ct);
            if (user is null) return Results.Problem(statusCode: 403, title: "登入失敗", detail: error ?? "登入失敗。");

            await SignInAsync(http, user, sso: true);
            var general = (await settings.GetAsync(ct)).General;
            return Results.Ok(Info(user, general.DemoMode, sso: true));
        }).AllowAnonymous();

        // Microsoft 登入完成後轉回這裡（Web 模式）
        g.MapGet("/entra/callback", async (HttpContext http, ISettingsStore settings, EntraIdClient entra, UserService users,
            IDataProtectionProvider dp, ILoggerFactory logs, CancellationToken ct) =>
        {
            var req = http.Request;
            var st = ReadStateCookie(http, dp);

            if (req.Query["error"].ToString() is { Length: > 0 } err)
            {
                var desc = req.Query["error_description"].ToString().Split('\n')[0];
                return ToLoginWithError(req, err == "access_denied" ? "已取消 Microsoft 登入。" : $"Microsoft 登入失敗：{desc}");
            }

            if (st is null || st.Expires < DateTimeOffset.UtcNow || st.State != req.Query["state"].ToString())
                return ToLoginWithError(req, "登入逾時或驗證資訊不符，請重新按一次「使用 Microsoft 帳號登入」。");

            var all = await settings.GetAsync(ct);
            var s = all.EntraId;
            if (!s.Enabled || !s.IsConfigured || s.Mode != EntraLoginMode.Web) return ToLoginWithError(req, "Entra ID 登入目前沒有啟用。");

            EntraIdentity id;
            try
            {
                id = await entra.RedeemAsync(s, req.Query["code"].ToString(), EntraRedirectUri(req, s), st.Verifier, st.Nonce, ct);
            }
            catch (EntraLoginException e)
            {
                logs.CreateLogger("FusionBI.EntraId").LogWarning("Entra ID 登入失敗：{Message}", e.Message);
                return ToLoginWithError(req, e.Message);
            }

            var (user, error) = await users.ExternalLoginAsync(
                new ExternalIdentity("entra", $"{id.TenantId}:{id.ObjectId}", id.Username, id.Email, id.DisplayName),
                s.AutoCreateUsers, s.AllowedDomains, ct);
            if (user is null) return ToLoginWithError(req, error ?? "登入失敗。");

            await SignInAsync(http, user, sso: true);
            return Results.Redirect((req.PathBase.Value ?? "") + st.ReturnUrl);
        }).AllowAnonymous();
    }

    // ── 公司內部登入（自訂 token 驗證） ──

    public const string CompanyProvider = "company";
    private const string SsoCookie = "fusionbi.sso";
    private sealed record SsoState(string Nonce, string ReturnUrl, string? ProbeAdminId, DateTimeOffset Expires);

    /// <summary>管理員「實際登入一次」的結果（不登入，只給設定頁看），10 分鐘內有效。</summary>
    public sealed record SsoProbeResult(CompanySsoProbe Result, string AdminId, string TokenSource, string TokenName, bool TokenFound,
        IReadOnlyList<string> CookieNames, IReadOnlyList<string> ParameterNames, DateTimeOffset Expires);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SsoProbeResult> Probes = new();

    public static SsoProbeResult? TakeProbe(string id, string adminId)
    {
        foreach (var (k, v) in Probes) if (v.Expires < DateTimeOffset.UtcNow) Probes.TryRemove(k, out _);
        return Probes.TryGetValue(id, out var r) && r.AdminId == adminId ? r : null;
    }

    /// <summary>公司登入中心要導回的網址：管理員有指定就用指定的，否則依目前網址（含 IIS 虛擬目錄）產生。</summary>
    public static string SsoCallbackUrl(HttpRequest req, CompanySsoSettings s) =>
        s.CallbackUrl.Length > 0 ? s.CallbackUrl : $"{req.Scheme}://{req.Host}{req.PathBase}{CompanySsoValidator.CallbackPath}";

    private static string SsoCookiePath(HttpRequest req) => (req.PathBase.Value ?? "") + "/api/auth/sso";

    private static void AppendSsoState(HttpContext http, IDataProtectionProvider dp, SsoState st) =>
        http.Response.Cookies.Append(SsoCookie, dp.CreateProtector("FusionBI.CompanySso.v1").Protect(JsonSerializer.Serialize(st)), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            // 有些登入中心用表單 POST 導回來：https 時用 None 才帶得回來；http（本機測試）只能用 Lax
            SameSite = http.Request.IsHttps ? SameSiteMode.None : SameSiteMode.Lax,
            Path = SsoCookiePath(http.Request),
            MaxAge = TimeSpan.FromMinutes(10),
        });

    private static SsoState? ReadSsoState(HttpContext http, IDataProtectionProvider dp)
    {
        var raw = http.Request.Cookies[SsoCookie];
        http.Response.Cookies.Delete(SsoCookie, new CookieOptions { Path = SsoCookiePath(http.Request), Secure = http.Request.IsHttps, SameSite = http.Request.IsHttps ? SameSiteMode.None : SameSiteMode.Lax });
        if (raw is null) return null;
        try
        {
            var st = JsonSerializer.Deserialize<SsoState>(dp.CreateProtector("FusionBI.CompanySso.v1").Unprotect(raw));
            return st is null || st.Expires < DateTimeOffset.UtcNow ? null : st;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static IResult ToLoginWithSsoError(HttpRequest req, string message) =>
        Results.Redirect($"{req.PathBase}/login?ssoError={Uri.EscapeDataString(message)}");

    private static string? ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    /// <summary>依設定從 cookie 或網址參數 / 表單欄位取得 token。</summary>
    private static async Task<string?> ReadTokenAsync(HttpRequest req, CompanySsoSettings s, CancellationToken ct)
    {
        if (s.TokenSource == SsoTokenSource.Cookie) return req.Cookies[s.TokenName];
        if (req.Query[s.TokenName].ToString() is { Length: > 0 } q) return q;
        if (req.HasFormContentType)
        {
            var form = await req.ReadFormAsync(ct);
            if (form[s.TokenName].ToString() is { Length: > 0 } f) return f;
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> ParameterNamesAsync(HttpRequest req, CancellationToken ct)
    {
        var names = req.Query.Keys.ToList();
        if (req.HasFormContentType) names.AddRange((await req.ReadFormAsync(ct)).Keys);
        return names.Distinct(StringComparer.Ordinal).Take(50).ToList();
    }

    private static async Task<(AppUser? User, string? Error)> CompanyLoginAsync(CompanySsoSettings s, CompanyIdentity id, UserService users, CancellationToken ct)
    {
        var (user, error) = await users.ExternalLoginAsync(new ExternalIdentity(CompanyProvider, id.UserId, id.UserId, id.Email, id.DisplayName), s.AutoCreateUsers, "", ct);
        return (user, error);
    }

    private static void MapCompanySsoEndpoints(RouteGroupBuilder g)
    {
        // 登入頁按「使用公司帳號登入」→（cookie 模式且已經有 token 就直接驗證）→ 轉到公司登入頁
        g.MapGet("/sso/login", async (string? returnUrl, bool? probe, HttpContext http, ISettingsStore settings, CompanySsoClient client,
            UserService users, IDataProtectionProvider dp, CancellationToken ct) =>
        {
            var req = http.Request;
            var all = await settings.GetAsync(ct);
            var s = all.CompanySso ?? new CompanySsoSettings();
            string? probeAdmin = null;
            if (probe == true)
            {
                // 設定頁的「實際登入測試」：只有管理員能用，結果只回到設定頁，不會用這個身分登入
                if (!http.User.IsInRole(nameof(UserRole.Admin))) return Results.Redirect($"{req.PathBase}/login");
                if (!s.IsConfigured) return Results.Redirect($"{req.PathBase}/settings?tab=sso&ssoProbeError={Uri.EscapeDataString("請先填好並儲存公司內部登入的設定。")}");
                probeAdmin = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            }
            else if (LoginSettings.Effective(all).Method != LoginMethod.CompanySso || !s.IsConfigured)
            {
                return ToLoginWithSsoError(req, "公司內部登入目前沒有啟用。");
            }

            var target = SafeReturnUrl(returnUrl);
            if (probeAdmin is null && s.TokenSource == SsoTokenSource.Cookie && req.Cookies[s.TokenName] is { Length: > 0 } existing)
            {
                // 公司登入中心已經登入（共用網域的 cookie 還在）：不用再跳轉
                var r = await client.ProbeAsync(s, existing, ClientIp(http), ct);
                if (r is { Ok: true, Identity: { } who })
                {
                    var (user, _) = await CompanyLoginAsync(s, who, users, ct);
                    if (user is not null)
                    {
                        await SignInAsync(http, user, sso: true);
                        return Results.Redirect((req.PathBase.Value ?? "") + target);
                    }
                }
            }

            AppendSsoState(http, dp, new SsoState(Random32(), target, probeAdmin, DateTimeOffset.UtcNow.AddMinutes(10)));
            var loginUrl = EnvExpander.Expand(s.LoginUrl) ?? "";
            return Results.Redirect(CompanySsoUrls.WithReturnUrl(loginUrl, s.ReturnUrlParameter, SsoCallbackUrl(req, s)));
        }).AllowAnonymous();

        // 公司登入中心導回這裡（GET，或用表單 POST 回來）
        async Task<IResult> Callback(HttpContext http, ISettingsStore settings, CompanySsoClient client, UserService users,
            IDataProtectionProvider dp, ILoggerFactory logs, CancellationToken ct)
        {
            var req = http.Request;
            http.Response.Headers["Referrer-Policy"] = "no-referrer"; // 網址裡可能有 token，不要外流
            var st = ReadSsoState(http, dp);
            var all = await settings.GetAsync(ct);
            var s = all.CompanySso ?? new CompanySsoSettings();
            var token = await ReadTokenAsync(req, s, ct);
            var log = logs.CreateLogger("FusionBI.CompanySso");

            if (st?.ProbeAdminId is { } adminId)
            {
                var result = token is null
                    ? new CompanySsoProbe(false, "沒有收到 token。", null, null, null, false, null, [], 0)
                    : await client.ProbeAsync(s, token, ClientIp(http), ct);
                var id = Random32();
                Probes[id] = new SsoProbeResult(result, adminId, s.TokenSource.ToString(), s.TokenName, token is not null,
                    req.Cookies.Keys.Where(k => !k.StartsWith(".AspNetCore", StringComparison.Ordinal) && k != SsoCookie).Take(50).ToList(),
                    await ParameterNamesAsync(req, ct), DateTimeOffset.UtcNow.AddMinutes(10));
                return Results.Redirect($"{req.PathBase}/settings?tab=sso&ssoProbe={id}");
            }

            if (LoginSettings.Effective(all).Method != LoginMethod.CompanySso || !s.IsConfigured)
                return ToLoginWithSsoError(req, "公司內部登入目前沒有啟用。");
            if (token is null)
            {
                log.LogWarning("公司內部登入：導回時沒有 token（{Source} {Name}）。收到的 cookie：{Cookies}", s.TokenSource, s.TokenName, string.Join(",", req.Cookies.Keys));
                return ToLoginWithSsoError(req, s.TokenSource == SsoTokenSource.Cookie
                    ? $"登入中心導回來時沒有找到 cookie「{s.TokenName}」。請管理員確認 cookie 名稱，以及登入中心與 FusionBI 在同一個上層網域。"
                    : $"登入中心導回來時沒有帶參數「{s.TokenName}」。請管理員確認參數名稱。");
            }
            // 網址參數的 token 必須是從 FusionBI 登入頁出發的（防止別人用自己的 token 做成連結，讓你登入成他的帳號）
            if (s.TokenSource == SsoTokenSource.Query && st is null)
                return ToLoginWithSsoError(req, "登入逾時或不是從 FusionBI 出發的登入，請重新按一次「" + s.ButtonText + "」。");

            CompanyIdentity who;
            try
            {
                who = await client.ValidateAsync(s, token, ClientIp(http), ct);
            }
            catch (CompanySsoException e)
            {
                return ToLoginWithSsoError(req, e.Message);
            }
            var (user, error) = await CompanyLoginAsync(s, who, users, ct);
            if (user is null) return ToLoginWithSsoError(req, error ?? "登入失敗。");
            await SignInAsync(http, user, sso: true);
            return Results.Redirect((req.PathBase.Value ?? "") + (st?.ReturnUrl ?? "/"));
        }

        g.MapGet("/sso/callback", Callback).AllowAnonymous();
        g.MapPost("/sso/callback", Callback).AllowAnonymous().DisableAntiforgery();
    }

    /// <summary>管理員：使用者管理。</summary>
    public static RouteGroupBuilder MapUserEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/users").WithTags("Users").RequireAuthorization(Policies.Admin);

        g.MapGet("/", (UserService users, CancellationToken ct) => users.ListAsync(ct));

        g.MapPost("/", async (CreateUserRequest body, UserService users, CancellationToken ct) =>
            UserInfo.From(await users.CreateAsync(body, ct)));

        g.MapPut("/{id}", async (string id, UpdateUserRequest body, HttpContext http, UserService users, CancellationToken ct) =>
            UserInfo.From(await users.UpdateAsync(id, body, CurrentUserId(http), ct)));

        g.MapDelete("/{id}", async (string id, HttpContext http, UserService users, CancellationToken ct) =>
        {
            await users.DeleteAsync(id, CurrentUserId(http), ct);
            return Results.NoContent();
        });

        return api;
    }

    /// <summary>Demo 模式不強制修改預設 / 初始密碼；用單一登入進來的也不用改。</summary>
    private static UserInfo Info(AppUser user, bool demoMode, bool sso = false) =>
        UserInfo.From(user) with { MustChangePassword = user.MustChangePassword && !demoMode && !sso };

    public static string CurrentUserId(HttpContext http) =>
        http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new UnauthorizedAccessException();

    /// <summary>這次登入的方式：pwd（帳號密碼）或 sso（Microsoft / 公司帳號）。用單一登入進來的不需要改本機密碼。</summary>
    public const string LoginMethodClaim = "fusionbi:amr";

    /// <summary>這次的登入是不是單一登入（舊的 cookie 沒有這個 claim，當作帳號密碼登入）。</summary>
    public static bool IsSsoSession(ClaimsPrincipal? user) => user?.FindFirstValue(LoginMethodClaim) == "sso";

    private static Task SignInAsync(HttpContext http, AppUser user, bool sso = false, bool audit = true)
    {
        // 事件紀錄：登入（登入前還不知道是誰，中介層記不到，在這裡記）
        if (audit)
        {
            http.RequestServices.GetRequiredService<FusionBI.Application.Audit.IAuditLog>().Record(new(
                DateTimeOffset.UtcNow, "登入", sso ? "單一登入" : "帳號密碼登入", "user", user.Id, user.Id, user.Username));
            if (FusionBI.Application.Audit.AuditScope.Current is { } scope) scope.Handled = true;
        }
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(Policies.StampClaim, user.SecurityStamp),
            new Claim(LoginMethodClaim, sso ? "sso" : "pwd"),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });
    }

    /// <summary>
    /// 每個請求都確認帳號仍存在、未停用、密碼與角色沒有變更；否則讓 cookie 失效。
    /// 停用帳號或調整角色會立即生效。
    /// </summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var stamp = context.Principal?.FindFirstValue(Policies.StampClaim);
        var user = id is null ? null : await users.FindAsync(id, context.HttpContext.RequestAborted);
        if (user is null || user.Disabled || user.SecurityStamp != stamp)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        // 讓後面的服務（例如自訂資料集的擁有者名稱）不必再查一次帳號
        context.HttpContext.Items[CurrentUserKey] = user;
        // 用單一登入進來的不用改本機密碼（只有帳號密碼登入才強制）
        if (user.MustChangePassword && !IsSsoSession(context.Principal))
        {
            // 只有需要改密碼的帳號才讀設定（大部分請求不用多讀檔）
            var settings = context.HttpContext.RequestServices.GetRequiredService<ISettingsStore>();
            if (!(await settings.GetAsync(context.HttpContext.RequestAborted)).General.DemoMode)
                context.HttpContext.Items[MustChangeKey] = true;
        }
    }

    private const string MustChangeKey = "fusionbi:must-change-password";
    public const string CurrentUserKey = "fusionbi:current-user";

    /// <summary>
    /// 預設 / 初始密碼還沒改之前，只允許呼叫登入相關 API（後端強制，不只靠前端彈窗）。
    /// </summary>
    /// <summary>登入前就要知道的品牌資訊（名稱、圖示；上傳的 logo 另外從 /api/auth/logo 取得）。</summary>
    private static object PublicBranding(BrandingSettings? b)
    {
        b ??= new BrandingSettings();
        var custom = b.Icon == BrandingRules.Custom && !string.IsNullOrEmpty(b.CustomLogo);
        return new
        {
            name = BrandingRules.Normalize(b.Name),
            icon = custom ? BrandingRules.Custom : BrandingRules.PresetIcons.Contains(b.Icon) ? b.Icon : "bars",
            logoVersion = custom ? b.LogoVersion : null,
            hasCustomLogo = !string.IsNullOrEmpty(b.CustomLogo),
        };
    }

    public static IApplicationBuilder UseMustChangePassword(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.Items.ContainsKey(MustChangeKey)
            && http.Request.Path.StartsWithSegments("/api")
            && !http.Request.Path.StartsWithSegments("/api/auth")
            && !http.Request.Path.StartsWithSegments("/api/embed"))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await http.Response.WriteAsJsonAsync(new { title = "請先修改密碼", detail = "這是預設或初始密碼，請先修改密碼再繼續使用。", status = 403 });
            return;
        }
        await next();
    });
}
