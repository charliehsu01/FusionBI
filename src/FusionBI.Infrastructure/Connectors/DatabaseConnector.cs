using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>建立資料庫連線（測試時換成假的資料庫）。</summary>
public interface IDatabaseConnectionFactory
{
    DbConnection Create(DatabaseSourceSettings settings);

    /// <summary>每個指令建立後的設定（例如 Oracle 依名稱綁定參數）。</summary>
    void Configure(DbCommand command, DatabaseEngine engine);
}

/// <summary>
/// SQL Server（Microsoft.Data.SqlClient）與 Oracle（Oracle.ManagedDataAccess.Core，純 .NET，不用另外安裝 Oracle Client）。
/// 連線字串用驅動自己的 builder 組出來，帳號密碼不會被拼接進 SQL。
/// </summary>
public sealed class DatabaseConnectionFactory : IDatabaseConnectionFactory
{
    public DbConnection Create(DatabaseSourceSettings s)
    {
        var password = EnvExpander.Expand(s.Password) ?? "";
        if (s.Engine == DatabaseEngine.Oracle)
        {
            var b = new Oracle.ManagedDataAccess.Client.OracleConnectionStringBuilder();
            b["Data Source"] = $"{s.Host.Trim()}:{s.EffectivePort}/{s.Database?.Trim()}";
            b["User Id"] = s.User?.Trim() ?? "";
            b["Password"] = password;
            b["Connection Timeout"] = 15;
            ApplyOptions(b, s.Options);
            return new Oracle.ManagedDataAccess.Client.OracleConnection(b.ConnectionString);
        }

        var sql = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder();
        // 具名執行個體（host\instance）不加連接埠；有指定連接埠才加
        var host = s.Host.Trim();
        sql["Data Source"] = host.Contains('\\') && s.Port is null ? host : $"{host},{s.EffectivePort}";
        if (!string.IsNullOrWhiteSpace(s.Database)) sql["Initial Catalog"] = s.Database.Trim();
        if (string.IsNullOrWhiteSpace(s.User))
            sql["Integrated Security"] = true; // Windows 驗證：用 IIS 應用程式集區的身分
        else
        {
            sql["User ID"] = s.User.Trim();
            sql["Password"] = password;
        }
        sql["Application Name"] = "FusionBI";
        sql["Connect Timeout"] = 15;
        ApplyOptions(sql, s.Options);
        return new Microsoft.Data.SqlClient.SqlConnection(sql.ConnectionString);
    }

    public void Configure(DbCommand command, DatabaseEngine engine)
    {
        // Oracle 預設依位置綁定參數；改成依名稱，SQL 裡的 :名稱 才會對到
        if (command is Oracle.ManagedDataAccess.Client.OracleCommand oracle) oracle.BindByName = true;
    }

    /// <summary>「其他連線參數」：key=value;key=value，交給驅動檢查（不認得的參數會出現清楚的錯誤）。</summary>
    private static void ApplyOptions(DbConnectionStringBuilder builder, string? options)
    {
        if (string.IsNullOrWhiteSpace(options)) return;
        var extra = new DbConnectionStringBuilder { ConnectionString = options };
        foreach (string key in extra.Keys)
        {
            try
            {
                builder[key] = extra[key];
            }
            catch (ArgumentException)
            {
                throw new ArgumentException($"其他連線參數「{key}」不是這個資料庫驅動支援的設定。");
            }
        }
    }
}

/// <summary>
/// 資料庫直接連線：管理員開放的資料表 / 檢視表與自訂查詢，每個是一個資料集（tool 名稱 = 資料表名稱或查詢識別碼）。
/// 只執行讀取：資料表一律 SELECT，自訂查詢存檔與執行前都檢查是唯讀的單一 SELECT；每次最多取回 MaxRows 列、逾時用連線的設定。
/// </summary>
public sealed class DatabaseConnector(IDatabaseConnectionFactory factory, ILogger<DatabaseConnector> logger) : IDataSourceConnector, IDatabaseBrowser
{
    /// <summary>資料目錄的範例列數。</summary>
    private const int SampleRows = 20;

