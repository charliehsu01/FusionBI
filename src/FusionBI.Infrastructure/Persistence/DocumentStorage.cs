using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace FusionBI.Infrastructure.Persistence;

/// <summary>一份儲存的文件（JSON 或 XML 內容）。</summary>
public sealed record StoredDocument(string Kind, string Id, string Content, DateTimeOffset UpdatedAt);

/// <summary>
/// 文件儲存：FusionBI 的設定、帳號、報表、資料模型、快照都是 JSON 文件，
/// 所以底層只需要「依種類 + id 存取文件」。實作有兩種：
///   - <see cref="SqlDocumentStorage"/>：SQLite（預設）或 SQL Server 的一張資料表 fb_documents，系統實際使用的後台資料；
///   - <see cref="FileDocumentStorage"/>：資料夾中的檔案（settings.json、reports/{id}.json…），只用來匯入舊版資料 / 範例資料，以及 MCP 目錄快取。
/// 上層的各個 Store（加密、快取、預設值）不需要知道用的是哪一種。
/// </summary>
public interface IDocumentStorage
{
    /// <summary>顯示用名稱（健康檢查、記錄）。</summary>
    string Name { get; }
    Task<StoredDocument?> GetAsync(string kind, string id, CancellationToken ct);
    Task<IReadOnlyList<StoredDocument>> ListAsync(string kind, CancellationToken ct);
    Task PutAsync(string kind, string id, string content, CancellationToken ct);
    Task<bool> DeleteAsync(string kind, string id, CancellationToken ct);
    /// <summary>最後修改時間（用來判斷快取是否過期），不讀內容。</summary>
    Task<DateTimeOffset?> StampAsync(string kind, string id, CancellationToken ct);
}

/// <summary>文件種類。在資料夾中對應的檔案位置寫在 <see cref="FileDocumentStorage"/>。</summary>
public static class DocKinds
{
    public const string Settings = "settings";
    public const string Users = "users";
    public const string Model = "model";
    public const string Report = "report";
    public const string Snapshot = "snapshot";
    public const string Catalog = "catalog";
    public const string DataProtectionKey = "dpkey";
    /// <summary>系統自己的紀錄（例如已經放進資料庫的範例報表）。</summary>
    public const string Meta = "meta";
    /// <summary>自訂資料集（上傳的 CSV / Excel）的說明與權限；資料本身在 uploads/ 資料夾。</summary>
    public const string Upload = "upload";
    /// <summary>轉移報表的紀錄（Tableau 工作簿的結構與對應設定；不含工作簿檔案與資料）。</summary>
    public const string Migration = "migration";
    /// <summary>轉移報表：管理員上傳的原儀表板截圖（id = 轉移紀錄 id + 儀表板序號）。</summary>
    public const string MigrationShot = "migshot";
    /// <summary>事件紀錄：每天一份（id = d20270102）。</summary>
    public const string Audit = "audit";
    /// <summary>個人資料庫連線的密碼（加密）。</summary>
    public const string UploadSecret = "upsecret";

    /// <summary>單一文件的種類固定用這個 id。</summary>
    public const string Main = "main";

    /// <summary>搬移資料時要複製的種類（目錄快取可以重建，不搬）。</summary>
    public static readonly string[] Persistent = [Settings, Users, Model, Report, Snapshot, DataProtectionKey, Meta, Upload, Migration, MigrationShot, Audit, UploadSecret];
}

// ------------------------------------------------------------------------------------------------
// 資料夾
// ------------------------------------------------------------------------------------------------

/// <summary>資料夾中的檔案；寫入時先寫暫存檔再取代，避免寫到一半當機導致檔案毀損。</summary>
public sealed class FileDocumentStorage(string dataDirectory) : IDocumentStorage
{
    public string Name => "資料夾";

    public string DataDirectory { get; } = dataDirectory;

    /// <summary>(單一檔案, 資料夾, 副檔名)</summary>
    private static (string? File, string? Dir, string Ext) Map(string kind) => kind switch
    {
        DocKinds.Settings => ("settings.json", null, ".json"),
        DocKinds.Users => ("users.json", null, ".json"),
        DocKinds.Model => ("model.json", null, ".json"),
        DocKinds.Report => (null, "reports", ".json"),
        DocKinds.Snapshot => (null, "snapshots", ".json"),
        DocKinds.Catalog => (null, Path.Combine("cache", "catalog"), ".json"),
        DocKinds.DataProtectionKey => (null, "keys", ".xml"),
        _ => (null, Path.Combine("documents", Safe(kind)), ".json"),
    };

