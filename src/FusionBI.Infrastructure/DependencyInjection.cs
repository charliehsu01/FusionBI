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

        var dataDir = Path.GetFullPath(Path.Combine(env.ContentRootPath,
            configuration.GetSection(StorageOptions.Section)["DataDirectory"] ?? "data"));

        // 後台資料存在哪裡：本機 SQLite（預設，資料夾中的 fusionbi.db）或 SQL Server（設定見 database.json / 環境變數）
        var db = DatabaseConfigLoader.Load(configuration, dataDir);
        IDocumentStorage storage = new SqlDocumentStorage(db);
        services.AddSingleton(db);
        services.AddSingleton(storage);

        // 機密加密金鑰存在資料庫（多台伺服器共用同一個 SQL Server 時，加密的金鑰與登入 cookie 都能互通）
        services.AddDataProtection().SetApplicationName("FusionBI");
        services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(o => o.XmlRepository = new DocumentXmlRepository(storage));

        services.AddHttpClient("mcp");
        // MCP tool 回傳下載連結（例如 Tableau MCP 的 S3 預先簽署網址）時用來下載資料檔：不帶 cookie（.NET 不會從 https 轉址到 http）
        services.AddHttpClient(McpResultReader.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(3))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 3 });
        services.AddSingleton<McpResultReader>();
        services.AddHttpClient("llm", c => c.Timeout = TimeSpan.FromMinutes(5));
        // 公開資料下載：有些網站（IMF、勞動部）的防火牆會擋不像瀏覽器的請求，所以送一般瀏覽器的識別（仍標明 FusionBI）；
        // 支援 gzip / br 壓縮，不帶 cookie
        services.AddHttpClient(Connectors.OpenDataFetcher.HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromMinutes(3);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Connectors.OpenDataFetcher.UserAgent);
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/csv, application/zip, text/plain, */*;q=0.8");
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-TW,zh;q=0.9,en-US;q=0.8,en;q=0.7");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 5,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });
        services.AddSingleton<Application.Uploads.IOpenDataFetcher, Connectors.OpenDataFetcher>();
        // REST API（OpenAPI）：逾時由每個連線自己控制；不跟著轉址（避免被導到別的主機）
        services.AddHttpClient(Connectors.OpenApiConnector.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddHttpClient("entra", c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<Auth.EntraIdClient>();
        services.AddHttpClient(Auth.CompanySsoClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(130));
        services.AddSingleton<Auth.CompanySsoClient>();

        // 持久化
        services.AddSingleton<ISettingsStore, SettingsStore>();
        services.AddSingleton<IModelStore, ModelStore>();
        services.AddSingleton<ICatalogCacheStore, FileCatalogCacheStore>();
        services.AddSingleton<IReportRepository, ReportRepository>();
        services.AddSingleton<SampleReports>();
        services.AddSingleton<Application.Reports.ISnapshotStore, SnapshotStore>();
        services.AddSingleton<Application.Migrations.IMigrationStore, MigrationStore>();
        // 事件紀錄：背景批次寫入
        services.AddSingleton<Audit.DocumentAuditLog>();
        services.AddSingleton<Application.Audit.IAuditLog>(sp => sp.GetRequiredService<Audit.DocumentAuditLog>());
        services.AddHostedService<Audit.AuditFlushService>();
        services.AddSingleton<Application.Users.IUserStore, UserStore>();
        services.AddSingleton<Application.Uploads.IUploadStore, UploadStore>();
        services.AddSingleton<Application.Uploads.IUploadSecretStore, UploadSecretStore>();
        services.AddSingleton<Application.Uploads.IPersonalDatabaseClient, Connectors.PersonalDatabaseClient>();

        // MCP 與資料來源 connectors（新增類型：實作 IDataSourceConnector 並在此註冊）
        services.AddSingleton<McpClientPool>();
        services.AddSingleton<IDataSourceConnector, McpToolConnector>();
        services.AddSingleton<IDataSourceConnector, GenericMcpConnector>();
        services.AddSingleton<IDataSourceConnector, TableauConnector>();
        services.AddSingleton<IDataSourceConnector, MockConnector>();
        // 資料庫直接連線（SQL Server / Oracle）：同一個實例也提供管理員的資料表清單與查詢預覽
        services.AddSingleton<IDatabaseConnectionFactory, DatabaseConnectionFactory>();
        services.AddSingleton<DatabaseConnector>();
        services.AddSingleton<IDataSourceConnector>(sp => sp.GetRequiredService<DatabaseConnector>());
        services.AddSingleton<IDatabaseBrowser>(sp => sp.GetRequiredService<DatabaseConnector>());
        services.AddSingleton<OpenApiConnector>();
        services.AddSingleton<IDataSourceConnector>(sp => sp.GetRequiredService<OpenApiConnector>());
        services.AddSingleton<IOpenApiBrowser>(sp => sp.GetRequiredService<OpenApiConnector>());
        services.AddSingleton<IConnectorRegistry, ConnectorRegistry>();

        // 融合引擎與 LLM
        services.AddSingleton<IFusionEngine, DuckDbFusionEngine>();
        services.AddSingleton<ILlmClientFactory, LlmClientFactory>();
        services.AddSingleton<AzureTokenProvider>();

        return services;
    }
}
