using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Mcp;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>把各種 MCP tool 回傳格式正規化成「列」：JSON 陣列、每列一個 content、{data:[...]}、CSV。</summary>
public static partial class RowParser
{
    private static readonly string[] WrapperKeys = ["data", "rows", "result", "results", "items", "records", "datasources"];

    public static List<JsonObject> FromToolResult(JsonObject result)
    {
        if (result["structuredContent"] is JsonNode structured)
        {
            var rows = ToRows(structured);
            if (rows.Count > 0) return rows;
        }

        var all = new List<JsonObject>();
        foreach (var text in McpClient.TextContents(result)) all.AddRange(ParseText(text));
        return all;
    }

    public static IEnumerable<JsonObject> ParseText(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || t is "null" or "[]" or "{}") return [];
        if (t[0] is '[' or '{')
        {
            try { return ToRows(JsonNode.Parse(t)); }
            catch (JsonException) { /* 落到 CSV / 純文字 */ }
        }
        // 整段 CSV 被包成 JSON 字串（例如舊版 Tableau get-view-data）
        if (t[0] == '"')
        {
            try
            {
                if (JsonNode.Parse(t) is JsonValue v && v.TryGetValue<string>(out var inner) && inner.Trim() != t) return ParseText(inner);
            }
            catch (JsonException) { /* 不是 JSON 字串 */ }
        }
        var csv = TryParseCsv(t);
        return csv ?? [new JsonObject { ["value"] = text }];
    }

    public static List<JsonObject> ToRows(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return [];
            case JsonArray arr when arr.Count > 0 && arr.All(n => n is JsonObject o && o["rows"] is JsonArray && (o.ContainsKey("sheetName") || o.ContainsKey("columns"))):
                return FromSheets(arr.OfType<JsonObject>().ToList());
            case JsonArray arr:
                return arr.Select(n => n is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject { ["value"] = n?.DeepClone() }).ToList();
            case JsonObject obj:
                foreach (var key in WrapperKeys)
                {
                    if (obj[key] is JsonArray inner) return ToRows(inner);
                    if (obj[key] is JsonObject innerObj && WrapperKeys.Any(k => innerObj[k] is JsonArray)) return ToRows(innerObj);
                    if (obj[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith('['))
                        return ToRows(JsonNode.Parse(s));
                }
                return [(JsonObject)obj.DeepClone()];
            default:
                return [new JsonObject { ["value"] = node.DeepClone() }];
        }
    }

    /// <summary>
    /// Tableau get-view-data（REST API 3.30+）：[{ sheetName, columns, rows, sheetStatus }]。
    /// columns 可能是名稱或 { name }，rows 可能是陣列或物件；多個工作表時加上 sheet 欄位區分。
    /// </summary>
    private static List<JsonObject> FromSheets(List<JsonObject> sheets)
    {
        // 工作表有錯誤（sheetStatus = ERROR）：全部失敗時回報錯誤，部分失敗就略過那幾張
        var failed = sheets.Where(s => s["sheetStatus"]?.ToString() == "ERROR").ToList();
        if (failed.Count > 0 && failed.Count == sheets.Count)
            throw new McpException("Tableau 無法取得這個檢視的資料：" + string.Join("；", failed.Select(s =>
                $"{s["sheetName"]}：{(string.IsNullOrWhiteSpace(s["errorDetail"]?.ToString()) ? "工作表無法產生" : s["errorDetail"])}")));
        sheets = sheets.Except(failed).ToList();
        var result = new List<JsonObject>();
        foreach (var sheet in sheets)
        {
            var cols = (sheet["columns"] as JsonArray ?? [])
                .Select(c => c is JsonObject co ? co["name"]?.ToString() ?? co["fieldCaption"]?.ToString() : c?.ToString())
                .Select((n, i) => string.IsNullOrEmpty(n) ? $"col{i + 1}" : n!)
                .ToList();
            foreach (var r in (sheet["rows"] as JsonArray ?? []))
            {
                JsonObject row;
                if (r is JsonObject ro) row = (JsonObject)ro.DeepClone();
                else
                {
                    row = new JsonObject();
                    var cells = r as JsonArray ?? [];
                    for (var i = 0; i < cols.Count; i++)
                        row[cols[i]] = i < cells.Count ? (cells[i] is JsonValue cv && cv.TryGetValue<string>(out var str) ? Scalar(str) : cells[i]?.DeepClone()) : null;
                }
                if (sheets.Count > 1) row["sheet"] = sheet["sheetName"]?.ToString();
                result.Add(row);
            }
        }
        return result;
    }

    /// <summary>簡易 CSV 解析（Tableau get-view-data 等回傳 CSV）。</summary>
    public static List<JsonObject>? TryParseCsv(string text)
    {
        var lines = SplitRecords(text);
        if (lines.Count < 2 || lines[0].Count < 2) return null;
        var header = lines[0];
        if (lines.Skip(1).Any(l => l.Count != header.Count)) return null;

        return lines.Skip(1).Select(cells =>
        {
            var row = new JsonObject();
            for (var i = 0; i < header.Count; i++) row[header[i]] = Scalar(cells[i]);
            return row;
        }).ToList();
    }

    private static JsonNode? Scalar(string s)
    {
        if (s.Length == 0) return null;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
        return FormattedNumber(s) is double f ? JsonValue.Create(f) : JsonValue.Create(s);
    }

    /// <summary>
    /// 報表工具匯出的「已格式化」數字：1,234、$1,234.5、(1,234)、-12.5%、NT$ 300。
    /// 千分位必須是正確的三位一組，避免把「1,2」這類文字誤判成數字。
    /// </summary>
    internal static double? FormattedNumber(string s)
    {
        var m = FormattedNumberRegex().Match(s.Trim());
        if (!m.Success) return null;
        var digits = m.Groups["num"].Value.Replace(",", "", StringComparison.Ordinal);
        if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        if (m.Groups["pct"].Success) v /= 100;
        if (m.Groups["neg"].Success || m.Groups["paren"].Success) v = -v;
        return v;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<paren>\()?(?<neg>-)?\s*(?:NT\$|US\$|[$€£¥])?\s*(?<num>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?<pct>%)?\)?$")]
    private static partial System.Text.RegularExpressions.Regex FormattedNumberRegex();

    private static List<List<string>> SplitRecords(string text)
    {
        var records = new List<List<string>>();
        var row = new List<string>();
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) records.Add(row);
                row = [];
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Count > 1 || row[0].Length > 0) records.Add(row);
        return records;
    }

    public static List<CatalogField> InferFields(IEnumerable<JsonObject> rows)
    {
        var fields = new List<CatalogField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Take(100))
        {
            foreach (var (key, value) in row)
            {
                if (value is null || !seen.Add(key)) continue;
                fields.Add(new CatalogField(key, GuessType(value), null));
            }
        }
        return fields;
    }

    public static string GuessType(JsonNode? v)
    {
        if (v is JsonValue jv)
        {
            if (jv.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return "boolean";
            if (jv.GetValueKind() == JsonValueKind.Number) return jv.TryGetValue<long>(out _) ? "integer" : "number";
            if (jv.TryGetValue<string>(out var s))
            {
                if (s.Length is 10 && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "date";
                if (s.Length >= 16 && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)) return "timestamp";
                return "string";
            }
        }
        return v is JsonArray ? "array" : "object";
    }
}
