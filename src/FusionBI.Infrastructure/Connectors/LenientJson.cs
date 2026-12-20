using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// 把「看起來像 JSON、但不是標準 JSON」的 tool 回傳轉成 JSON。常見於 Python 寫的 MCP：
///   1. 直接回傳 str(dict)：單引號、True / False / None、tuple、Decimal('1.5')
///   2. 跳脫字元沒解開：{\"data\": …}、字面上的 \n
///   3. 每行一筆的 JSON Lines
///   4. 結尾多逗號、註解
/// 轉不出來回傳 null（交給呼叫端當純文字處理）。
/// </summary>
public static class LenientJson
{
    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static JsonNode? TryParse(string text)
    {
        var t = text.Trim();
        if (t.Length < 2) return null;

        // 2. 跳脫字元沒解開：{\"data\":[…]}
        if (t[0] is '{' or '[' && t.Contains("\\\"", StringComparison.Ordinal) && !HasBareQuote(t))
        {
            var unescaped = Strict(Unescape(t)) ?? Python(Unescape(t));
            if (unescaped is not null) return unescaped;
        }

        if (t[0] is '{' or '[' or '(')
        {
            if (Strict(t) is { } loose) return loose;   // 4. 結尾逗號 / 註解
            if (Python(t) is { } py) return py;         // 1. Python 字面值
        }

        // 3. JSON Lines：每一行都是一個物件
        var lines = t.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > 1 && lines.All(l => l.StartsWith('{') && l.EndsWith('}')))
        {
            var items = lines.Select(l => Strict(l) ?? Python(l)).ToList();
            if (items.All(i => i is JsonObject)) return new JsonArray(items.ToArray());
        }
        return null;
    }

    private static JsonNode? Strict(string t)
    {
        try { return JsonNode.Parse(t, documentOptions: Loose); }
        catch (JsonException) { return null; }
    }

    /// <summary>雙引號全部都有反斜線（整段是被跳脫過的 JSON）。</summary>
    private static bool HasBareQuote(string t)
    {
        for (var i = 0; i < t.Length; i++)
            if (t[i] == '"' && (i == 0 || t[i - 1] != '\\')) return true;
        return false;
    }

    private static string Unescape(string t) =>
        t.Replace("\\\\", "\u0001", StringComparison.Ordinal)
         .Replace("\\\"", "\"", StringComparison.Ordinal)
         .Replace("\\n", "\n", StringComparison.Ordinal)
         .Replace("\\r", "\r", StringComparison.Ordinal)
         .Replace("\\t", "\t", StringComparison.Ordinal)
         .Replace("\u0001", "\\\\", StringComparison.Ordinal);

    /// <summary>Python 字面值（repr）→ JSON。逐字轉換，不認得的寫法就放棄。</summary>
    internal static JsonNode? Python(string t)
    {
        var sb = new StringBuilder(t.Length + 16);
        var i = 0;
        while (i < t.Length)
        {
            var c = t[i];
            if (c is '\'' or '"')
            {
                if (!ReadString(t, ref i, out var value)) return null;
                sb.Append(JsonSerializer.Serialize(value));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < t.Length && (char.IsLetterOrDigit(t[i]) || t[i] is '_' or '.')) i++;
                var word = t[start..i];
                switch (word)
                {
                    case "True": sb.Append("true"); continue;
                    case "False": sb.Append("false"); continue;
                    case "None" or "nan" or "NaN" or "inf" or "Infinity": sb.Append("null"); continue;
                    case "Decimal" or "decimal.Decimal" when i < t.Length && t[i] == '(':
                        // Decimal('12.5') → 12.5
                        i++;
                        while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
                        if (i >= t.Length || t[i] is not ('\'' or '"') || !ReadString(t, ref i, out var num)) return null;
                        while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
                        if (i >= t.Length || t[i] != ')') return null;
                        i++;
                        if (!decimal.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
                        sb.Append(d.ToString(CultureInfo.InvariantCulture));
                        continue;
                    default:
                        return null; // 其他物件（datetime(…) 等）不猜
                }
            }
            sb.Append(c switch { '(' => '[', ')' => ']', _ => c });
            i++;
        }
        return Strict(sb.ToString());
    }

    /// <summary>讀一個 Python 字串（單引號或雙引號，含跳脫字元），i 停在結尾引號之後。</summary>
    private static bool ReadString(string t, ref int i, out string value)
    {
        var quote = t[i++];
        var sb = new StringBuilder();
        while (i < t.Length)
        {
            var c = t[i++];
            if (c == quote) { value = sb.ToString(); return true; }
            if (c != '\\' || i >= t.Length) { sb.Append(c); continue; }
            var e = t[i++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'u' when i + 4 <= t.Length && int.TryParse(t.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                    sb.Append((char)code); i += 4; break;
                case 'x' when i + 2 <= t.Length && int.TryParse(t.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex):
                    sb.Append((char)hex); i += 2; break;
                default: sb.Append(e); break; // \' \" \\ 等
            }
        }
        value = "";
        return false;
    }
}
