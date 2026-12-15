using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Connectors;
using FusionBI.Infrastructure.Fusion;
using FusionBI.Infrastructure.Llm;
using FusionBI.Infrastructure.Mcp;
using FusionBI.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFusionInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment env)
    {
        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.Section))
            .PostConfigure(o =>
            {
                o.DataDirectory = Path.GetFullPath(Path.Combine(env.ContentRootPath, o.DataDirectory));
                Directory.CreateDirectory(o.DataDirectory);
            });

        // 機密加密金鑰存在 data/keys（正式環境建議改用 Azure Key Vault / 憑證保護）
        var dataDir = Path.GetFullPath(Path.Combine(env.ContentRootPath,
            configuration.GetSection(StorageOptions.Section)["DataDirectory"] ?? "data"));
        services.AddDataProtection()
            .SetApplicationName("FusionBI")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));

        services.AddHttpClient("mcp");
        services.AddHttpClient("llm", c => c.Timeout = TimeSpan.FromMinutes(5));
        services.AddHttpClient("entra", c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<Auth.EntraIdClient>();

        // 持久化
        services.AddSingleton<ISettingsStore, FileSettingsStore>();
        services.AddSingleton<IModelStore, FileModelStore>();
        services.AddSingleton<ICatalogCacheStore, FileCatalogCacheStore>();
        services.AddSingleton<IReportRepository, FileReportRepository>();
        services.AddSingleton<Application.Reports.ISnapshotStore, FileSnapshotStore>();
        services.AddSingleton<Application.Users.IUserStore, FileUserStore>();

        // MCP 與資料來源 connectors（新增類型：實作 IDataSourceConnector 並在此註冊）
        services.AddSingleton<McpClientPool>();
        services.AddSingleton<IDataSourceConnector, McpToolConnector>();
        services.AddSingleton<IDataSourceConnector, GenericMcpConnector>();
        services.AddSingleton<IDataSourceConnector, TableauConnector>();
        services.AddSingleton<IDataSourceConnector, MockConnector>();
        services.AddSingleton<IConnectorRegistry, ConnectorRegistry>();

        // 融合引擎與 LLM
        services.AddSingleton<IFusionEngine, DuckDbFusionEngine>();
        services.AddSingleton<ILlmClientFactory, LlmClientFactory>();

        return services;
    }
}
