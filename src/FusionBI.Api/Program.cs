using FusionBI.Api.Endpoints;
using FusionBI.Api.Infrastructure;
using FusionBI.Application;
using FusionBI.Application.Common;
using FusionBI.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;

// 敏感設定可放在 .env（不會進版控）。依序找：FUSIONBI_ENV_FILE 指定的檔案、程式所在資料夾（IIS 站台資料夾）、
// 目前資料夾、專案根目錄。已存在的環境變數優先。
DotEnv.Load(
    Environment.GetEnvironmentVariable("FUSIONBI_ENV_FILE") ?? "",
    Path.Combine(AppContext.BaseDirectory, ".env"),
    ".env",
    "../../.env");

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddFusionApplication()
    .AddFusionInfrastructure(builder.Configuration, builder.Environment);

builder.Services.ConfigureHttpJsonOptions(o => FusionJson.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<FusionBI.Application.Uploads.IUserContext, FusionBI.Api.Infrastructure.HttpUserContext>();
builder.Services.AddSingleton<FusionBI.Api.Endpoints.ReportGuard>();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<StorageHealthCheck>("storage");

builder.Services.AddSingleton(new FusionBI.Application.Users.DefaultAdmin(
    Environment.GetEnvironmentVariable("FUSIONBI_ADMIN_USERNAME") is { Length: > 0 } envUser ? envUser : "admin",
    Environment.GetEnvironmentVariable("FUSIONBI_ADMIN_PASSWORD") is { Length: > 0 } envPass ? envPass : "FusionBI@admin"));

// 登入：系統內建帳號 + Cookie。API 未登入回 401、權限不足回 403（不轉址）。
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "fusionbi.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        o.Events.OnValidatePrincipal = AuthEndpoints.ValidatePrincipalAsync;
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Admin, p => p.RequireRole(nameof(FusionBI.Domain.Users.UserRole.Admin)))
    .AddPolicy(Policies.AccessAdmin, p => p.RequireRole(nameof(FusionBI.Domain.Users.UserRole.Admin), nameof(FusionBI.Domain.Users.UserRole.ToolAdmin)));

builder.Services.AddCors(o => o.AddPolicy("dev", p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

// 第一次部署時把範例資料放進資料資料夾（已有資料則略過）
SpaHost.SeedDataDirectory(app.Environment.ContentRootPath,
    app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FusionBI.Infrastructure.Persistence.StorageOptions>>().Value.DataDirectory,
    app.Logger);

// 後台資料庫（SQLite / SQL Server）：建立資料表；資料庫還是空的就把資料夾裡的資料（範例、舊版的 JSON）匯入
{
    var storage = app.Services.GetRequiredService<FusionBI.Infrastructure.Persistence.IDocumentStorage>();
    var db = app.Services.GetRequiredService<FusionBI.Infrastructure.Persistence.DatabaseConfig>();
    try
    {
        await FusionBI.Infrastructure.Persistence.DatabaseInitializer.InitializeAsync(storage,
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<FusionBI.Infrastructure.Persistence.StorageOptions>>().Value.DataDirectory,
            app.Logger);
        if (db.Provider == FusionBI.Infrastructure.Persistence.DatabaseProvider.SqlServer)
            app.Logger.LogInformation("後台資料：{Provider}，schema {Schema}（設定來源：{Source}）", db.Provider, db.Schema, db.Source);
        else
            app.Logger.LogInformation("後台資料：{Provider}（設定來源：{Source}）", db.Provider, db.Source);
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "無法使用後台資料庫 {Provider}（{Connection}）。請檢查連線，或刪除資料夾中的 database.json 改回預設的本機 SQLite。",
            db.Provider, FusionBI.Infrastructure.Persistence.DatabaseConfigLoader.Mask(db));
        throw;
    }
}

// 內建的「平台總覽」報表（只有系統管理員看得到）：第一次啟動時建立；刪掉之後不再自動建立
{
    var storage = app.Services.GetRequiredService<FusionBI.Infrastructure.Persistence.IDocumentStorage>();
    const string seededId = "platform-overview-seeded";
    if (await storage.GetAsync(FusionBI.Infrastructure.Persistence.DocKinds.Meta, seededId, CancellationToken.None) is null)
    {
        var reports = app.Services.GetRequiredService<FusionBI.Application.Abstractions.IReportRepository>();
        if (await reports.GetAsync(FusionBI.Application.Platform.PlatformOverviewReport.Id, CancellationToken.None) is null)
            await reports.SaveAsync(FusionBI.Application.Platform.PlatformOverviewReport.Build(), CancellationToken.None);
        await storage.PutAsync(FusionBI.Infrastructure.Persistence.DocKinds.Meta, seededId, "{}", CancellationToken.None);
        app.Logger.LogInformation("已建立內建報表「平台總覽」");
    }
}

// 第一次啟動：建立預設管理員（帳密可在 .env 用 FUSIONBI_ADMIN_USERNAME / FUSIONBI_ADMIN_PASSWORD 覆寫）。
// Demo 模式關閉時，第一次登入會強制修改密碼。
{
    var admin = app.Services.GetRequiredService<FusionBI.Application.Users.DefaultAdmin>();
    if (await app.Services.GetRequiredService<FusionBI.Application.Users.UserService>().EnsureDefaultAdminAsync(admin.Username, admin.Password, CancellationToken.None))
        app.Logger.LogWarning("已建立預設管理員帳號「{User}」。", admin.Username);
}

// 反向代理（非 IIS）掛在子路徑時可設定 PathBase，例如 "/FusionBI"；IIS 虛擬目錄會自動帶入，不需要設定
if (builder.Configuration["PathBase"] is { Length: > 0 } pathBase) app.UsePathBase(pathBase);
app.UseRouting(); // 必須在 UsePathBase 之後，路由才會用去掉子路徑後的網址比對

app.UseUiLanguage(); // 介面語言：X-FusionBI-Lang；非繁中時翻譯 API 回傳的訊息
app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment()) app.UseCors("dev");

app.UseEmbedFrameGuard(); // /embed/{報表}：只允許設定的網站用 iframe 嵌入
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseMustChangePassword();
app.UseAuditLog(); // 事件紀錄：登入、開啟報表、分享、發佈、上傳、AI…（系統管理員在「平台資料」看）

app.MapHealthChecks("/healthz");

// 所有 /api 都需要登入；登入相關端點個別開放匿名
var api = app.MapGroup("/api").RequireAuthorization();
api.MapAuthEndpoints();
api.MapUserEndpoints();
api.MapSystemEndpoints();
api.MapSettingsEndpoints();
api.MapSourceEndpoints();
api.MapAccessEndpoints();
api.MapCatalogEndpoints();
api.MapUploadEndpoints();
api.MapReportEndpoints();
api.MapAiEndpoints();
api.MapMigrationEndpoints();
// 其他系統嵌入報表：不需要登入，改用 API 金鑰 → 短效 token → 只能看一份報表的嵌入連線
app.MapEmbedEndpoints();

// SPA：其餘路徑交給前端路由（index.html 的 <base href> 會換成實際站台路徑）
app.MapSpaFallback();

await app.RunAsync();

/// <summary>供整合測試（WebApplicationFactory）使用。</summary>
public partial class Program;
