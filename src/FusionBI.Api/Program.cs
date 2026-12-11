using FusionBI.Api.Endpoints;
using FusionBI.Api.Infrastructure;
using FusionBI.Application;
using FusionBI.Application.Common;
using FusionBI.Infrastructure;

// 敏感設定可放在 .env（專案根目錄或 API 目錄），不會進版控
DotEnv.Load(".env", "../../.env");

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddFusionApplication()
    .AddFusionInfrastructure(builder.Configuration, builder.Environment);

builder.Services.ConfigureHttpJsonOptions(o => FusionJson.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<StorageHealthCheck>("storage");

builder.Services.AddCors(o => o.AddPolicy("dev", p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment()) app.UseCors("dev");

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHealthChecks("/healthz");

var api = app.MapGroup("/api");
api.MapSystemEndpoints();
api.MapSettingsEndpoints();
api.MapSourceEndpoints();
api.MapCatalogEndpoints();
api.MapReportEndpoints();
api.MapAiEndpoints();

// SPA：其餘路徑交給前端路由
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>供整合測試（WebApplicationFactory）使用。</summary>
public partial class Program;
