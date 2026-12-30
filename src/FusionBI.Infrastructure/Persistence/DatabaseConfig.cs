using System.Data.Common;
using System.Text.Json;
using System.Xml.Linq;
using FusionBI.Application.Common;
using FusionBI.Domain.Sources;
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
/// <param name="Schema">SQL Server 的 schema：預設用專案名稱 fusionbi，和同一個資料庫裡其他系統的資料表分開（SQLite 不使用）。</param>
public sealed record DatabaseConfig(DatabaseProvider Provider, string ConnectionString, string Source, string Schema = DatabaseConfig.DefaultSchema)
{
    public const string DefaultSchema = "fusionbi";
}

public sealed record DatabaseTestResult(bool Ok, string Message);

/// <summary>
/// 資料庫設定不能存在資料庫裡，所以放在資料夾的 database.json（和 VisionGate 相同的做法）。
/// 優先順序：環境變數 FUSIONBI_DB_PROVIDER / FUSIONBI_DB_CONNECTION → database.json → appsettings 的 Database 區段 → 預設（資料夾中的 SQLite fusionbi.db）。
/// </summary>
public static class DatabaseConfigLoader
{
    public const string FileName = "database.json";

    private sealed record FileModel(string? Provider, string? ConnectionString, string? Schema = null);

    /// <summary>schema 名稱只允許英數與底線（開頭不能是數字），避免組 SQL 時被注入。</summary>
    private static readonly System.Text.RegularExpressions.Regex SchemaPattern = new("^[A-Za-z_][A-Za-z0-9_]{0,127}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>整理 schema 名稱：留空用預設 fusionbi；格式不對時丟出看得懂的錯誤。</summary>
    public static string NormalizeSchema(string? schema)
    {
        var s = schema?.Trim();
        if (string.IsNullOrEmpty(s)) return DatabaseConfig.DefaultSchema;
        if (!SchemaPattern.IsMatch(s)) throw new ArgumentException($"Schema「{s}」格式不正確：只能用英文字母、數字與底線，且不能以數字開頭。");
        return s;
    }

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
            return Normalize(new DatabaseConfig(p, Environment.GetEnvironmentVariable("FUSIONBI_DB_CONNECTION") ?? "", "environment",
                NormalizeSchema(Environment.GetEnvironmentVariable("FUSIONBI_DB_SCHEMA"))), dataDirectory);

        var file = Path.Combine(dataDirectory, FileName);
        if (File.Exists(file))
        {
            var model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(file), Json);
            if (ParseProvider(model?.Provider) is { } fp)
            {
                // 舊版的資料夾模式設定沒有連線字串可用，改用預設的 SQLite
                var legacy = model!.Provider!.Trim().Equals("file", StringComparison.OrdinalIgnoreCase);
                return Normalize(new DatabaseConfig(fp, legacy ? "" : EnvExpander.Expand(model.ConnectionString) ?? "", "file", NormalizeSchema(model.Schema)), dataDirectory);
            }
        }

        var section = configuration.GetSection("Database");
        if (ParseProvider(section["Provider"]) is { } cp)
            return Normalize(new DatabaseConfig(cp, EnvExpander.Expand(section["ConnectionString"]) ?? "", "appsettings", NormalizeSchema(section["Schema"])), dataDirectory);

