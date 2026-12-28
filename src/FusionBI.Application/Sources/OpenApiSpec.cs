using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Sources;

namespace FusionBI.Application.Sources;

/// <summary>規格檔裡的一個查詢參數或路徑參數。</summary>
public sealed record OpenApiParam(
    string Name,
    /// <summary>path 或 query</summary>
    string In,
    bool Required,
    /// <summary>string / integer / number / boolean / array</summary>
    string Type,
    string? Format,
    JsonNode? Default,
    IReadOnlyList<string>? Enum,
    string? Description);

/// <summary>規格檔裡的一個 GET 端點。</summary>
public sealed record OpenApiEndpoint(
    string Path,
    string? OperationId,
    string SuggestedKey,
    string? Summary,
    string? Description,
    string? Tag,
    bool Deprecated,
    IReadOnlyList<OpenApiParam> Parameters,
    /// <summary>從回應結構知道的欄位（規格沒寫回應結構時是空的，要實際呼叫才知道）。</summary>
    IReadOnlyList<CatalogField> Fields,
    /// <summary>資料列在回應裡的位置（例如 /data/items）；回應本身就是陣列時是 null。</summary>
    string? ItemsPath);

public sealed record OpenApiSpecInfo(
    string Title,
    string? Version,
    /// <summary>"openapi 3.0.1"、"swagger 2.0"…</summary>
    string SpecVersion,
    /// <summary>規格裡寫的 API 伺服器網址（已換成完整網址）；沒寫時是 null。</summary>
    string? BaseUrl,
    IReadOnlyList<OpenApiEndpoint> Endpoints,
    /// <summary>不支援、略過的部分（例如 POST 端點、標頭參數）。</summary>
    IReadOnlyList<string> Warnings);

/// <summary>
/// 讀 OpenAPI 3.x / Swagger 2.0 規格（JSON）：只取 GET 端點，整理出參數、回應欄位與資料位置。
/// 不依賴外部套件；$ref 只支援同一份文件內（#/components/...、#/definitions/...）。
/// </summary>
public static partial class OpenApiSpec
{
    private const int MaxRefDepth = 12;

    public static OpenApiSpecInfo Parse(string json, Uri? specUrl = null)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            var head = json.TrimStart();
            if (head.StartsWith("<", StringComparison.Ordinal))
                throw new FormatException("規格網址回傳的是網頁（HTML），不是 JSON。請確認網址是規格檔本身（例如 /swagger/v1/swagger.json），不是 Swagger UI 頁面。");
            if (head.StartsWith("openapi:", StringComparison.OrdinalIgnoreCase) || head.StartsWith("swagger:", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("規格網址回傳的是 YAML。網址請改用 JSON 版的規格，或把 YAML 檔下載下來用「上傳規格檔」（會自動轉成 JSON）。");
            throw new FormatException($"規格檔不是有效的 JSON：{ex.Message}");
        }
        if (root is not JsonObject doc) throw new FormatException("規格檔不是 JSON 物件。");

        var isV2 = Str(doc["swagger"]) is { } sw && sw.StartsWith('2');
        var v3 = Str(doc["openapi"]);
        if (!isV2 && v3 is null) throw new FormatException("看不出是 OpenAPI 規格：檔案裡沒有 \"openapi\" 或 \"swagger\" 版本欄位。");
        var specVersion = isV2 ? "swagger " + Str(doc["swagger"]) : "openapi " + v3;
        var info = doc["info"] as JsonObject;
        var warnings = new List<string>();
        var baseUrl = isV2 ? BaseUrlV2(doc, specUrl) : BaseUrlV3(doc, specUrl);

        var endpoints = new List<OpenApiEndpoint>();
        var skipped = new Dictionary<string, int>();
        var keys = new HashSet<string>();
        if (doc["paths"] is JsonObject paths)
        {
            foreach (var (path, node) in paths)
            {
                if (Resolve(doc, node) is not JsonObject item) continue;
                foreach (var (method, _) in item)
                    if (method is "post" or "put" or "patch" or "delete") skipped[method.ToUpperInvariant()] = skipped.GetValueOrDefault(method.ToUpperInvariant()) + 1;
                if (Resolve(doc, item["get"]) is not JsonObject get) continue;

                var parameters = MergeParameters(doc, item["parameters"], get["parameters"], isV2, path, warnings);
                var (fields, itemsPath) = ResponseShape(doc, get, isV2);
                var opId = Str(get["operationId"]);
                var baseKey = OpenApiSourceValidator.SuggestKey(opId, path);
                var key = baseKey;
                for (var i = 2; !keys.Add(key); i++) key = $"{baseKey}_{i}";
                endpoints.Add(new OpenApiEndpoint(
                    path, opId, key, Str(get["summary"]), Str(get["description"]),
                    (get["tags"] as JsonArray)?.Select(Str).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
                    get["deprecated"]?.GetValueKind() == JsonValueKind.True,
                    parameters, fields, itemsPath));
            }
        }
        if (skipped.Count > 0)
            warnings.Add($"只開放讀取資料的 GET 端點，略過了 {string.Join("、", skipped.Select(kv => $"{kv.Value} 個 {kv.Key}"))}。");
        if (endpoints.Count == 0) warnings.Add("規格裡沒有 GET 端點。");

        return new OpenApiSpecInfo(Str(info?["title"]) ?? "REST API", Str(info?["version"]), specVersion, baseUrl, endpoints, warnings);
    }

