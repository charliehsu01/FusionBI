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

namespace FusionBI.Api.Endpoints;

/// <summary>授權政策名稱。</summary>
public static class Policies
{
    public const string Admin = "Admin";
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
            return Results.Ok(new
            {
                needsSetup,
                openLogin = general.OpenLogin,
                demoMode = general.DemoMode,
                demoAccount = demo is null ? null : new { username = demo.Username, password = demo.Password },
                entra = new { enabled = entra.Enabled && entra.IsConfigured, buttonText = entra.ButtonText, mode = entra.Mode },
                user = user is null || user.Disabled ? null : Info(user, general.DemoMode),
            });
        }).AllowAnonymous();

        g.MapPost("/login", async (LoginRequest body, HttpContext http, UserService users, ISettingsStore settings, CancellationToken ct) =>
        {
            var general = (await settings.GetAsync(ct)).General;
            var (user, error) = await users.LoginAsync(body, ct, general.OpenLogin);
            if (user is null) return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "登入失敗", detail: error);
            await SignInAsync(http, user);
            return Results.Ok(Info(user, general.DemoMode));
        }).AllowAnonymous();

        g.MapPost("/setup", async (SetupRequest body, HttpContext http, UserService users, CancellationToken ct) =>
        {
            var user = await users.SetupAsync(body, ct);
            await SignInAsync(http, user);
            return Results.Ok(UserInfo.From(user));
        }).AllowAnonymous();

        g.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();

        MapEntraEndpoints(g);

        g.MapPost("/password", async (ChangePasswordRequest body, HttpContext http, UserService users, CancellationToken ct) =>
        {
            var user = await users.ChangePasswordAsync(CurrentUserId(http), body, ct);
            await SignInAsync(http, user); // 密碼變更後更新 cookie（舊裝置上的登入會失效）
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

            await SignInAsync(http, user);
            var general = (await settings.GetAsync(ct)).General;
            return Results.Ok(Info(user, general.DemoMode));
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

            await SignInAsync(http, user);
            return Results.Redirect((req.PathBase.Value ?? "") + st.ReturnUrl);
        }).AllowAnonymous();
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

    /// <summary>Demo 模式不強制修改預設 / 初始密碼。</summary>
    private static UserInfo Info(AppUser user, bool demoMode) =>
        UserInfo.From(user) with { MustChangePassword = user.MustChangePassword && !demoMode };

    public static string CurrentUserId(HttpContext http) =>
        http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new UnauthorizedAccessException();

    private static Task SignInAsync(HttpContext http, AppUser user)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(Policies.StampClaim, user.SecurityStamp),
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
        if (user.MustChangePassword)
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
    public static IApplicationBuilder UseMustChangePassword(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.Items.ContainsKey(MustChangeKey)
            && http.Request.Path.StartsWithSegments("/api")
            && !http.Request.Path.StartsWithSegments("/api/auth"))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await http.Response.WriteAsJsonAsync(new { title = "請先修改密碼", detail = "這是預設或初始密碼，請先修改密碼再繼續使用。", status = 403 });
            return;
        }
        await next();
    });
}
