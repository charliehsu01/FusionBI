using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Mcp;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>把各種 MCP tool 回傳格式正規化成「列」：JSON 陣列、每列一個 content、{data:[...]}、CSV。</summary>
public static class RowParser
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
        var csv = TryParseCsv(t);
        return csv ?? [new JsonObject { ["value"] = text }];
    }

    public static List<JsonObject> ToRows(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return [];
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
        return JsonValue.Create(s);
    }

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