    /// <summary>檔名只允許英數、-、_、.，其他字元換成底線（避免路徑穿越）。</summary>
    internal static string Safe(string id)
    {
        var s = string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')).Trim('.');
        return s.Length == 0 ? "_" : s;
    }

    private string PathOf(string kind, string id)
    {
        var (file, dir, ext) = Map(kind);
        return file is not null ? Path.Combine(DataDirectory, file) : Path.Combine(DataDirectory, dir!, Safe(id) + ext);
    }

    public async Task<StoredDocument?> GetAsync(string kind, string id, CancellationToken ct)
    {
        var path = PathOf(kind, id);
        if (!File.Exists(path)) return null;
        return new StoredDocument(kind, id, await File.ReadAllTextAsync(path, ct), File.GetLastWriteTimeUtc(path));
    }

    public async Task<IReadOnlyList<StoredDocument>> ListAsync(string kind, CancellationToken ct)
    {
        var (file, dir, ext) = Map(kind);
        if (file is not null)
            return await GetAsync(kind, DocKinds.Main, ct) is { } single ? [single] : [];

        var folder = Path.Combine(DataDirectory, dir!);
        if (!Directory.Exists(folder)) return [];
        var list = new List<StoredDocument>();
        foreach (var path in Directory.GetFiles(folder, "*" + ext).Order(StringComparer.Ordinal))
            list.Add(new StoredDocument(kind, Path.GetFileNameWithoutExtension(path), await File.ReadAllTextAsync(path, ct), File.GetLastWriteTimeUtc(path)));
        return list;
    }

    public async Task PutAsync(string kind, string id, string content, CancellationToken ct)
    {
        var path = PathOf(kind, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, content, ct);
        File.Move(temp, path, overwrite: true);
    }

    public Task<bool> DeleteAsync(string kind, string id, CancellationToken ct)
    {
        var path = PathOf(kind, id);
        if (!File.Exists(path)) return Task.FromResult(false);
        File.Delete(path);
        return Task.FromResult(true);
    }

    public Task<DateTimeOffset?> StampAsync(string kind, string id, CancellationToken ct)
    {
        var path = PathOf(kind, id);
        return Task.FromResult<DateTimeOffset?>(File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null);
    }
}

// ------------------------------------------------------------------------------------------------
// SQLite / SQL Server
// ------------------------------------------------------------------------------------------------

/// <summary>
/// 所有文件放在一張資料表 fb_documents(kind, id, content, version, updated_at)。
/// SQL Server 放在自己的 schema（預設 fusionbi.fb_documents），不會和同一個資料庫裡其他系統的資料表打架。
/// 用 ADO.NET 直接下 SQL（不需要 EF Core 與 migration），SQLite 與 SQL Server 只差在建表與 upsert 的語法。
/// </summary>
public sealed class SqlDocumentStorage(DatabaseConfig config) : IDocumentStorage
{
    public const string Table = "fb_documents";

    public string Name => config.Provider == DatabaseProvider.SqlServer ? $"SQL Server（schema {Schema}）" : "SQLite";

    private bool IsSqlServer => config.Provider == DatabaseProvider.SqlServer;

    /// <summary>SQL 裡用的資料表名稱：SQL Server 帶 schema（[fusionbi].[fb_documents]）。schema 已在載入設定時驗證過格式。</summary>
    private string T => IsSqlServer ? $"[{Schema}].[{Table}]" : Table;

    private string Schema => DatabaseConfigLoader.NormalizeSchema(config.Schema);

    /// <summary>SQL Server 使用的 schema（SQLite 為 null）。</summary>
    public string? SchemaName => IsSqlServer ? Schema : null;

