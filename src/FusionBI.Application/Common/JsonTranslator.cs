using System.Text.Json.Nodes;

namespace FusionBI.Application.Common;

/// <summary>在 JSON 裡找訊息類欄位，用 <see cref="Localizer"/> 翻譯。</summary>
public static class JsonTranslator
{
    private static readonly HashSet<string> MessageKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "error", "errors", "message", "detail", "warning", "warnings", "hint", "reason", "problems", "conflicts", "issues",
    };
    private static readonly HashSet<string> LayoutKeys = new(StringComparer.OrdinalIgnoreCase) { "name", "description", "bestFor", "purpose" };
    /// <summary>資料本身：裡面的欄位名稱可能剛好叫 message，不要碰。</summary>
    private static readonly HashSet<string> DataKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "rows", "data", "sample", "samples", "sampleRows", "preview", "values", "records", "html", "sql", "defaultArgs", "inputSchema",
    };

    public static bool Translate(JsonNode node, string language, bool problem = false, bool layouts = false)
    {
        var changed = false;
        if (problem && node is JsonObject top && top["title"] is JsonValue tv && tv.TryGetValue<string>(out var title))
        {
            var t = Localizer.Translate(title, language);
            if (t != title) { top["title"] = t; changed = true; }
        }
        Walk(node, language, layouts, ref changed);
        return changed;
    }

    private static void Walk(JsonNode? node, string language, bool layouts, ref bool changed)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    if (MessageKeys.Contains(key) || (layouts && LayoutKeys.Contains(key)))
                        TranslateValue(obj, key, child, language, ref changed);
                    else if (!DataKeys.Contains(key))
                        Walk(child, language, layouts, ref changed);
                }
                break;
            case JsonArray arr:
                foreach (var item in arr) Walk(item, language, layouts, ref changed);
                break;
        }
    }

    private static void TranslateValue(JsonObject parent, string key, JsonNode? value, string language, ref bool changed)
    {
        switch (value)
        {
            case JsonValue v when v.TryGetValue<string>(out var s):
                var t = Localizer.Translate(s, language);
                if (t != s) { parent[key] = t; changed = true; }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue av && av.TryGetValue<string>(out var a))
                    {
                        var ta = Localizer.Translate(a, language);
                        if (ta != a) { arr[i] = ta; changed = true; }
                    }
                    else Walk(arr[i], language, false, ref changed);
                }
                break;
            case JsonObject obj:
                // 例如 errors: { "field": ["…"] }（驗證錯誤）
                foreach (var k in obj.Select(p => p.Key).ToList()) TranslateValue(obj, k, obj[k], language, ref changed);
                break;
        }
    }
}
