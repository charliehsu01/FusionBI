using System.Data.Common;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuckDB.NET.Data;
using FusionBI.Application.Abstractions;
using ColumnInfo = FusionBI.Application.Abstractions.ColumnInfo;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Fusion;

/// <summary>
/// 以記憶體內 DuckDB 做資料融合：
///   1. 每個 dataset 載入成 __raw_{name}（原始）與 {name}（套用篩選後）
///   2. 篩選以 DELETE 套用在 {name} 上，因此所有 JOIN 到它的查詢都會被連動篩選（交叉篩選）
///   3. 關閉外部存取後才執行使用者 / AI 的 SQL —— 只能碰記憶體內的資料表
/// 每次執行都建立全新的資料庫，彼此隔離、可重現。
/// </summary>
public sealed class DuckDbFusionEngine(ILogger<DuckDbFusionEngine> logger) : IFusionEngine
{
    public async Task<FusionResult> ExecuteAsync(FusionRequest request, CancellationToken ct)
    {
        var warnings = new List<string>();
        var results = new List<QueryResult>();
        var tempDir = Directory.CreateTempSubdirectory("fusionbi-");

        try
        {
            await using var conn = new DuckDBConnection("DataSource=:memory:");
            await conn.OpenAsync(ct);

            var columns = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ds in request.Datasets)
            {
                try
                {
                    columns[ds.Name] = await LoadAsync(conn, ds, tempDir.FullName, ct);
                }
                catch (Exception ex) when (ex is DbException or IOException)
                {
                    warnings.Add($"資料集「{ds.Name}」載入失敗：{ex.Message}");
                    await ExecAsync(conn, $"CREATE OR REPLACE TABLE {Q(ds.Name)} AS SELECT NULL::VARCHAR AS _empty WHERE false", ct);
                    columns[ds.Name] = new HashSet<string>(StringComparer.Ordinal) { "_empty" };
                }
            }

            var filtered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var filter in request.Filters)
            {
                var warning = await ApplyFilterAsync(conn, filter, columns, ct);
                if (warning is not null) warnings.Add(warning);
                else if (FieldRef.TryParse(filter.Field, out var fr)) filtered.Add(fr.Dataset);
            }

            if (filtered.Count > 0 && request.Relationships is { Count: > 0 })
                await PropagateAsync(conn, request.Relationships, filtered, columns, warnings, ct);

            // 手動融合的衍生資料表（VIEW 會即時反映上面套用的篩選）
            foreach (var view in request.Views ?? [])
            {
                if (!SqlGuard.IsSingleSelect(view.Sql)) { warnings.Add($"衍生資料表「{view.Name}」的 SQL 不合法，已略過。"); continue; }
                try
                {
                    await ExecAsync(conn, $"CREATE OR REPLACE VIEW {Q(view.Name)} AS {SqlGuard.Normalize(view.Sql)}", ct);
                }
                catch (DbException ex)
                {
                    warnings.Add($"衍生資料表「{view.Name}」建立失敗：{ex.Message}");
                }
            }

            await ExecAsync(conn, "SET enable_external_access = false", ct);
            await ExecAsync(conn, "SET lock_configuration = true", ct);