    private DbConnection CreateConnection() => IsSqlServer
        ? new SqlConnection(config.ConnectionString)
        : new SqliteConnection(config.ConnectionString);

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var conn = CreateConnection();
        await conn.OpenAsync(ct);
        return conn;
    }

    private static DbCommand Command(DbConnection conn, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    /// <summary>SQLite 存 ISO 8601 文字；SQL Server 用 datetimeoffset。</summary>
    private object Now() => IsSqlServer ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset ReadTime(object value) => value switch
    {
        DateTimeOffset d => d,
        DateTime d => new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)),
        string s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
        _ => DateTimeOffset.MinValue,
    };

    /// <summary>
    /// 上一次 <see cref="EnsureSchemaAsync"/> 是否把舊版放在 dbo 的資料表搬進專案的 schema。
    /// </summary>
    public bool MovedFromDbo { get; private set; }

    /// <summary>
    /// 建立資料表（SQL Server 的資料庫與 schema 不存在時一併建立，帳號需要有權限）。
    /// 舊版把資料表放在 dbo：第一次用新的 schema 時整張表搬過去（ALTER SCHEMA TRANSFER，資料不動）。
    /// </summary>
    public async Task EnsureSchemaAsync(CancellationToken ct)
    {
        MovedFromDbo = false;
        if (IsSqlServer) await EnsureSqlServerDatabaseAsync(ct);
        await using var conn = await OpenAsync(ct);
        if (IsSqlServer)
        {
            // CREATE SCHEMA 必須是批次中的第一個敘述，所以用 EXEC；三個步驟分開執行，避免編譯時找不到還沒建立的 schema
            await using (var cmd = Command(conn, $"IF SCHEMA_ID(@s) IS NULL EXEC(N'CREATE SCHEMA [{Schema}]');", ("@s", Schema)))
                await cmd.ExecuteNonQueryAsync(ct);
            if (!Schema.Equals("dbo", StringComparison.OrdinalIgnoreCase))
            {
                await using var check = Command(conn,
                    $"SELECT CASE WHEN OBJECT_ID(N'{T}', N'U') IS NULL AND OBJECT_ID(N'[dbo].[{Table}]', N'U') IS NOT NULL THEN 1 ELSE 0 END");
                if (Convert.ToInt32(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1)
                {
                    await using var move = Command(conn, $"ALTER SCHEMA [{Schema}] TRANSFER [dbo].[{Table}];");
                    await move.ExecuteNonQueryAsync(ct);
                    MovedFromDbo = true;
                }
            }
        }
        var ddl = IsSqlServer
            ? $"""
               IF OBJECT_ID(N'{T}', N'U') IS NULL
               CREATE TABLE {T} (
                   kind NVARCHAR(50) NOT NULL,
                   id NVARCHAR(200) NOT NULL,
                   content NVARCHAR(MAX) NOT NULL,
                   version INT NOT NULL CONSTRAINT DF_{Table}_version DEFAULT 1,
                   updated_at DATETIMEOFFSET NOT NULL,
                   CONSTRAINT PK_{Table} PRIMARY KEY (kind, id));
               """
            : $"""
               CREATE TABLE IF NOT EXISTS {Table} (
                   kind TEXT NOT NULL,
                   id TEXT NOT NULL,
                   content TEXT NOT NULL,
                   version INTEGER NOT NULL DEFAULT 1,
                   updated_at TEXT NOT NULL,
                   PRIMARY KEY (kind, id));
               """;
        await using (var cmd = Command(conn, ddl)) await cmd.ExecuteNonQueryAsync(ct);
        if (!IsSqlServer)
        {
            // WAL：讀寫可以同時進行（IIS 多個請求同時存取）
            await using var wal = Command(conn, "PRAGMA journal_mode=WAL;");
            await wal.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task EnsureSqlServerDatabaseAsync(CancellationToken ct)
    {
        var csb = new SqlConnectionStringBuilder(config.ConnectionString);
        if (string.IsNullOrEmpty(csb.InitialCatalog)) return;
        try
        {
            await using var conn = new SqlConnection(csb.ConnectionString);
            await conn.OpenAsync(ct);
        }
        catch (SqlException ex) when (ex.Number == 4060)
        {
            var master = new SqlConnectionStringBuilder(csb.ConnectionString) { InitialCatalog = "master" };
            await using var conn = new SqlConnection(master.ConnectionString);
            await conn.OpenAsync(ct);
            var name = csb.InitialCatalog.Replace("]", "]]", StringComparison.Ordinal);
            await using var cmd = Command(conn, $"IF DB_ID(@name) IS NULL CREATE DATABASE [{name}]", ("@name", csb.InitialCatalog));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<long> CountAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, $"SELECT COUNT(*) FROM {T}");
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
    }

    public async Task<StoredDocument?> GetAsync(string kind, string id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, $"SELECT content, updated_at FROM {T} WHERE kind = @k AND id = @i", ("@k", kind), ("@i", id));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new StoredDocument(kind, id, r.GetString(0), ReadTime(r.GetValue(1))) : null;
    }

    public async Task<IReadOnlyList<StoredDocument>> ListAsync(string kind, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, $"SELECT id, content, updated_at FROM {T} WHERE kind = @k ORDER BY id", ("@k", kind));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<StoredDocument>();
        while (await r.ReadAsync(ct)) list.Add(new StoredDocument(kind, r.GetString(0), r.GetString(1), ReadTime(r.GetValue(2))));
        return list;
    }

    public async Task PutAsync(string kind, string id, string content, CancellationToken ct)
    {
        var sql = IsSqlServer
            ? $"""
               SET XACT_ABORT ON;
               BEGIN TRAN;
               UPDATE {T} WITH (UPDLOCK, HOLDLOCK) SET content = @c, version = version + 1, updated_at = @u WHERE kind = @k AND id = @i;
               IF @@ROWCOUNT = 0 INSERT INTO {T} (kind, id, content, version, updated_at) VALUES (@k, @i, @c, 1, @u);
               COMMIT;
               """
            : $"""
               INSERT INTO {Table} (kind, id, content, version, updated_at) VALUES (@k, @i, @c, 1, @u)
               ON CONFLICT (kind, id) DO UPDATE SET content = excluded.content, version = {Table}.version + 1, updated_at = excluded.updated_at;
               """;
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, sql, ("@k", kind), ("@i", id), ("@c", content), ("@u", Now()));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> DeleteAsync(string kind, string id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, $"DELETE FROM {T} WHERE kind = @k AND id = @i", ("@k", kind), ("@i", id));
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<DateTimeOffset?> StampAsync(string kind, string id, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = Command(conn, $"SELECT updated_at FROM {T} WHERE kind = @k AND id = @i", ("@k", kind), ("@i", id));
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is null or DBNull ? null : ReadTime(v);
    }
}

