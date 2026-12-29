using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FusionBI.Application.Common;

/// <summary>
/// 後端訊息翻譯：原文（繁體中文）→ 簡體中文 / 英文，字典在 Localization/messages.json（內嵌資源）。
/// 程式裡照舊寫繁中訊息，送到畫面前才依使用者語言翻譯，所以不用改每個丟錯誤的地方。
/// 帶變數的訊息用 {0}、{1} 當樣板：例如「找不到報表「{0}」」可以比對「找不到報表「sales」」，
/// 變數部分如果本身也是訊息（例如另一個錯誤），會再翻一次。找不到翻譯就原樣回傳。
/// </summary>
public static partial class Localizer
{
    private sealed record Template(Regex Pattern, string Target, int Holes);
    private sealed record Table(Dictionary<string, string> Exact, IReadOnlyList<Template> Templates, IReadOnlyList<(string Key, string Target)> Prefixes);

    private static readonly Lazy<Dictionary<string, Table>> tables = new(Load);
    private const int MaxDepth = 3;

    public static string? Translate(string? text) => Translate(text, UiLanguage.Current);

    public static string? Translate(string? text, string language)
    {
        if (string.IsNullOrEmpty(text) || language == UiLanguage.TraditionalChinese) return text;
        if (!tables.Value.TryGetValue(language, out var table)) return text;
        if (!HasCjk(text)) return text;
        return TranslateCore(text, table, 0);
    }

    private static string TranslateCore(string text, Table table, int depth)
    {
        if (table.Exact.TryGetValue(text, out var hit)) return hit;
        if (depth >= MaxDepth || !HasCjk(text)) return text;

        foreach (var t in table.Templates)
        {
            var m = t.Pattern.Match(text);
            if (!m.Success) continue;
            var result = t.Target;
            for (var i = 0; i < t.Holes; i++)
                result = result.Replace("{" + i + "}", TranslateCore(m.Groups["h" + i].Value, table, depth + 1));
            return result;
        }

        // 「前綴：」+ 其他訊息（例如「讀取欄位失敗：」+ 例外訊息）
        foreach (var (key, target) in table.Prefixes)
            if (text.Length > key.Length && text.StartsWith(key, StringComparison.Ordinal))
                return target + TranslateCore(text[key.Length..], table, depth + 1);

        // 多行訊息：一行一行翻
        if (text.Contains('\n'))
        {
            var lines = text.Split('\n');
            var changed = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var prefix = lines[i].StartsWith("- ") ? "- " : "";
                var body = lines[i][prefix.Length..];
                var tr = TranslateCore(body, table, depth + 1);
                if (!ReferenceEquals(tr, body) && tr != body) { lines[i] = prefix + tr; changed = true; }
            }
            if (changed) return string.Join('\n', lines);
        }
        return text;
    }

    private static bool HasCjk(string s)
    {
        foreach (var c in s) if (c >= '\u4e00' && c <= '\u9fff') return true;
        return false;
    }

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex HoleRegex();

    private static Dictionary<string, Table> Load()
    {
        var result = new Dictionary<string, Table>();
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream("FusionBI.Application.Localization.messages.json");
        if (stream is null) return result;
        using var doc = JsonDocument.Parse(stream);
        foreach (var lang in doc.RootElement.EnumerateObject())
        {
            var exact = new Dictionary<string, string>(StringComparer.Ordinal);
            var templates = new List<(Template T, int Literal)>();
            var prefixes = new List<(string, string)>();
            foreach (var entry in lang.Value.EnumerateObject())
            {
                var key = entry.Name;
                var target = entry.Value.GetString() ?? key;
                exact[key] = target;
                var holes = HoleRegex().Matches(key);
                if (holes.Count > 0)
                {
                    var sb = new StringBuilder("^");
                    var last = 0;
                    foreach (Match h in holes)
                    {
                        sb.Append(Regex.Escape(key[last..h.Index]));
                        sb.Append("(?<h").Append(h.Groups[1].Value).Append(">[\\s\\S]*?)");
                        last = h.Index + h.Length;
                    }
                    sb.Append(Regex.Escape(key[last..])).Append('$');
                    var literal = key.Length - holes.Sum(h => h.Length);
                    if (literal >= 2)
                        templates.Add((new Template(new Regex(sb.ToString(), RegexOptions.CultureInvariant), target, holes.Count), literal));
                }
                else if (key.Length >= 3 && (key.EndsWith('：') || key.EndsWith(": ") || key.EndsWith('（')))
                {
                    prefixes.Add((key, target));
                }
            }
            result[lang.Name] = new Table(exact,
                templates.OrderByDescending(t => t.Literal).Select(t => t.T).ToList(),
                prefixes.OrderByDescending(p => p.Item1.Length).ToList());
        }
        return result;
    }
}
