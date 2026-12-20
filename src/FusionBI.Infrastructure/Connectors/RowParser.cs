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
        List<JsonObject>? fromStructured = null;
        if (result["structuredContent"] is JsonNode structured)
        {
            ThrowIfPayloadError(structured);
            fromStructured = ToRows(structured);
            if (fromStructured.Count > 1) return fromStructured;
        }

        var all = new List<JsonObject>();
        foreach (var text in McpClient.TextContents(result)) all.AddRange(ParseText(text));
        // structuredContent 只有一列（常見是把結果包成字串）而文字內容拆得出更多列時，用文字內容
        if (fromStructured is { Count: > 0 } && all.Count <= fromStructured.Count) return fromStructured;
        return all;
    }

    /// <summary>
    /// 有些 MCP 伺服器把錯誤放在回傳內容裡：{"isError": true, "error": "..."}。
    /// 不擋下來的話，錯誤訊息會被當成一列資料，看起來像「資料怪怪的」。
    /// </summary>
    internal static void ThrowIfPayloadError(JsonNode? node)
    {
        if (node is not JsonObject o || o["isError"] is not JsonValue flag || !flag.TryGetValue<bool>(out var isError) || !isError) return;
        var message = new[] { "error", "message", "detail", "errorMessage" }
            .Select(k => o[k] is JsonValue v && v.TryGetValue<string>(out var m) ? m : o[k] is JsonObject eo ? eo["message"]?.ToString() ?? eo.ToJsonString() : null)
            .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));
        throw new InvalidOperationException("MCP 工具回報錯誤：" + (message ?? FusionBI.Application.Common.FusionJson.Truncate(o.ToJsonString(), 300)));
    }

    public static IEnumerable<JsonObject> ParseText(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || t is "null" or "[]" or "{}") return [];
        if (ParseJsonString(t) is { } parsed)
        {
            ThrowIfPayloadError(parsed);
            return ToRows(parsed);
        }
        // 整段 CSV 被包成 JSON 字串（例如舊版 Tableau get-view-data）
        if (t[0] == '"' && t[^1] == '"')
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
                return Unwrap(obj, 0) ?? [(JsonObject)obj.DeepClone()];
            default:
                return [new JsonObject { ["value"] = node.DeepClone() }];
        }
    }

    // ───────────────────────── 資料位置（JSON Pointer） ─────────────────────────

    /// <summary>tool 回傳的「內容本體」：有 structuredContent 用它，否則把文字內容解析成 JSON（多段文字變成陣列）。</summary>
    public static JsonNode? Payload(JsonObject result)
    {
        if (result["structuredContent"] is JsonNode structured) return structured.DeepClone();
        var texts = McpClient.TextContents(result).ToList();
        JsonNode? One(string t) => ParseJsonString(t) ?? (JsonNode?)JsonValue.Create(t);
        return texts.Count switch
        {
            0 => null,
            1 => One(texts[0]),
            _ => new JsonArray(texts.Select(One).ToArray()),
        };
    }

    /// <summary>原始回傳的文字（截斷到 maxChars），給「資料位置」選擇器的「原始內容」用。</summary>
    public static string Raw(JsonObject result, int maxChars = 8000)
    {
        var text = result["structuredContent"] is JsonNode structured
            ? structured.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            : string.Join("\n\n", McpClient.TextContents(result));
        return text.Length <= maxChars ? text : text[..maxChars] + $"\n…（共 {text.Length:N0} 字，只顯示前 {maxChars:N0} 字）";
    }

    /// <summary>依資料位置取出那一段再轉成列；路徑上遇到 JSON 文字會自動解開。</summary>
    public static List<JsonObject> FromPath(JsonNode? payload, string path)
    {
        ThrowIfPayloadError(payload is JsonValue ? ParseJsonString(payload.ToString()) : payload);
        var node = Select(payload, path);
        return node switch
        {
            JsonArray arr => ToRows(arr),
            JsonObject obj => ToRows(obj),
            JsonValue v when v.TryGetValue<string>(out var str) => ParseText(str).ToList(),
            null => [],
            _ => [new JsonObject { ["value"] = node.DeepClone() }],
        };
    }

    public static IReadOnlyList<string> Segments(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Replace("~1", "/").Replace("~0", "~")).ToList();

    private static string Escape(string key) => key.Replace("~", "~0").Replace("/", "~1");

    /// <summary>JSON Pointer 取值（/data/data、/items/0）。找不到時說明這一層有哪些可以選。</summary>
    public static JsonNode? Select(JsonNode? root, string path)
    {
        var node = root;
        var walked = "";
        foreach (var seg in Segments(path))
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var str) && ParseJsonString(str) is { } parsed) node = parsed;
            node = node switch
            {
                JsonObject o when o.ContainsKey(seg) => o[seg],
                JsonObject o => throw new KeyNotFoundException(
                    $"資料位置「{path}」找不到：{(walked.Length == 0 ? "最外層" : walked)} 沒有「{seg}」，只有：{string.Join("、", o.Select(kv => kv.Key).Take(20))}。工具的回傳格式可能改了，請重新選擇資料位置。"),
                JsonArray a when int.TryParse(seg, out var i) && i >= 0 && i < a.Count => a[i],
                JsonArray a => throw new KeyNotFoundException($"資料位置「{path}」找不到：{walked} 是 {a.Count} 筆的清單，沒有第 {seg} 筆。"),
                _ => throw new KeyNotFoundException($"資料位置「{path}」找不到：{(walked.Length == 0 ? "最外層" : walked)} 是單一值，不能再往下。"),
            };
            walked += "/" + Escape(seg);
        }
        if (node is JsonValue last && last.TryGetValue<string>(out var s2) && ParseJsonString(s2) is { } p2) node = p2;
        return node;
    }

    /// <summary>「自動」會拿哪一段（和 ToRows 的拆法一致）；整份當成一列時回傳 null。</summary>
    public static string? AutoPath(JsonNode? payload)
    {
        var node = payload is JsonValue v && v.TryGetValue<string>(out var s) ? ParseJsonString(s) : payload;
        return node switch
        {
            JsonArray => "",
            JsonObject o => AutoPathOf(o, "", 0),
            _ => null,
        };
    }

    private static string? AutoPathOf(JsonObject obj, string prefix, int depth)
    {
        if (depth > 6) return null;
        var keys = WrapperKeys.Where(obj.ContainsKey).ToList();
        if (keys.Count == 0 && obj.Count == 1) keys.Add(obj.First().Key);
        foreach (var key in keys)
        {
            var path = prefix + "/" + Escape(key);
            switch (obj[key])
            {
                case JsonArray:
                    return path;
                case JsonObject inner when AutoPathOf(inner, path, depth + 1) is { } p:
                    return p;
                case JsonValue v when v.TryGetValue<string>(out var s) && ParseJsonString(s) is { } parsed:
                    if (parsed is JsonArray) return path;
                    if (parsed is JsonObject po) return AutoPathOf(po, path, depth + 1) ?? path;
                    break;
            }
        }
        return null;
    }

    /// <summary>把內容整理成可以像資料夾一樣瀏覽的樹（清單只展開第一筆當作「每一筆的結構」）。</summary>
    public static DataShapeNode Shape(JsonNode? node, string path = "", string name = "回傳內容", int depth = 0)
    {
        var fromString = false;
        if (node is JsonValue v0 && v0.TryGetValue<string>(out var s0) && ParseJsonString(s0) is { } parsed)
        {
            node = parsed;
            fromString = true;
        }
        if (depth > 8) return new DataShapeNode(path, name, "value", null, "（太深，未展開）", fromString, []);
        switch (node)
        {
            case JsonObject o:
                return new DataShapeNode(path, name, "object", o.Count, null, fromString,
                    o.Take(200).Select(kv => Shape(kv.Value, path + "/" + Escape(kv.Key), kv.Key, depth + 1)).ToList());
            case JsonArray a:
                var children = a.Count > 0 && (a[0] is JsonObject or JsonArray || (a[0] is JsonValue fv && fv.TryGetValue<string>(out var fs) && ParseJsonString(fs) is not null))
                    ? new List<DataShapeNode> { Shape(a[0], path + "/0", "第 1 筆", depth + 1) }
                    : [];
                var preview = a.Count > 0 && children.Count == 0 ? FusionBI.Application.Common.FusionJson.Truncate(string.Join("、", a.Take(5).Select(x => x?.ToString())), 80) : null;
                return new DataShapeNode(path, name, "array", a.Count, preview, fromString, children);
            case null:
                return new DataShapeNode(path, name, "value", null, "null", fromString, []);
            default:
                return new DataShapeNode(path, name, "value", null, FusionBI.Application.Common.FusionJson.Truncate(node.ToString(), 80), fromString, []);
        }
    }

    /// <summary>
    /// 一層一層拆開包裝：{data:[...]}、{data:{data:[...]}}、{result:"{\"data\":[...]}"}（JSON 被轉成字串）、
    /// 只有一個欄位且值是 JSON 字串的物件。拆不出列就回傳 null（整個物件當成一列）。
    /// </summary>
    private static List<JsonObject>? Unwrap(JsonObject obj, int depth)
    {
        if (depth > 6) return null;
        // 先找常見的包裝欄位；只有一個欄位的物件（例如 FastMCP 的 {"result": ...}）也當成包裝
        var keys = WrapperKeys.Where(obj.ContainsKey).ToList();
        if (keys.Count == 0 && obj.Count == 1) keys.Add(obj.First().Key);
        foreach (var key in keys)
        {
            switch (obj[key])
            {
                case JsonArray inner:
                    return ToRows(inner);
                case JsonObject innerObj when Unwrap(innerObj, depth + 1) is { } rows:
                    return rows;
                case JsonValue v when v.TryGetValue<string>(out var s) && ParseJsonString(s) is { } parsed:
                    ThrowIfPayloadError(parsed);
                    if (parsed is JsonArray arr) return ToRows(arr);
                    if (parsed is JsonObject po) return Unwrap(po, depth + 1) ?? [(JsonObject)po.DeepClone()];
                    break;
            }
        }
        return null;
    }

    /// <summary>值是 JSON 文字（{...} 或 [...]）就解析，否則 null。</summary>
    /// <summary>
    /// 文字內容如果其實是 JSON，就解析出來。也處理 MCP 常見的幾種包法：
    /// 被再編碼一次的 JSON 字串（"{\"data\":…}"）、markdown 程式碼區塊（```json … ```）、
    /// 前面帶說明文字（Result: {…}）。不是 JSON 時回傳 null。
    /// </summary>
    internal static JsonNode? ParseJsonString(string s, int depth = 0)
    {
        var t = s.Trim();
        if (t.Length < 2 || depth > 3) return null;
        if (t[0] == '"' && t[^1] == '"')
        {
            try
            {
                return JsonNode.Parse(t) is JsonValue v && v.TryGetValue<string>(out var inner) ? ParseJsonString(inner, depth + 1) : null;
            }
            catch (JsonException) { return null; }
        }
        if ((t[0] == '{' && t[^1] == '}') || (t[0] == '[' && t[^1] == ']'))
        {
            try { return JsonNode.Parse(t); }
            catch (JsonException) { /* 可能是前後夾雜文字，往下找 */ }
        }
        // markdown 程式碼區塊：拿掉 ```json / ``` 再試
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var body = t[(t.IndexOf('\n') is var nl and >= 0 ? nl + 1 : 3)..];
            var end = body.LastIndexOf("```", StringComparison.Ordinal);
            if (end >= 0) body = body[..end];
            if (ParseJsonString(body, depth + 1) is { } fenced) return fenced;
        }
        // 不是標準 JSON：Python 的 str(dict)、沒解開的 \"、JSON Lines、結尾逗號…
        return EmbeddedJson(t) ?? LenientJson.TryParse(t);
    }

    /// <summary>從一段文字裡取出主要的 JSON（至少占整段的一半，避免把「共 [3] 筆」這種文字誤當資料）。</summary>
    private static JsonNode? EmbeddedJson(string t)
    {
        var start = t.IndexOfAny(['{', '[']);
        for (var tries = 0; start >= 0 && tries < 5; tries++, start = t.IndexOfAny(['{', '['], start + 1))
        {
            if ((t.Length - start) * 2 < t.Length) return null;
            var bytes = System.Text.Encoding.UTF8.GetBytes(t[start..]);
            try
            {
                var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!reader.Read() || !reader.TrySkip()) continue;
                var len = (int)reader.BytesConsumed;
                var json = System.Text.Encoding.UTF8.GetString(bytes, 0, len);
                if (json.Length * 2 < t.Length) continue;
                return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (JsonException) { /* 試下一個 { 或 [ */ }
        }
        return null;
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