// ------------------------------------------------------------------------------------------------
// 搬移
// ------------------------------------------------------------------------------------------------

/// <param name="Copied">複製的筆數。</param>
/// <param name="Mismatched">複製後讀回來內容不一樣（或讀不到）的文件：「種類/id」。</param>
/// <param name="PerKind">每種文件複製了幾份。</param>
public sealed record CopyResult(int Copied, IReadOnlyList<string> Mismatched, IReadOnlyDictionary<string, int> PerKind);

public static class DocumentCopier
{
    /// <summary>每種要搬的文件各有幾份（給「切換前先看會搬什麼」用）。</summary>
    public static async Task<Dictionary<string, int>> CountAsync(IDocumentStorage storage, CancellationToken ct)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var kind in DocKinds.Persistent) counts[kind] = (await storage.ListAsync(kind, ct)).Count;
        return counts;
    }

    /// <summary>
    /// 複製所有要保存的文件，再逐筆讀回來比對內容，確認目標裡的每一份都和原本一模一樣。
    /// 原本的資料不動，隨時可以切回來。
    /// </summary>
    public static async Task<CopyResult> CopyAndVerifyAsync(IDocumentStorage from, IDocumentStorage to, CancellationToken ct)
    {
        var mismatched = new List<string>();
        var perKind = new Dictionary<string, int>(StringComparer.Ordinal);
        var count = 0;
        foreach (var kind in DocKinds.Persistent)
        {
            var docs = await from.ListAsync(kind, ct);
            foreach (var doc in docs) await to.PutAsync(kind, doc.Id, doc.Content, ct);
            foreach (var doc in docs)
            {
                var back = await to.GetAsync(kind, doc.Id, ct);
                if (back is null || back.Content != doc.Content) mismatched.Add($"{kind}/{doc.Id}");
            }
            perKind[kind] = docs.Count;
            count += docs.Count;
        }
        return new CopyResult(count, mismatched, perKind);
    }

    /// <summary>把所有需要保存的文件從一個儲存複製到另一個（覆蓋同 id），回傳複製的筆數。</summary>
    public static async Task<int> CopyAllAsync(IDocumentStorage from, IDocumentStorage to, CancellationToken ct)
    {
        var count = 0;
        foreach (var kind in DocKinds.Persistent)
        {
            foreach (var doc in await from.ListAsync(kind, ct))
            {
                await to.PutAsync(kind, doc.Id, doc.Content, ct);
                count++;
            }
        }
        return count;
    }
}