        return Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "", "default"), dataDirectory);
    }

    public static void Save(string dataDirectory, DatabaseProvider provider, string connectionString, string? schema = null)
    {
        Directory.CreateDirectory(dataDirectory);
        var sqlServer = provider == DatabaseProvider.SqlServer;
        var model = new FileModel(sqlServer ? "sqlServer" : "sqlite", connectionString, sqlServer ? NormalizeSchema(schema) : null);
        File.WriteAllText(Path.Combine(dataDirectory, FileName), JsonSerializer.Serialize(model, Json));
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

    /// <summary>
    /// 目標裡原本已經有幾份資料（不建立任何東西；資料表還不存在或連不上時回傳 null）。
    /// 用來在切換前提醒：同 id 的會被覆蓋，目標裡其他的資料會留著。
    /// </summary>
    public static async Task<long?> ExistingDocumentsAsync(DatabaseProvider provider, string connectionString, string dataDirectory, CancellationToken ct, string? schema = null)
    {
        try
        {
            var config = Normalize(new DatabaseConfig(provider, EnvExpander.Expand(connectionString) ?? "", "test", NormalizeSchema(schema)), dataDirectory);
            var kinds = string.Join(", ", DocKinds.Persistent.Select(k => $"'{k}'"));
            if (provider == DatabaseProvider.Sqlite)
            {
                var csb = new SqliteConnectionStringBuilder(config.ConnectionString);
                if (!File.Exists(csb.DataSource)) return null; // 檔案已存在才打開，不會建立新檔
                await using var conn = new SqliteConnection(csb.ToString());
                await conn.OpenAsync(ct);
                await using var check = conn.CreateCommand();
                check.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{SqlDocumentStorage.Table}'";
                if (Convert.ToInt64(await check.ExecuteScalarAsync(ct)) == 0) return null;
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM {SqlDocumentStorage.Table} WHERE kind IN ({kinds})";
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            }
            var builder = new SqlConnectionStringBuilder(config.ConnectionString) { ConnectTimeout = 10 };
            await using (var conn = new SqlConnection(builder.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                // schema 名稱已經過 NormalizeSchema 檢查（只有英數與底線）
                cmd.CommandText = $"IF OBJECT_ID(N'[{config.Schema}].[{SqlDocumentStorage.Table}]', N'U') IS NULL SELECT CAST(-1 AS bigint) " +
                                  $"ELSE SELECT CAST(COUNT(*) AS bigint) FROM [{config.Schema}].[{SqlDocumentStorage.Table}] WHERE kind IN ({kinds})";
                var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                return n < 0 ? null : n;
            }
        }
        catch (Exception ex) when (ex is DbException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            return null;
        }
    }

    /// <summary>測試連線：SQLite 只檢查資料夾；SQL Server 實際連線（資料庫不存在時確認能連到伺服器）。</summary>
    public static async Task<DatabaseTestResult> TestAsync(DatabaseProvider provider, string connectionString, string dataDirectory, CancellationToken ct, string? schema = null)
    {
        try
        {
            var config = Normalize(new DatabaseConfig(provider, EnvExpander.Expand(connectionString) ?? "", "test", NormalizeSchema(schema)), dataDirectory);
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
                cmd.CommandText = "SELECT @@VERSION, SCHEMA_ID(@s), OBJECT_ID(QUOTENAME(@s) + N'.' + QUOTENAME(@t), N'U'), OBJECT_ID(N'[dbo].' + QUOTENAME(@t), N'U')";
                foreach (var (name, value) in new[] { ("@s", config.Schema), ("@t", SqlDocumentStorage.Table) })
                {
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value;
                    cmd.Parameters.Add(p);
                }
                await using var r = await cmd.ExecuteReaderAsync(ct);
                await r.ReadAsync(ct);
                var version = r.GetString(0).Split('\n').FirstOrDefault()?.Trim();
                var where = r.IsDBNull(1) ? $"schema「{config.Schema}」不存在，切換時會自動建立（帳號需要 CREATE SCHEMA 權限）" +
                                            (r.IsDBNull(3) ? "。" : $"；舊版的 dbo.{SqlDocumentStorage.Table} 會整張搬過去（資料不變）。")
                    : r.IsDBNull(2) && !r.IsDBNull(3) && !config.Schema.Equals("dbo", StringComparison.OrdinalIgnoreCase)
                        ? $"找到舊版的 dbo.{SqlDocumentStorage.Table}：切換時會整張搬到 schema「{config.Schema}」（資料不變）。"
                    : r.IsDBNull(2) ? $"會在 schema「{config.Schema}」建立資料表 {SqlDocumentStorage.Table}。"
                    : $"schema「{config.Schema}」已有資料表 {SqlDocumentStorage.Table}。";
                return new(true, $"連線成功：{version}\n{where}");
            }
            catch (SqlException ex) when (ex.Number == 4060 && !string.IsNullOrEmpty(builder.InitialCatalog))
            {
                var master = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = "master" };
                await using var conn = new SqlConnection(master.ConnectionString);
                await conn.OpenAsync(ct);
                return new(true, $"可以連到伺服器，但資料庫「{builder.InitialCatalog}」不存在；切換時會自動建立（帳號需要有建立資料庫的權限）。");
            }
        }
        catch (ArgumentException ex) when (ex.Message.StartsWith("Schema", StringComparison.Ordinal))
        {
            return new(false, ex.Message);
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
        await RemoveRetiredToolboxFromModelAsync(sql, logger, ct);
    }

    /// <summary>
    /// 已移除的「Google Toolbox 範例」（demo-toolbox）：資料模型裡指向它的說明與關聯，改成指向內容相同的「範例：銷售資料」；
    /// 沒有對應的（sales_by_month）直接移除。避免模型裡留著不存在的來源。
    /// </summary>
    internal static async Task RemoveRetiredToolboxFromModelAsync(IDocumentStorage storage, ILogger logger, CancellationToken ct)
    {
        var doc = await storage.GetAsync(DocKinds.Model, DocKinds.Main, ct);
        if (doc is null || !doc.Content.Contains("\"demo-toolbox\"", StringComparison.Ordinal)) return;
        System.Text.Json.Nodes.JsonNode? root;
        try { root = System.Text.Json.Nodes.JsonNode.Parse(doc.Content); }
        catch (System.Text.Json.JsonException) { return; }
        if (root is not System.Text.Json.Nodes.JsonObject model) return;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["get_orders"] = "orders", ["list_products"] = "products" };
        // 把一個 {source, dataset} 指到範例：銷售資料；回傳 false = 沒有對應，要移除
        bool Remap(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is not System.Text.Json.Nodes.JsonObject o || (string?)o["source"] != "demo-toolbox") return true;
            if ((string?)o["dataset"] is not { } ds || !map.TryGetValue(ds, out var to)) return false;
            o["source"] = BuiltInSources.Sales;
            o["dataset"] = to;
            return true;
        }
        static string Key(System.Text.Json.Nodes.JsonNode? n) => n is null ? "" : $"{(string?)n["source"]}/{(string?)n["dataset"]}";

        if (model["datasets"] is System.Text.Json.Nodes.JsonArray datasets)
        {
            var existing = datasets.Where(d => (string?)d?["source"] != "demo-toolbox").Select(Key).ToHashSet(StringComparer.Ordinal);
            foreach (var d in datasets.ToList())
            {
                if ((string?)d?["source"] != "demo-toolbox") continue;
                // 已經有「範例：銷售資料」的同一個資料集說明：保留那一份，移除 Toolbox 的
                if (!Remap(d) || !existing.Add(Key(d))) datasets.Remove(d);
                else if (d is System.Text.Json.Nodes.JsonObject o) o.Remove("sampleArgs"); // Toolbox 的必填參數，本機檔案用不到
            }
        }
        if (model["relationships"] is System.Text.Json.Nodes.JsonArray relationships)
            foreach (var r in relationships.ToList())
                if (!Remap(r?["from"]) || !Remap(r?["to"])) relationships.Remove(r);

        await storage.PutAsync(DocKinds.Model, DocKinds.Main, model.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), ct);
        logger.LogInformation("資料模型：已把已移除的 Google Toolbox 範例改成「範例：銷售資料」");
    }

    internal const string SeededId = "sample-reports";

    /// <summary>範例紀錄裡的特殊值：使用者改過（不是任何一版發出去的內容），新版範例永遠不覆蓋。</summary>
    internal const string UserEdited = "edited";

    /// <summary>
    /// 新版本附帶的範例報表（samples/reports/*.json）：
    /// - 第一次看到就放進資料庫，並記下放進去的內容指紋（SHA-256）。
    /// - 之後新版本改了範例檔：資料庫裡那份如果還是當初放進去的內容（使用者沒改過），就換成新版；改過的保留。
    /// - 使用者刪掉的範例不會再出現；已經有同 id 的報表不覆蓋。
    /// 舊版只記 id（沒有指紋）：內容和以前發出去的某一版一模一樣才更新；否則當成使用者改過，永遠不覆蓋。
    /// </summary>
    internal static async Task SeedSampleReportsAsync(IDocumentStorage storage, string dataDirectory, ILogger logger, CancellationToken ct)
    {
        var dir = Path.Combine(dataDirectory, "samples", "reports");
        if (!Directory.Exists(dir)) return;
        var seededDoc = await storage.GetAsync(DocKinds.Meta, SeededId, ct);
        var (seeded, currentFormat) = ReadSeeded(seededDoc?.Content);
        var changed = seededDoc is not null && !currentFormat; // 舊格式：改存成目前的格式
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var content = await File.ReadAllTextAsync(file, ct);
            var fileHash = Hash(content);
            var existing = await storage.GetAsync(DocKinds.Report, id, ct);
            // 舊版的範例還在用已移除的 Google Toolbox 範例（demo-toolbox）：打開只會出錯，換成目前的版本（示範報表本來就不能修改）
            if (existing is not null && UsesRemovedSource(existing.Content) && !UsesRemovedSource(content))
            {
                await storage.PutAsync(DocKinds.Report, id, content, ct);
                seeded[id] = fileHash;
                changed = true;
                logger.LogInformation("已更新範例報表 {Id}（舊版使用已移除的 Google Toolbox 範例資料來源）", id);
                continue;
            }
            if (!seeded.TryGetValue(id, out var seededHash))
            {
                changed = true;
                if (existing is null)
                {
                    seeded[id] = fileHash;
                    await storage.PutAsync(DocKinds.Report, id, content, ct);
                    logger.LogInformation("已加入範例報表 {Id}", id);
                    continue;
                }
                // 已經有同 id 的報表（例如以前從 data/reports 匯入的範例）：是以前發出去的某一版才更新，否則是使用者的報表
                if (PreviousSampleHashes.TryGetValue(id, out var shipped) && shipped.Contains(Hash(existing.Content)))
                {
                    if (Hash(existing.Content) != fileHash)
                    {
                        await storage.PutAsync(DocKinds.Report, id, content, ct);
                        logger.LogInformation("已更新範例報表 {Id}（新版本的範例有變更，原本那份沒有被修改過）", id);
                    }
                    seeded[id] = fileHash;
                }
                else seeded[id] = UserEdited;
                continue;
            }
            if (existing is null) continue; // 使用者刪掉了
            if (seededHash is null)
            {
                // 舊格式沒有指紋：內容和以前發出去的某一版範例一模一樣，才確定沒被改過
                var current = Hash(existing.Content);
                seededHash = PreviousSampleHashes.TryGetValue(id, out var known) && known.Contains(current) ? current : null;
                // 不是任何一版發出去的內容：當成使用者改過，之後的新版範例都不覆蓋
                if (seededHash is null) { seeded[id] = UserEdited; changed = true; continue; }
            }
            if (seededHash == fileHash) continue; // 範例沒變
            if (Hash(existing.Content) != seededHash) continue; // 使用者改過：保留
            await storage.PutAsync(DocKinds.Report, id, content, ct);
            seeded[id] = fileHash;
            changed = true;
            logger.LogInformation("已更新範例報表 {Id}（新版本的範例有變更，原本那份沒有被修改過）", id);
        }
        if (changed) await storage.PutAsync(DocKinds.Meta, SeededId, System.Text.Json.JsonSerializer.Serialize(new { version = SeededVersion, reports = seeded }), ct);
    }

    internal const int SeededVersion = 2;

    /// <summary>以前發出去的範例內容指紋（舊格式升級時用來判斷資料庫那份有沒有被改過）。</summary>
    private static readonly Dictionary<string, string[]> PreviousSampleHashes = new(StringComparer.Ordinal)
    {
        ["operations-monitor"] = ["FCCC8B24F4A9D91D6F2BDC4DA24E6D88FAA14FB420619FC37FEE880692EB3BC4", "349483637C56CC18460D86EEC05531DF9567C38FAEDE8E021AAAD49969F73B73"],
        // 改用本機資料之前（使用 Google MCP Toolbox）的版本
        ["modern-showcase"] = ["38F053603EE09CA56148066419BC964A254ACCF0EAD2B7F19324FB5878DBCC2B"],
        ["components-demo"] = ["34B614F1E9706EDE34580CBB91EFC0611C186CB8613802F4C64E3086AA035E56"],
        // 以前放在 data/reports、第一次啟動時匯入的範例
        ["sales-overview"] = ["DD6E99C4D9A56861C0DC3312062BA04848F703E8221ED84B7F328AFBE0C0C65E", "087280446E1E89050CDEFE69AFAF128D5914E185E7963E0E9F7465ACDC6118A5"],
    };

    /// <summary>
    /// 已放進資料庫的範例：id → 放進去時的內容指紋。current = 目前的格式（{"version":2,"reports":{…}}）。
    /// 舊格式：只有 id 的清單（指紋為 null）；或沒有版本號的 id → 指紋（那一版可能把使用者改過的內容當成基準，
    /// 所以只信任「以前發出去的範例」的指紋，其餘重新比對）。
    /// </summary>
    internal static (Dictionary<string, string?> Seeded, bool Current) ReadSeeded(string? json)
    {
        var empty = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return (empty, true);
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json);
            if (node is System.Text.Json.Nodes.JsonArray list)
                return (list.Select(x => x?.ToString()).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal)
                    .ToDictionary(x => x!, _ => (string?)null, StringComparer.Ordinal), false);
            if (node is System.Text.Json.Nodes.JsonObject obj && obj["version"] is not null && obj["reports"] is System.Text.Json.Nodes.JsonObject reports)
                return (reports.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString(), StringComparer.Ordinal), true);
            if (node is System.Text.Json.Nodes.JsonObject old)
                return (old.ToDictionary(kv => kv.Key, kv =>
                {
                    var h = kv.Value?.ToString();
                    return h is not null && PreviousSampleHashes.TryGetValue(kv.Key, out var known) && known.Contains(h) ? h : null;
                }, StringComparer.Ordinal), false);
        }
        catch (System.Text.Json.JsonException) { }
        return (empty, true);
    }

    /// <summary>報表是不是用到已移除的內建範例資料來源。</summary>
    private static bool UsesRemovedSource(string reportJson) =>
        BuiltInSources.RemovedBuiltIns.Any(id => reportJson.Contains($"\"source\": \"{id}\"", StringComparison.Ordinal)
            || reportJson.Contains($"\"source\":\"{id}\"", StringComparison.Ordinal));

    internal static string Hash(string content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
}