    public DataSourceKind Kind => DataSourceKind.Database;

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var s = Settings(connection);
        // 「測試連線」也走這裡：先確認真的連得上
        await using (var conn = await OpenAsync(s, ct)) { }
        return Tools(s);
    }

    public async Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct)
    {
        var s = Settings(connection);
        var datasets = new List<CatalogDataset>();
        await using var conn = await OpenAsync(s, ct);
        foreach (var tool in Tools(s))
        {
            var query = s.Queries.FirstOrDefault(q => q.Name == tool.Name);
            var table = query is null ? s.Tables.First(t => t.Name.Trim() == tool.Name) : null;
            var annotation = model.Find(connection.Id, tool.Name);
            var group = query is null ? "資料表 / 檢視表" : "自訂查詢";
            var display = query is null ? tool.Name : string.IsNullOrWhiteSpace(query.Label) ? query.Name : query.Label!;
            var hint = query is null
                ? $"資料表直接取回（最多 {s.MaxRows:N0} 列）。資料量大時請管理員改用自訂查詢先篩選或彙總。"
                : query.Parameters.Count > 0
                    ? $"參數：{string.Join("、", query.Parameters.Select(p => $"{p.Name}（{TypeLabel(p.Type)}{(p.Required ? "，必填" : "")}{(string.IsNullOrEmpty(p.Default) ? "" : $"，預設 {p.Default}")}）"))}。最多取回 {s.MaxRows:N0} 列。"
                    : $"最多取回 {s.MaxRows:N0} 列。";
            // 有必填參數又沒有預設值：不先試跑（欄位要等報表傳參數執行時才知道）
            if (query is not null && query.Parameters.Any(p => p.Required && string.IsNullOrEmpty(p.Default)))
            {
                datasets.Add(new CatalogDataset(connection.Id, tool.Name, display, annotation?.Description ?? tool.Description,
                    tool.Name, new JsonObject(), tool.InputSchema, [], [], hint, Group: group));
                continue;
            }
            try
            {
                var defaults = new JsonObject();
                if (query is not null)
                    foreach (var p in query.Parameters.Where(p => !string.IsNullOrEmpty(p.Default))) defaults[p.Name] = p.Default;
                var result = await RunAsync(conn, s, table?.Name, query, defaults, SampleRows, connection.TimeoutSeconds, ct);
                var fields = result.Columns
                    .Select(c => new CatalogField(c.Name, c.Type, annotation?.FieldDescriptions.TryGetValue(c.Name, out var d) == true ? d : null))
                    .ToList();
                datasets.Add(new CatalogDataset(connection.Id, tool.Name, display, annotation?.Description ?? tool.Description,
                    tool.Name, new JsonObject(), tool.InputSchema, fields, result.Rows.Take(3).ToList(), hint, Group: group));
            }
            catch (Exception ex) when (ex is DbException or ArgumentException or InvalidOperationException or FormatException)
            {
                datasets.Add(new CatalogDataset(connection.Id, tool.Name, display, tool.Description, tool.Name, new JsonObject(),
                    tool.InputSchema, [], [], hint, Error: ex.Message, Group: group));
            }
        }
        return new SourceCatalog(connection.Id, connection.Name, Kind, datasets);
    }

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct, string? dataPath = null)
    {
        var s = Settings(connection);
        var query = s.Queries.FirstOrDefault(q => q.Name == tool);
        var table = query is null ? s.Tables.FirstOrDefault(t => t.Name.Trim() == tool)?.Name.Trim() : null;
        if (query is null && table is null)
            throw new KeyNotFoundException($"資料來源「{connection.Name}」沒有開放「{tool}」（請管理員在設定頁的資料庫連線中開放這個資料表或查詢）。");
        await using var conn = await OpenAsync(s, ct);
        var result = await RunAsync(conn, s, table, query, args, s.MaxRows, connection.TimeoutSeconds, ct);
        if (result.Truncated)
            logger.LogWarning("資料庫 {Source} 的 {Tool} 超過 {Max} 列，只取回前 {Max} 列（請改用自訂查詢先篩選或彙總）", connection.Name, tool, s.MaxRows, s.MaxRows);
        return result.Rows;
    }

    public async Task<DataShape> ExploreAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var rows = await FetchAsync(connection, tool, args, ct);
        var payload = new JsonArray(rows.Take(200).Select(r => (JsonNode)r.DeepClone()).ToArray());
        return new DataShape(RowParser.Shape(payload), RowParser.AutoPath(payload));
    }

    // ── 管理員功能 ──

    public async Task<IReadOnlyList<DatabaseObject>> ListObjectsAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var s = Settings(connection);
        await using var conn = await OpenAsync(s, ct);
        const int limit = 5000;
        var sqls = s.Engine == DatabaseEngine.Oracle
            ? new[]
            {
                // 12c 以上：排除 Oracle 系統帳號
                "SELECT owner, table_name, 'TABLE' FROM all_tables WHERE owner IN (SELECT username FROM all_users WHERE oracle_maintained = 'N') " +
                "UNION ALL SELECT owner, view_name, 'VIEW' FROM all_views WHERE owner IN (SELECT username FROM all_users WHERE oracle_maintained = 'N') ORDER BY 1, 2",
                // 舊版（沒有 oracle_maintained 欄位）：只列自己的
                "SELECT USER, table_name, 'TABLE' FROM user_tables UNION ALL SELECT USER, view_name, 'VIEW' FROM user_views ORDER BY 1, 2",
            }
            : ["SELECT TABLE_SCHEMA, TABLE_NAME, CASE TABLE_TYPE WHEN 'VIEW' THEN 'VIEW' ELSE 'TABLE' END FROM INFORMATION_SCHEMA.TABLES ORDER BY 1, 2"];
        DbException? last = null;
        foreach (var sql in sqls)
        {
            try
            {
                await using var cmd = Command(conn, s, sql, connection.TimeoutSeconds);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var list = new List<DatabaseObject>();
                while (list.Count < limit && await reader.ReadAsync(ct))
                    list.Add(new DatabaseObject(reader.GetValue(0)?.ToString() ?? "", reader.GetValue(1)?.ToString() ?? "", reader.GetValue(2)?.ToString() ?? "TABLE"));
                return list;
            }
            catch (DbException ex)
            {
                last = ex;
            }
        }
        throw last!;
    }

    public async Task<DatabasePreview> PreviewAsync(DataSourceConnection connection, string? table, DatabaseQuery? query, JsonObject args, int maxRows, CancellationToken ct)
    {
        var s = Settings(connection);
        if (query is not null && SqlSafety.ReadOnlyProblem(query.Sql) is { } problem) throw new ArgumentException(problem);
        if (query is null && string.IsNullOrWhiteSpace(table)) throw new ArgumentException("請選擇要預覽的資料表或查詢。");
        var sw = Stopwatch.StartNew();
        await using var conn = await OpenAsync(s, ct);
        var result = await RunAsync(conn, s, table?.Trim(), query, args, Math.Clamp(maxRows, 1, 500), connection.TimeoutSeconds, ct);
        return new DatabasePreview(result.Columns, result.Rows, result.Truncated, sw.ElapsedMilliseconds);
    }

    // ── 執行 ──

    internal sealed record Result(IReadOnlyList<ColumnInfo> Columns, List<JsonObject> Rows, bool Truncated);

    /// <summary>執行資料表或自訂查詢，最多讀 maxRows 列（多讀一列判斷是否被截斷）。</summary>
    internal async Task<Result> RunAsync(DbConnection conn, DatabaseSourceSettings s, string? table, DatabaseQuery? query, JsonObject args, int maxRows, int timeoutSeconds, CancellationToken ct)
    {
        string sql;
        await using var cmd = conn.CreateCommand();
        factory.Configure(cmd, s.Engine);
        cmd.CommandTimeout = Math.Max(5, timeoutSeconds);
        if (query is not null)
        {
            // 執行前再檢查一次：設定檔可能被手動修改過
            if (SqlSafety.ReadOnlyProblem(query.Sql) is { } problem) throw new ArgumentException($"查詢「{query.Name}」不能執行：{problem}");
            sql = query.Sql.Trim().TrimEnd(';');
            foreach (var p in query.Parameters) cmd.Parameters.Add(Parameter(cmd, s.Engine, p, args));
        }
        else
        {
            sql = TableSql(s.Engine, table!, maxRows + 1);
        }
        cmd.CommandText = sql;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var names = UniqueNames(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList());
        var types = Enumerable.Range(0, reader.FieldCount).Select(i => TypeName(reader.GetFieldType(i))).ToArray();
        var columns = names.Select((n, i) => new ColumnInfo(n, types[i])).ToList();
        var rows = new List<JsonObject>();
        var truncated = false;
        while (await reader.ReadAsync(ct))
        {
            if (rows.Count >= maxRows) { truncated = true; break; }
            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++) row[names[i]] = Value(reader, i);
            rows.Add(row);
        }
        if (truncated)
        {
            // 自訂查詢可能還有很多列：不用讀完，直接取消
            try { cmd.Cancel(); } catch (DbException) { }
        }
        return new Result(columns, rows, truncated);
    }

    /// <summary>資料表的 SELECT：名稱逐段加上引號（防止名稱被當成 SQL），列數上限是整數。</summary>
    internal static string TableSql(DatabaseEngine engine, string table, int limit)
    {
        var parts = table.Trim().Split('.');
        if (engine == DatabaseEngine.Oracle)
        {
            // Oracle 沒加引號的名稱一律是大寫：手動輸入的小寫名稱（sales.orders）轉成大寫；大小寫混合的照原樣
            static string Part(string p) => p.All(c => !char.IsUpper(c)) && System.Text.RegularExpressions.Regex.IsMatch(p, "^[a-z][a-z0-9_$#]*$") ? p.ToUpperInvariant() : p;
            var name = string.Join(".", parts.Select(p => "\"" + Part(p).Replace("\"", "\"\"") + "\""));
            return $"SELECT * FROM {name} WHERE ROWNUM <= {limit}";
        }
        var sqlName = string.Join(".", parts.Select(p => "[" + p.Replace("]", "]]") + "]"));
        return $"SELECT TOP ({limit}) * FROM {sqlName}";
    }

    private static DbParameter Parameter(DbCommand cmd, DatabaseEngine engine, DatabaseQueryParameter p, JsonObject args)
    {
        var param = cmd.CreateParameter();
        param.ParameterName = engine == DatabaseEngine.Oracle ? p.Name : "@" + p.Name;
        var raw = args.FirstOrDefault(kv => string.Equals(kv.Key, p.Name, StringComparison.OrdinalIgnoreCase)).Value;
        var text = raw switch
        {
            null => p.Default,
            JsonValue v when v.TryGetValue<string>(out var str) => str,
            _ => raw.ToJsonString(),
        };
        if (string.IsNullOrEmpty(text))
        {
            if (p.Required) throw new ArgumentException($"缺少必填參數「{p.Name}」。");
            param.Value = DBNull.Value;
            param.DbType = p.Type switch { DatabaseParameterType.Number => DbType.Decimal, DatabaseParameterType.Date => DbType.DateTime, _ => DbType.String };
            return param;
        }
        if (!DatabaseValues.TryConvert(text, p.Type, out var value))
            throw new ArgumentException($"參數「{p.Name}」的值「{text}」不是{TypeLabel(p.Type)}。");
        param.Value = value;
        param.DbType = p.Type switch { DatabaseParameterType.Number => DbType.Decimal, DatabaseParameterType.Date => DbType.DateTime, _ => DbType.String };
        return param;
    }

    /// <summary>一格資料 → JSON：日期寫成 DuckDB 看得懂的 ISO 格式，二進位資料不取。</summary>
    internal static JsonNode? Value(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i)) return null;
        object v;
        try
        {
            v = reader.GetValue(i);
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException)
        {
            // Oracle NUMBER 超過 .NET decimal 範圍：改用 double
            try { return JsonValue.Create(reader.GetDouble(i)); }
            catch (Exception) { return null; }
        }
        return v switch
        {
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            byte or sbyte or short or ushort or int or uint or long => JsonValue.Create(Convert.ToInt64(v, CultureInfo.InvariantCulture)),
            ulong ul => JsonValue.Create(ul),
            decimal d => d == decimal.Truncate(d) && Math.Abs(d) < 9_007_199_254_740_992m ? JsonValue.Create((long)d) : JsonValue.Create(d),
            double dbl => double.IsFinite(dbl) ? JsonValue.Create(dbl) : null,
            float f => float.IsFinite(f) ? JsonValue.Create((double)f) : null,
            DateTime dt => JsonValue.Create(dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            DateTimeOffset dto => JsonValue.Create(dto.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            DateOnly d0 => JsonValue.Create(d0.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            TimeSpan ts => JsonValue.Create(ts.ToString("c", CultureInfo.InvariantCulture)),
            Guid g => JsonValue.Create(g.ToString()),
            byte[] => null,
            _ => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture)),
        };
    }

    internal static string TypeName(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(bool)) return "boolean";
        if (t == typeof(byte) || t == typeof(short) || t == typeof(int) || t == typeof(long)) return "integer";
        if (t == typeof(decimal) || t == typeof(double) || t == typeof(float)) return "number";
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly)) return "date";
        return "string";
    }

    /// <summary>重複或空白的欄位名稱（例如兩個 COUNT(*)）改成可以用的名稱。</summary>
    private static List<string> UniqueNames(List<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            var n = string.IsNullOrWhiteSpace(names[i]) ? $"column{i + 1}" : names[i];
            var candidate = n;
            for (var k = 2; !used.Add(candidate); k++) candidate = $"{n}_{k}";
            result.Add(candidate);
        }
        return result;
    }

    private async Task<DbConnection> OpenAsync(DatabaseSourceSettings s, CancellationToken ct)
    {
        var conn = factory.Create(s);
        try
        {
            await conn.OpenAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private DbCommand Command(DbConnection conn, DatabaseSourceSettings s, string sql, int timeoutSeconds)
    {
        var cmd = conn.CreateCommand();
        factory.Configure(cmd, s.Engine);
        cmd.CommandText = sql;
        cmd.CommandTimeout = Math.Max(5, timeoutSeconds);
        return cmd;
    }

    private static DatabaseSourceSettings Settings(DataSourceConnection c) =>
        c.Database ?? throw new InvalidOperationException($"資料來源「{c.Name}」沒有資料庫連線設定。");

    private static IReadOnlyList<McpToolInfo> Tools(DatabaseSourceSettings s) =>
    [
        .. s.Tables.Select(t => new McpToolInfo(t.Name.Trim(), string.IsNullOrWhiteSpace(t.Description) ? "資料表 / 檢視表：" + t.Name.Trim() : t.Description,
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() })),
        .. s.Queries.Select(q => new McpToolInfo(q.Name, q.Description ?? q.Label, InputSchema(q))),
    ];

    /// <summary>自訂查詢的參數 → JSON Schema（報表參數與 AI 會依此傳值）。</summary>
    private static JsonObject InputSchema(DatabaseQuery q)
    {
        var props = new JsonObject();
        foreach (var p in q.Parameters)
        {
            var prop = new JsonObject { ["type"] = p.Type == DatabaseParameterType.Number ? "number" : "string" };
            if (p.Type == DatabaseParameterType.Date) prop["format"] = "date";
            if (!string.IsNullOrWhiteSpace(p.Description)) prop["description"] = p.Description;
            if (!string.IsNullOrEmpty(p.Default)) prop["default"] = p.Default;
            props[p.Name] = prop;
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = props };
        var required = q.Parameters.Where(p => p.Required && string.IsNullOrEmpty(p.Default)).Select(p => (JsonNode)JsonValue.Create(p.Name)!).ToArray();
        if (required.Length > 0) schema["required"] = new JsonArray(required);
        return schema;
    }

    private static string TypeLabel(DatabaseParameterType t) => t switch
    {
        DatabaseParameterType.Number => "數字",
        DatabaseParameterType.Date => "日期",
        _ => "文字",
    };
}
