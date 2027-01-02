using FusionBI.Application.Ai;
using FusionBI.Application.Catalog;
using FusionBI.Application.Reports;
using FusionBI.Application.Settings;
using FusionBI.Application.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace FusionBI.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddFusionApplication(this IServiceCollection services)
    {
        services.AddMemoryCache(o => o.SizeLimit = 20_000_000); // 以「列數」計算的快取上限
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<Uploads.UploadService>();
        services.AddSingleton<DatasetLoader>();
        services.AddSingleton<Access.ToolAccessService>();
        services.AddSingleton<DataSourceService>();
        services.AddSingleton<CatalogService>();
        services.AddSingleton<ReportExecutionService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<PublishService>();
        services.AddSingleton<Users.UserService>();
        services.AddScoped<ReportAuthoringService>();
        services.AddScoped<AskService>();
        services.AddScoped<HtmlAssistService>();
        services.AddScoped<BriefService>();
        services.AddScoped<Migrations.MigrationService>();
        services.AddSingleton<Platform.PlatformDataService>();
        return services;
    }
}