    /// <summary>端點參數 → JSON Schema（給報表的「參數」表單與 AI 看）。</summary>
    public static JsonObject InputSchema(IEnumerable<OpenApiParam> parameters)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var p in parameters)
        {
            var schema = new JsonObject { ["type"] = p.Type == "array" ? "string" : p.Type };
            if (p.Format is not null) schema["format"] = p.Format;
            if (p.Description is not null) schema["description"] = p.Description;
            if (p.Default is not null) schema["default"] = p.Default.DeepClone();
            if (p.Enum is { Count: > 0 }) schema["enum"] = new JsonArray(p.Enum.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray());
            props[p.Name] = schema;
            if (p.Required) required.Add(p.Name);
        }
        var o = new JsonObject { ["type"] = "object", ["properties"] = props };
        if (required.Count > 0) o["required"] = required;
        return o;
    }

    // ───────────────────────── 伺服器網址 ─────────────────────────

    private static string? BaseUrlV3(JsonObject doc, Uri? specUrl)
    {
        if (doc["servers"] is not JsonArray servers || servers.FirstOrDefault() is not JsonObject first || Str(first["url"]) is not { } raw) return Origin(specUrl);
        // 伺服器變數：{env} → 預設值
        var url = VarPattern().Replace(raw, m => Str((first["variables"] as JsonObject)?[m.Groups[1].Value]?["default"]) ?? m.Value);
        return Absolute(url, specUrl);
    }

    private static string? BaseUrlV2(JsonObject doc, Uri? specUrl)
    {
        var host = Str(doc["host"]);
        var basePath = Str(doc["basePath"]) ?? "";
        var scheme = (doc["schemes"] as JsonArray)?.Select(Str).FirstOrDefault(s => s is "https" or "http") ?? specUrl?.Scheme ?? "https";
        if (host is null) return specUrl is null ? null : Absolute(basePath.Length > 0 ? basePath : "/", specUrl);
        return $"{scheme}://{host}{basePath}".TrimEnd('/');
    }

    private static string? Origin(Uri? specUrl) => specUrl is null ? null : specUrl.GetLeftPart(UriPartial.Authority);

    private static string? Absolute(string url, Uri? specUrl)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && (abs.Scheme is "http" or "https")) return abs.ToString().TrimEnd('/');
        if (specUrl is null) return null; // 相對路徑但不知道規格網址：由管理員填 API 伺服器網址
        return new Uri(specUrl, url).ToString().TrimEnd('/');
    }

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex VarPattern();

    // ───────────────────────── 參數 ─────────────────────────

    private static List<OpenApiParam> MergeParameters(JsonObject doc, JsonNode? pathLevel, JsonNode? opLevel, bool isV2, string path, List<string> warnings)
    {
        var byKey = new Dictionary<string, OpenApiParam>();
        foreach (var list in new[] { pathLevel, opLevel })
        {
            if (list is not JsonArray arr) continue;
            foreach (var raw in arr)
            {
                if (Resolve(doc, raw) is not JsonObject p || Str(p["name"]) is not { } name) continue;
                var where = Str(p["in"]);
                if (where is "header" or "cookie")
                {
                    if (p["required"]?.GetValueKind() == JsonValueKind.True)
                        warnings.Add($"{path}：必填的 {where} 參數「{name}」不支援（驗證用的標頭請在「驗證方式」設定）。");
                    continue;
                }
                if (where is not ("path" or "query")) continue; // body / formData：GET 不會用
                var schema = isV2 ? p : Resolve(doc, p["schema"]) as JsonObject ?? new JsonObject();
                var type = Str(schema["type"]) ?? "string";
                var en = (schema["enum"] ?? (schema["items"] as JsonObject)?["enum"]) as JsonArray;
                byKey[where + ":" + name] = new OpenApiParam(
                    name, where,
                    where == "path" || p["required"]?.GetValueKind() == JsonValueKind.True,
                    type is "integer" or "number" or "boolean" or "array" ? type : "string",
                    Str(schema["format"]),
                    schema["default"]?.DeepClone(),
                    en?.Select(e => e?.ToString() ?? "").Where(e => e.Length > 0).ToList(),
                    Str(p["description"]) ?? Str(schema["description"]));
            }
        }
        // 路徑上的 {參數} 規格沒寫：補成必填文字參數
        foreach (Match m in VarPattern().Matches(path))
            byKey.TryAdd("path:" + m.Groups[1].Value, new OpenApiParam(m.Groups[1].Value, "path", true, "string", null, null, null, null));
        return byKey.Values.OrderBy(p => p.In == "path" ? 0 : 1).ToList();
    }

    // ───────────────────────── 回應結構 ─────────────────────────

    private static readonly string[] ItemsProps = ["data", "items", "results", "records", "rows", "value", "list", "content", "entries"];

    private static (IReadOnlyList<CatalogField> Fields, string? ItemsPath) ResponseShape(JsonObject doc, JsonObject get, bool isV2)
    {
        if (Resolve(doc, get["responses"]) is not JsonObject responses) return ([], null);
        var ok = responses.FirstOrDefault(kv => kv.Key == "200").Value
                 ?? responses.FirstOrDefault(kv => kv.Key.StartsWith('2')).Value
                 ?? responses.FirstOrDefault(kv => kv.Key == "default").Value;
        if (Resolve(doc, ok) is not JsonObject response) return ([], null);
        JsonNode? schema;
        if (isV2) schema = response["schema"];
        else
        {
            var content = response["content"] as JsonObject;
            schema = content?.FirstOrDefault(kv => kv.Key.Contains("json", StringComparison.OrdinalIgnoreCase)).Value?["schema"]
                     ?? content?.FirstOrDefault().Value?["schema"];
        }
        var s = Flatten(doc, schema, 0);
        if (s is null) return ([], null);

        // 回應本身是陣列 → 每個元素是一列
        if (Str(s["type"]) == "array" || s["items"] is not null)
            return (FieldsOf(doc, Flatten(doc, s["items"], 0)), null);

        // 物件：找包著資料列的陣列（data / items / results…），最多往下兩層
        if (s["properties"] is JsonObject props)
        {
            foreach (var (pointer, inner) in Candidates(doc, props, "", 0))
                return (FieldsOf(doc, Flatten(doc, inner["items"], 0)), pointer);
            return (FieldsOf(doc, s), null); // 單一物件當成一列
        }
        return ([], null);
    }

    private static IEnumerable<(string Pointer, JsonObject Schema)> Candidates(JsonObject doc, JsonObject props, string prefix, int depth)
    {
        var arrays = props
            .Select(kv => (Name: kv.Key, Schema: Flatten(doc, kv.Value, 0)))
            .Where(x => x.Schema is not null && (Str(x.Schema["type"]) == "array" || x.Schema["items"] is not null))
            .OrderBy(x => Array.IndexOf(ItemsProps, x.Name.ToLowerInvariant()) is var i && i >= 0 ? i : 99)
            .ToList();
        foreach (var a in arrays) yield return (prefix + "/" + a.Name, a.Schema!);
        if (depth >= 1) yield break;
        foreach (var (name, node) in props)
        {
            var child = Flatten(doc, node, 0);
            if (child?["properties"] is JsonObject cp && ItemsProps.Contains(name.ToLowerInvariant()))
                foreach (var c in Candidates(doc, cp, prefix + "/" + name, depth + 1)) yield return c;
        }
    }

    private static IReadOnlyList<CatalogField> FieldsOf(JsonObject doc, JsonObject? schema)
    {
        if (schema?["properties"] is not JsonObject props) return [];
        var list = new List<CatalogField>();
        foreach (var (name, node) in props)
        {
            var p = Flatten(doc, node, 0) ?? new JsonObject();
            var type = Str(p["type"]);
            var format = Str(p["format"]);
            var mapped = type switch
            {
                "integer" or "number" => "number",
                "boolean" => "boolean",
                "array" or "object" => "json",
                _ when format is "date" => "date",
                _ when format is "date-time" => "datetime",
                _ when p["properties"] is not null => "json",
                _ => "string",
            };
            list.Add(new CatalogField(name, mapped, Str(p["description"]) ?? Str(p["title"])));
        }
        return list;
    }

    /// <summary>解開 $ref 與 allOf（合併 properties），回傳可以直接讀的 schema。</summary>
    private static JsonObject? Flatten(JsonObject doc, JsonNode? node, int depth)
    {
        if (depth > MaxRefDepth || Resolve(doc, node) is not JsonObject s) return null;
        if (s["allOf"] is not JsonArray all) return s;
        var merged = new JsonObject();
        var props = new JsonObject();
        foreach (var part in all)
        {
            var p = Flatten(doc, part, depth + 1);
            if (p is null) continue;
            foreach (var (k, v) in p)
            {
                if (k == "properties" && v is JsonObject po) foreach (var (pk, pv) in po) props[pk] = pv?.DeepClone();
                else if (k != "allOf") merged[k] = v?.DeepClone();
            }
        }
        if (s["properties"] is JsonObject own) foreach (var (pk, pv) in own) props[pk] = pv?.DeepClone();
        if (props.Count > 0) merged["properties"] = props;
        return merged;
    }

    /// <summary>$ref：只支援同一份文件內的 #/...。</summary>
    private static JsonNode? Resolve(JsonObject doc, JsonNode? node, int depth = 0)
    {
        while (node is JsonObject o && Str(o["$ref"]) is { } r && depth++ < MaxRefDepth)
        {
            if (!r.StartsWith("#/", StringComparison.Ordinal)) return null;
            JsonNode? cur = doc;
            foreach (var seg in r[2..].Split('/'))
                cur = (cur as JsonObject)?[seg.Replace("~1", "/").Replace("~0", "~")];
            node = cur;
        }
        return node;
    }

    private static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
