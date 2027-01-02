using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Sources;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// 個人資料庫連線：借用公司資料庫連線的驅動與唯讀檢查，只是連線設定來自使用者自己的資料集。
/// 逾時固定 60 秒（個人連線不讓使用者調整）。
/// </summary>
public sealed class PersonalDatabaseClient(DatabaseConnector connector) : IPersonalDatabaseClient
{
    private const int TimeoutSeconds = 60;

    public Task<IReadOnlyList<DatabaseObject>> ListObjectsAsync(DatabaseSourceSettings settings, CancellationToken ct) =>
        connector.ListObjectsAsync(Connection(settings), ct);

    public Task<DatabasePreview> PreviewAsync(DatabaseSourceSettings settings, int maxRows, CancellationToken ct) =>
        connector.PreviewAsync(Connection(settings), settings.Tables.FirstOrDefault()?.Name, settings.Queries.FirstOrDefault(), new JsonObject(), maxRows, ct);

    public Task<IReadOnlyList<JsonObject>> FetchAsync(DatabaseSourceSettings settings, CancellationToken ct) =>
        connector.FetchAsync(Connection(settings), settings.Tables.FirstOrDefault()?.Name ?? settings.Queries.First().Name, new JsonObject(), ct);

    private static DataSourceConnection Connection(DatabaseSourceSettings settings)
    {
        // 個人連線不展開 ${環境變數}（驗證時已經擋掉，這裡再保險一次）
        if (settings.Password?.Contains("${", StringComparison.Ordinal) == true) throw new ArgumentException("密碼不能使用 ${…} 環境變數寫法。");
        if (string.IsNullOrWhiteSpace(settings.User)) throw new ArgumentException("個人資料庫連線要填寫帳號（不能用 Windows 驗證）。");
        return new DataSourceConnection
        {
            Id = "uploads", Name = "個人資料庫連線", Kind = DataSourceKind.Database, Database = settings, TimeoutSeconds = TimeoutSeconds,
        };
    }
}