            foreach (var q in request.Queries)
                results.Add(await RunQueryAsync(conn, q, request.MaxRows, ct));
        }
        finally
        {
            try { tempDir.Delete(recursive: true); }
            catch (IOException ex) { logger.LogDebug(ex, "清除暫存資料夾失敗"); }
        }

        return new FusionResult(results, warnings);
    }

    private static async Task<HashSet<string>> LoadAsync(DuckDBConnection conn, LoadedDataset ds, string tempDir, CancellationToken ct)
    {
        var raw = Q(FusionNaming.RawTable(ds.Name));
        if (ds.Rows.Count == 0)
        {
            await ExecAsync(conn, $"CREATE TABLE {raw} AS SELECT NULL::VARCHAR AS _empty WHERE false", ct);
        }
        else
        {
            var file = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".ndjson");
            await using (var writer = new StreamWriter(file, false, new UTF8Encoding(false), 1 << 16))
            {
                foreach (var row in ds.Rows) await writer.WriteLineAsync(row.ToJsonString().AsMemory(), ct);
            }
            var path = file.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
            await ExecAsync(conn,
                $"CREATE TABLE {raw} AS SELECT * FROM read_json_auto('{path}', format = 'newline_delimited', sample_size = 20000, union_by_name = true)",
                ct);
        }

        await ExecAsync(conn, $"CREATE TABLE {Q(ds.Name)} AS SELECT * FROM {raw}", ct);

        var cols = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {raw} LIMIT 0";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        for (var i = 0; i < reader.FieldCount; i++) cols.Add(reader.GetName(i));
        return cols;
    }

    private static async Task<string?> ApplyFilterAsync(DuckDBConnection conn, FilterSpec filter, Dictionary<string, HashSet<string>> columns, CancellationToken ct)
    {
        if (!FieldRef.TryParse(filter.Field, out var f)) return $"篩選欄位「{filter.Field}」格式錯誤。";
        if (!columns.TryGetValue(f.Dataset, out var cols)) return $"篩選引用的資料集「{f.Dataset}」未載入，已略過。";
        var column = cols.FirstOrDefault(c => c == f.Column) ?? cols.FirstOrDefault(c => string.Equals(c, f.Column, StringComparison.OrdinalIgnoreCase));
        if (column is null) return $"資料集「{f.Dataset}」沒有欄位「{f.Column}」，篩選已略過。";

        var values = filter.Values.Where(v => v is not null).Select(Literal).ToList();
        if (values.Count == 0) return null;

        var col = Q(column);
        var condition = filter.Operator switch
        {
            FilterOperator.In => $"{col} IN ({string.Join(", ", values)})",
            FilterOperator.NotIn => $"{col} IS NULL OR {col} NOT IN ({string.Join(", ", values)})",
            FilterOperator.Between when values.Count >= 2 => $"{col} BETWEEN {values[0]} AND {values[1]}",
            FilterOperator.Gte => $"{col} >= {values[0]}",
            FilterOperator.Lte => $"{col} <= {values[0]}",
            FilterOperator.Contains => $"CAST({col} AS VARCHAR) ILIKE {Literal(JsonValue.Create("%" + filter.Values[0]?.ToString() + "%"))}",
            _ => null,
        };
        if (condition is null) return $"篩選「{filter.Field}」的條件不完整，已略過。";

        try
        {
            await ExecAsync(conn, $"DELETE FROM {Q(f.Dataset)} WHERE NOT COALESCE(({condition}), false)", ct);
            return null;
        }
        catch (DbException ex)
        {
            return $"篩選「{filter.Field}」套用失敗：{ex.Message}";
        }
    }

    /// <summary>
    /// 篩選傳遞：「一」端資料表被篩選後，刪除「多」端中對應不到的列；反覆直到沒有新的資料表被影響（支援多層關聯）。
    /// </summary>
    private static async Task PropagateAsync(
        DuckDBConnection conn, IReadOnlyList<FusionRelationship> relationships, HashSet<string> filtered,
        Dictionary<string, HashSet<string>> columns, List<string> warnings, CancellationToken ct)
    {
        var queue = new Queue<string>(filtered);
        var visited = new HashSet<string>(filtered, StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var one = queue.Dequeue();
            foreach (var r in relationships.Where(r => string.Equals(r.OneDataset, one, StringComparison.OrdinalIgnoreCase)))
            {
                if (!columns.TryGetValue(r.ManyDataset, out var manyCols) || !manyCols.Contains(r.ManyColumn) ||
                    !columns.TryGetValue(r.OneDataset, out var oneCols) || !oneCols.Contains(r.OneColumn))
                    continue;
                try
                {
                    await ExecAsync(conn,
                        $"DELETE FROM {Q(r.ManyDataset)} WHERE {Q(r.ManyColumn)} IS NULL OR {Q(r.ManyColumn)} NOT IN (SELECT {Q(r.OneColumn)} FROM {Q(r.OneDataset)} WHERE {Q(r.OneColumn)} IS NOT NULL)",
                        ct);
                    if (visited.Add(r.ManyDataset)) queue.Enqueue(r.ManyDataset);
                }
                catch (DbException ex)
                {
                    warnings.Add($"篩選傳遞 {r.OneDataset} → {r.ManyDataset} 失敗：{ex.Message}");
                }
            }
        }
    }

    private static async Task<QueryResult> RunQueryAsync(DuckDBConnection conn, FusionQuery q, int maxRows, CancellationToken ct)
    {
        if (!SqlGuard.IsSingleSelect(q.Sql))
            return new QueryResult(q.Id, [], [], false, "SQL 只能是單一 SELECT / WITH 查詢。");

        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = SqlGuard.Normalize(q.Sql);
            foreach (var (name, value) in q.Parameters)
                cmd.Parameters.Add(new DuckDBParameter(name, value ?? DBNull.Value));

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var cols = Enumerable.Range(0, reader.FieldCount)
                .Select(i => new ColumnInfo(reader.GetName(i), SimplifyType(reader.GetFieldType(i))))
                .ToList();

            var rows = new List<JsonObject>();
            var truncated = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count >= maxRows) { truncated = true; break; }
                var row = new JsonObject();
                for (var i = 0; i < cols.Count; i++)
                    row[cols[i].Name] = reader.IsDBNull(i) ? null : CellValue(reader.GetValue(i));
                rows.Add(row);
            }
            return new QueryResult(q.Id, cols, rows, truncated, null);
        }
        catch (DbException ex)
        {
            return new QueryResult(q.Id, [], [], false, ex.Message);
        }
    }

    private static async Task ExecAsync(DuckDBConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string Q(string identifier) => FusionNaming.Quote(identifier);

    /// <summary>安全的 SQL 字面值（字串以 ' 跳脫；DuckDB 不使用反斜線跳脫）。</summary>
    internal static string Literal(JsonNode? v)
    {
        if (v is JsonValue jv)
        {
            switch (jv.GetValueKind())
            {
                case JsonValueKind.True: return "TRUE";
                case JsonValueKind.False: return "FALSE";
                case JsonValueKind.Number:
                    return jv.TryGetValue<long>(out var l)
                        ? l.ToString(CultureInfo.InvariantCulture)
                        : jv.GetValue<double>().ToString("R", CultureInfo.InvariantCulture);
            }
            if (jv.TryGetValue<string>(out var s)) return "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";
        }
        return "'" + (v?.ToJsonString() ?? "").Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static string SimplifyType(Type t)
    {
        if (t == typeof(string)) return "string";
        if (t == typeof(bool)) return "boolean";
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t.Name.Contains("Date", StringComparison.Ordinal)) return "date";
        if (t.IsPrimitive || t == typeof(decimal) || t == typeof(BigInteger) || t.Name.Contains("Int128", StringComparison.Ordinal)) return "number";
        return "string";
    }

    /// <summary>
    /// 表格儲存格的值。巢狀資料（DuckDB 的 LIST / STRUCT / MAP，例如沒選資料位置、整份回傳被當成一列）
    /// 轉成精簡的 JSON 文字顯示，而不是 .NET 的型別名稱（System.Collections.Generic.List`1[…]）。
    /// </summary>
    internal static JsonNode? CellValue(object value) =>
        value is string || value is not (System.Collections.IDictionary or System.Collections.IEnumerable)
            ? ToJson(value)
            : JsonValue.Create(ToJson(value)?.ToJsonString(CompactJson) ?? "");

    private static readonly System.Text.Json.JsonSerializerOptions CompactJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static JsonNode? ToJson(object? value) => value switch
    {
        null or DBNull => null,
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        System.Collections.IDictionary dict => new JsonObject(dict.Keys.Cast<object>()
            .Select(k => KeyValuePair.Create(Convert.ToString(k, CultureInfo.InvariantCulture) ?? "", ToJson(dict[k])))),
        System.Collections.IEnumerable list and not string => new JsonArray(list.Cast<object?>().Select(ToJson).ToArray()),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        short sh => JsonValue.Create(sh),
        byte by => JsonValue.Create(by),
        sbyte sb => JsonValue.Create(sb),
        ushort us => JsonValue.Create(us),
        uint ui => JsonValue.Create(ui),
        ulong ul => JsonValue.Create(ul),
        float f => float.IsFinite(f) ? JsonValue.Create(f) : null,
        double d => double.IsFinite(d) ? JsonValue.Create(d) : null,
        decimal m => JsonValue.Create((double)m),
        BigInteger bi => bi >= long.MinValue && bi <= long.MaxValue ? JsonValue.Create((long)bi) : JsonValue.Create((double)bi),
        DateTime dt => JsonValue.Create(dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
        DateOnly d0 => JsonValue.Create(d0.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        DateTimeOffset dto => JsonValue.Create(dto.ToString("o", CultureInfo.InvariantCulture)),
        TimeSpan ts => JsonValue.Create(ts.ToString()),
        Guid g => JsonValue.Create(g.ToString()),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };
}
