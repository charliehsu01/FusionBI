using System.Security.Claims;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Users;
using FusionBI.Domain.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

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
            var general = (await settings.GetAsync(ct)).General;
            // Demo 模式：登入頁顯示預設管理員帳號（只在預設密碼仍有效時）
            var demo = general.DemoMode ? await users.DemoAccountAsync(admin, ct) : null;
            return Results.Ok(new
            {
                needsSetup,
                openLogin = general.OpenLogin,
                demoMode = general.DemoMode,
                demoAccount = demo is null ? null : new { username = demo.Username, password = demo.Password },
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

        g.MapPost("/password", async (ChangePasswordRequest body, HttpContext http, UserService users, CancellationToken ct) =>
        {
            var user = await users.ChangePasswordAsync(CurrentUserId(http), body, ct);
            await SignInAsync(http, user); // 密碼變更後更新 cookie（舊裝置上的登入會失效）
            return Results.NoContent();
        });

        return api;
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
        if (user.MustChangePassword)
        {
            // 只有需要改密碼的帳號才讀設定（大部分請求不用多讀檔）
            var settings = context.HttpContext.RequestServices.GetRequiredService<ISettingsStore>();
            if (!(await settings.GetAsync(context.HttpContext.RequestAborted)).General.DemoMode)
                context.HttpContext.Items[MustChangeKey] = true;
        }
    }

    private const string MustChangeKey = "fusionbi:must-change-password";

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
