using System.Data.Common;
using System.Text.Json;
using System.Xml.Linq;
using FusionBI.Application.Common;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Persistence;

public enum DatabaseProvider
{
    /// <summary>本機 SQLite 檔案（預設；fusionbi.db，放在資料夾中）。</summary>
    Sqlite,
    /// <summary>遠端 Microsoft SQL Server。</summary>
    SqlServer,
}

/// <param name="Source">設定來自哪裡：environment、file（資料夾的 database.json）、appsettings、default。</param>
public sealed record DatabaseConfig(DatabaseProvider Provider, string ConnectionString, string Source);

public sealed record DatabaseTestResult(bool Ok, string Message);

/// <summary>
/// 資料庫設定不能存在資料庫裡，所以放在資料夾的 database.json（和 VisionGate 相同的做法）。
/// 優先順序：環境變數 FUSIONBI_DB_PROVIDER / FUSIONBI_DB_CONNECTION → database.json → appsettings 的 Database 區段 → 預設（資料夾中的 SQLite fusionbi.db）。
/// </summary>
public static class DatabaseConfigLoader
{
    public const string FileName = "database.json";

    private sealed record FileModel(string? Provider, string? ConnectionString);

    /// <summary>
    /// 解析供應商名稱。舊版的「file」（資料夾 JSON 模式）已移除，一律改用 SQLite（第一次啟動會自動匯入資料夾中的 JSON）。
    /// </summary>
    internal static DatabaseProvider? ParseProvider(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToLowerInvariant();
        if (v is "file" or "folder" or "json") return DatabaseProvider.Sqlite;
        if (v is "mssql" or "sqlserver" or "sql-server") return DatabaseProvider.SqlServer;
        return Enum.TryParse<DatabaseProvider>(value, true, out var p) ? p : null;
    }

    private static readonly JsonSerializerOptions Json = new(FusionJson.Options) { WriteIndented = true };

    public static DatabaseConfig Load(IConfiguration configuration, string dataDirectory)
    {
        if (ParseProvider(Environment.GetEnvironmentVariable("FUSIONBI_DB_PROVIDER")) is { } p)
            return Normalize(new DatabaseConfig(p, Environment.GetEnvironmentVariable("FUSIONBI_DB_CONNECTION") ?? "", "environment"), dataDirectory);

        var file = Path.Combine(dataDirectory, FileName);
        if (File.Exists(file))
        {
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(file), Json);
            if (ParseProvider(model?.Provider) is { } fp)
            {
                // 舊版的資料夾模式設定沒有連線字串可用，改用預設的 SQLite
                var legacy = model!.Provider!.Trim().Equals("file", StringComparison.OrdinalIgnoreCase);
                return Normalize(new DatabaseConfig(fp, legacy ? "" : EnvExpander.Expand(model.ConnectionString) ?? "", "file"), dataDirectory);
            }
        }

        var section = configuration.GetSection("Database");
        if (ParseProvider(section["Provider"]) is { } cp)
            return Normalize(new DatabaseConfig(cp, EnvExpander.Expand(section["ConnectionString"]) ?? "", "appsettings"), dataDirectory);

        return Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "", "default"), dataDirectory);
    }

    public static void Save(string dataDirectory, DatabaseProvider provider, string connectionString)
    {
        Directory.CreateDirectory(dataDirectory);
        var name = provider == DatabaseProvider.SqlServer ? "sqlServer" : "sqlite";
        File.WriteAllText(Path.Combine(dataDirectory, FileName), JsonSerializer.Serialize(new FileModel(name, connectionString), Json));
    }

    /// <summary>SQLite 的相對路徑一律以資料夾為基準，避免 IIS / Windows 服務的工作目錄不同而找不到檔案。</summary>
    public static DatabaseConfig Normalize(DatabaseConfig config, string dataDirectory)
    {
        if (config.Provider != DatabaseProvider.Sqlite) return config;
        var csb = new SqliteConnectionStringBuilder(string.IsNullOrWhiteSpace(config.ConnectionString) ? "" : config.ConnectionString);
        if (string.IsNullOrWhiteSpace(csb.DataSource)) csb.DataSource = "fusionbi.db";
        if (csb.DataSource != ":memory:" && !Path.IsPathRooted(csb.DataSource))
            csb.DataSource = Path.GetFullPath(Path.Combine(dataDirectory, csb.DataSource));
        // 同時有多個請求寫入時，等鎖最多 30 秒，不要直接回「database is locked」
        if (csb.DefaultTimeout < 30) csb.DefaultTimeout = 30;
        return config with { ConnectionString = csb.ToString() };
    }

    /// <summary>遮罩連線字串中的密碼。</summary>
    public static string Mask(DatabaseConfig config)
    {
        if (string.IsNullOrEmpty(config.ConnectionString)) return config.ConnectionString;
        try
        {
            DbConnectionStringBuilder csb = config.Provider == DatabaseProvider.SqlServer
                ? new SqlConnectionStringBuilder(config.ConnectionString)
                : new SqliteConnectionStringBuilder(config.ConnectionString);
            foreach (var key in new[] { "Password", "Pwd" })
                if (csb.ContainsKey(key) && !string.IsNullOrEmpty(csb[key]?.ToString())) csb[key] = "********";
            return csb.ToString();
        }
        catch (ArgumentException)
        {
            return "（連線字串格式錯誤）";
        }
    }

    /// <summary>測試連線：SQLite 只檢查資料夾；SQL Server 實際連線（資料庫不存在時確認能連到伺服器）。</summary>
    public static async Task<DatabaseTestResult> TestAsync(DatabaseProvider provider, string connectionString, string dataDirectory, CancellationToken ct)
    {
        var config = Normalize(new DatabaseConfig(provider, EnvExpander.Expand(connectionString) ?? "", "test"), dataDirectory);
        try
        {
            if (provider == DatabaseProvider.Sqlite)
            {
                var csb = new SqliteConnectionStringBuilder(config.ConnectionString);
                var dir = Path.GetDirectoryName(csb.DataSource);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) return new(false, $"資料夾不存在：{dir}");
                return new(true, File.Exists(csb.DataSource) ? $"找到資料庫檔案：{csb.DataSource}" : $"會建立資料庫檔案：{csb.DataSource}");
            }

            var builder = new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = 10 };
            try
            {
                await using var conn = new SqlConnection(builder.ConnectionString);
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT @@VERSION";
                var version = (await cmd.ExecuteScalarAsync(ct))?.ToString()?.Split('\n').FirstOrDefault()?.Trim();
                return new(true, $"連線成功：{version}");
            }
            catch (SqlException ex) when (ex.Number == 4060 && !string.IsNullOrEmpty(builder.InitialCatalog))
            {
                var master = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
                await using var conn = new SqlConnection(master.ConnectionString);
                await conn.OpenAsync(ct);
                return new(true, $"可以連到伺服器，但資料庫「{builder.InitialCatalog}」不存在；切換時會自動建立（帳號需要有建立資料庫的權限）。");
            }
        }
        catch (Exception ex) when (ex is DbException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return new(false, $"連線失敗：{ex.Message}");
        }
    }
}

/// <summary>
/// Data Protection 金鑰環存在文件儲存中（資料庫模式用）：多台 IIS 共用同一個資料庫時，
/// 加密的金鑰與登入 cookie 也能互通。注意：金鑰本身沒有再加密，請保護好資料庫的存取權限。
/// </summary>
public sealed class DocumentXmlRepository(IDocumentStorage storage) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements() =>
        storage.ListAsync(DocKinds.DataProtectionKey, CancellationToken.None).GetAwaiter().GetResult()
            .Select(d => XElement.Parse(d.Content))
            .ToList();

    public void StoreElement(XElement element, string friendlyName) =>
        storage.PutAsync(DocKinds.DataProtectionKey, string.IsNullOrEmpty(friendlyName) ? Guid.NewGuid().ToString("N") : friendlyName,
            element.ToString(SaveOptions.DisableFormatting), CancellationToken.None).GetAwaiter().GetResult();
}

/// <summary>
/// 啟動時：建立資料表；資料庫還是空的時，把資料夾裡的 JSON 檔（範例資料，以及舊版用資料夾模式存的設定、帳號、報表、加密金鑰）匯入。
/// 匯入只做一次，之後資料夾裡的 JSON 檔只是備份，修改它們不會再影響系統。
/// </summary>
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IDocumentStorage storage, string dataDirectory, ILogger logger, CancellationToken ct = default)
    {
        if (storage is not SqlDocumentStorage sql) return;
        await sql.EnsureSchemaAsync(ct);
        if (await sql.CountAsync(ct) == 0)
        {
            var count = await DocumentCopier.CopyAllAsync(new FileDocumentStorage(dataDirectory), sql, ct);
            if (count > 0)
                logger.LogWarning("資料庫是空的，已從資料夾 {Dir} 匯入 {Count} 份資料（原本的 JSON 檔保留當備份）。", dataDirectory, count);
        }
        await SeedSampleReportsAsync(sql, dataDirectory, logger, ct);
    }

    private const string SeededId = "sample-reports";

    /// <summary>
    /// 新版本附帶的範例報表（samples/reports/*.json）：每份只放進資料庫一次。
    /// 已經有同 id 的報表不覆蓋；使用者刪掉範例後也不會再出現。
    /// </summary>
    internal static async Task SeedSampleReportsAsync(IDocumentStorage storage, string dataDirectory, ILogger logger, CancellationToken ct)
    {
        var dir = Path.Combine(dataDirectory, "samples", "reports");
        if (!Directory.Exists(dir)) return;
        var seededDoc = await storage.GetAsync(DocKinds.Meta, SeededId, ct);
        var seeded = seededDoc is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<string>>(seededDoc.Content) ?? [];
        var changed = false;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (seeded.Contains(id)) continue;
            seeded.Add(id);
            changed = true;
            if (await storage.GetAsync(DocKinds.Report, id, ct) is not null) continue;
            await storage.PutAsync(DocKinds.Report, id, await File.ReadAllTextAsync(file, ct), ct);
            logger.LogInformation("已加入範例報表 {Id}", id);
        }
        if (changed) await storage.PutAsync(DocKinds.Meta, SeededId, System.Text.Json.JsonSerializer.Serialize(seeded), ct);
    }
}
