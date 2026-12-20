using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

/// <summary>
/// HTML 區塊的範本引擎（類似 Mustache，刻意保持簡單、不執行任何程式碼）：
/// <code>
///   {{欄位}}                         第一列（在 each 裡是目前這一列）的值，一律 HTML 跳脫
///   {{欄位 | currency}}              格式：number、int、currency、percent、date、upper、lower、
///                                    ratio（0–1 的比率轉成 0–100，用在進度條寬度，例如 style="width:{{達成率 | ratio}}%"）
///   {{sum 欄位}} {{avg 欄位}} {{min 欄位}} {{max 欄位}} {{count}}   彙總（可加格式）
///   {{pct 欄位}}                     這一列的值占全部最大值的百分比（0–100），用來畫長條
///   {{#each rows}} … {{/each}}       逐列重複；{{#each rows limit=5}} 只取前 5 列
///   {{@number}} {{@index}}           在 each 裡：第幾列（從 1 / 0 開始）
///   {{#if 欄位 &gt; 0}} … {{else}} … {{/if}}   條件：&gt; &lt; &gt;= &lt;= == !=，或只寫欄位（有值就成立）
/// </code>
/// 輸出放在沙箱 iframe 中顯示（不允許執行 script），資料值一律跳脫，所以資料內容無法注入 HTML。
/// </summary>
public static partial class HtmlTemplate
{
    public const int MaxRows = 1000;

    public sealed record Result(string Html, IReadOnlyList<string> Warnings);

    /// <summary>把範本套上資料，回傳 HTML 片段與警告（例如找不到的欄位）。</summary>
    public static Result Render(string template, IReadOnlyList<JsonObject> rows)
    {
        var warnings = new List<string>();
        try
        {
            var nodes = Parse(Tokenize(template ?? ""));
            var sb = new StringBuilder();
            var ctx = new Context(rows.Take(MaxRows).ToList(), warnings);
            RenderNodes(nodes, sb, ctx, ctx.Rows.Count > 0 ? ctx.Rows[0] : null, -1);
            return new Result(sb.ToString(), warnings.Distinct().ToList());
        }
        catch (TemplateException ex)
        {
            return new Result($"<div class=\"fb-error\">範本有誤：{WebUtility.HtmlEncode(ex.Message)}</div>", [ex.Message]);
        }
    }

    /// <summary>
    /// 完整的 iframe 文件：內容安全政策（不允許 script、不允許連線，只允許 https / data 圖片）＋ 基本樣式。
    /// </summary>
    public static string Document(string fragment, ReportTheme? theme = null) => $$"""
<!DOCTYPE html><html><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src https: data:; style-src 'unsafe-inline'; font-src data:; base-uri 'none'; form-action 'none'">
<base target="_blank">
<style>{{BaseCss}}{{ThemeCss(theme)}}</style></head><body>{{fragment}}</body></html>
""";

    /// <summary>
    /// 報表主題 → CSS 變數（範本可以直接用 var(--fb-accent) 等），並套到內建樣式。
    /// 只輸出通過驗證的顏色，避免任何 CSS 注入。
    /// </summary>
    public static string ThemeCss(ReportTheme? theme)
    {
        if (theme is null || theme.IsEmpty) return "";
        static string? C(string? v) => ReportTheme.IsColor(v) ? v : null;
        var palette = (theme.Palette ?? []).Where(ReportTheme.IsColor).ToList();
        var accent = C(theme.Accent) ?? palette.FirstOrDefault();
        var text = C(theme.Text);
        var card = C(theme.Card);
        var vars = new List<string>();
        if (accent is not null) vars.Add("--fb-accent:" + accent);
        if (text is not null) vars.Add("--fb-text:" + text);
        if (card is not null) vars.Add("--fb-card:" + card);
        if (C(theme.Background) is { } bg) vars.Add("--fb-bg:" + bg);
        if (theme.Radius is int r and >= 0 and <= 24) vars.Add($"--fb-radius:{r}px");
        for (var i = 0; i < palette.Count; i++) vars.Add($"--fb-c{i + 1}:{palette[i]}");

        var css = new StringBuilder(":root{" + string.Join(";", vars) + "}");
        if (text is not null) css.Append("body{color:var(--fb-text)}");
        if (card is not null) css.Append(".card{background:var(--fb-card)}");
        if (theme.Radius is int and >= 0 and <= 24) css.Append(".card{border-radius:var(--fb-radius)}");
        if (accent is not null) css.Append(".bar>span{background:var(--fb-accent)}.kpi .value,.big{color:var(--fb-accent)}");
        return css.ToString();
    }

    /// <summary>HTML 區塊可以直接使用的樣式（配色與報表一致）。</summary>
    public const string BaseCss = """
*{box-sizing:border-box}html,body{margin:0;padding:0}
body{font-family:"Segoe UI","Microsoft JhengHei","PingFang TC",sans-serif;font-size:13px;color:#252423;padding:4px 2px;line-height:1.5}
h1,h2,h3,h4{margin:0 0 6px;font-weight:600}h1{font-size:22px}h2{font-size:17px}h3{font-size:14px}p{margin:0 0 8px}
.muted{color:#605E5C}.small{font-size:11px}.center{text-align:center}.right{text-align:right}
.big{font-size:clamp(20px,8vw,32px);font-weight:600;line-height:1.2}.up{color:#107C10}.down{color:#C50F1F}
.row{display:flex;gap:10px;flex-wrap:wrap}.grid-2,.grid-3,.grid-4{display:grid;gap:10px}
.grid-2{grid-template-columns:repeat(2,minmax(0,1fr))}.grid-3{grid-template-columns:repeat(3,minmax(0,1fr))}.grid-4{grid-template-columns:repeat(4,minmax(0,1fr))}
.card{border:1px solid #E1DFDD;border-radius:4px;padding:10px 12px;background:#fff}
.kpi .label{font-size:12px;color:#605E5C}.kpi .value{font-size:clamp(16px,6vw,26px);font-weight:600;line-height:1.3;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.badge{display:inline-block;padding:1px 8px;border-radius:10px;font-size:11px;font-weight:600;background:#F3F2F1;color:#323130}
.badge.green{background:#DFF6DD;color:#0B5A0B}.badge.red{background:#FDE7E9;color:#A80000}.badge.amber{background:#FFF4CE;color:#8A6100}.badge.blue{background:#DEECF9;color:#004E8C}
.bar{height:8px;background:#EDEBE9;border-radius:4px;overflow:hidden}.bar>span{display:block;height:100%;background:#118DFF}
.dot{display:inline-block;width:9px;height:9px;border-radius:50%;background:#A19F9D;margin-right:5px;vertical-align:middle}
.dot.green{background:#107C10}.dot.red{background:#D13438}.dot.amber{background:#FFB900}
table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:5px 8px;border-bottom:1px solid #EDEBE9}th{font-weight:600;background:#FAF9F8}td.num,th.num{text-align:right}
.bar.lg{height:14px;border-radius:7px}
.banner{background:var(--fb-accent,#118DFF);color:#fff;border-radius:var(--fb-radius,4px);padding:14px 16px}.banner .muted{color:rgba(255,255,255,.82)}
.cols{display:flex;align-items:stretch;gap:6px;height:160px}
.cols .col{flex:1;min-width:0;display:flex;flex-direction:column;align-items:center;gap:3px}
.cols .track{flex:1;width:100%;position:relative}
.cols .track>span{position:absolute;left:0;right:0;bottom:0;min-height:2px;background:var(--fb-accent,#118DFF);border-radius:3px 3px 0 0}
.cols .v{font-size:11px;font-weight:600;white-space:nowrap}.cols .l{font-size:11px;color:#605E5C;max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.heat{display:grid;gap:4px}.heat>div{padding:8px 6px;border-radius:3px;text-align:center;font-size:11px;line-height:1.3}
.timeline{border-left:2px solid #E1DFDD;margin-left:6px;padding-left:16px}.timeline>div{position:relative;margin-bottom:12px}
.timeline>div::before{content:"";position:absolute;left:-23px;top:4px;width:10px;height:10px;border-radius:50%;background:var(--fb-accent,#118DFF);border:2px solid #fff}
.fb-error{color:#A80000;background:#FDE7E9;padding:8px 10px;font-size:12px}
""";

    // ------------------------------------------------------------------ 解析

    private sealed class TemplateException(string message) : Exception(message);

    private abstract record Node;
    private sealed record TextNode(string Text) : Node;
    private sealed record VarNode(string Expr, string? Format) : Node;
    private sealed record EachNode(int? Limit, List<Node> Body) : Node;
    private sealed record IfNode(string Condition, List<Node> Then, List<Node> Else) : Node;

    private readonly record struct Token(bool IsTag, string Value);

    [GeneratedRegex(@"\{\{\s*(.*?)\s*\}\}", RegexOptions.Singleline)]
    private static partial Regex TagRegex();

    private static List<Token> Tokenize(string template)
    {
        var tokens = new List<Token>();
        var last = 0;
        foreach (Match m in TagRegex().Matches(template))
        {
            if (m.Index > last) tokens.Add(new Token(false, template[last..m.Index]));
            tokens.Add(new Token(true, m.Groups[1].Value));
            last = m.Index + m.Length;
        }
        if (last < template.Length) tokens.Add(new Token(false, template[last..]));
        return tokens;
    }

    private static List<Node> Parse(List<Token> tokens)
    {
        var pos = 0;
        var nodes = ParseBlock(tokens, ref pos, null);
        return nodes;
    }

    private static List<Node> ParseBlock(List<Token> tokens, ref int pos, string? closing)
    {
        var nodes = new List<Node>();
        while (pos < tokens.Count)
        {
            var t = tokens[pos++];
            if (!t.IsTag) { nodes.Add(new TextNode(t.Value)); continue; }
            var tag = t.Value;
            if (tag.StartsWith('/'))
            {
                var name = tag[1..].Trim();
                if (closing is null || !string.Equals(name, closing, StringComparison.OrdinalIgnoreCase))
                    throw new TemplateException($"多了一個 {{{{/{name}}}}}，或區塊沒有對應的開頭。");
                return nodes;
            }
            if (tag.Equals("else", StringComparison.OrdinalIgnoreCase))
            {
                if (closing != "if") throw new TemplateException("{{else}} 只能放在 {{#if}} … {{/if}} 裡。");
                pos--; // 交給 if 處理
                return nodes;
            }
            if (tag.StartsWith('#'))
            {
                var head = tag[1..].Trim();
                var word = head.Split(' ', 2)[0].ToLowerInvariant();
                var rest = head.Length > word.Length ? head[word.Length..].Trim() : "";
                if (word is "each" or "rows")
                {
                    int? limit = null;
                    var lm = Regex.Match(rest, @"limit\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    if (lm.Success) limit = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
                    var closeName = word;
                    var body = ParseBlock(tokens, ref pos, closeName);
                    nodes.Add(new EachNode(limit, body));
                }
                else if (word == "if")
                {
                    if (rest.Length == 0) throw new TemplateException("{{#if}} 後面要寫條件，例如 {{#if amount > 0}}。");
                    var then = ParseBlock(tokens, ref pos, "if");
                    var @else = new List<Node>();
                    if (pos < tokens.Count && tokens[pos].IsTag && tokens[pos].Value.Equals("else", StringComparison.OrdinalIgnoreCase))
                    {
                        pos++;
                        @else = ParseBlock(tokens, ref pos, "if");
                    }
                    nodes.Add(new IfNode(rest, then, @else));
                }
                else throw new TemplateException($"不認得的區塊 {{{{#{word}}}}}，可用 #each、#if。");
                continue;
            }
            var parts = tag.Split('|', 2);
            nodes.Add(new VarNode(parts[0].Trim(), parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : null));
        }
        if (closing is not null) throw new TemplateException($"{{{{#{closing}}}}} 少了結尾的 {{{{/{closing}}}}}。");
        return nodes;
    }

    // ------------------------------------------------------------------ 輸出

    private sealed class Context(List<JsonObject> rows, List<string> warnings)
    {
        public List<JsonObject> Rows { get; } = rows;
        public List<string> Warnings { get; } = warnings;
        private readonly Dictionary<string, double?> _max = [];

        public double? Max(string field)
        {
            if (!_max.TryGetValue(field, out var m))
            {
                var nums = Numbers(field).ToList();
                _max[field] = m = nums.Count > 0 ? nums.Max() : null;
            }
            return m;
        }

        public IEnumerable<double> Numbers(string field) =>
            Rows.Select(r => ToDouble(r[field])).Where(v => v is not null).Select(v => v!.Value);

        public bool HasField(string field) => Rows.Count == 0 || Rows.Any(r => r.ContainsKey(field));
    }

    private static void RenderNodes(List<Node> nodes, StringBuilder sb, Context ctx, JsonObject? row, int index)
    {
        foreach (var n in nodes)
        {
            switch (n)
            {
                case TextNode t:
                    sb.Append(t.Text);
                    break;
                case VarNode v:
                    sb.Append(WebUtility.HtmlEncode(Format(Evaluate(v.Expr, ctx, row, index), v.Format)));
                    break;
                case EachNode e:
                    var list = e.Limit is int l ? ctx.Rows.Take(l) : ctx.Rows;
                    var i = 0;
                    foreach (var r in list) RenderNodes(e.Body, sb, ctx, r, i++);
                    break;
                case IfNode f:
                    RenderNodes(Condition(f.Condition, ctx, row, index) ? f.Then : f.Else, sb, ctx, row, index);
                    break;
            }
        }
    }

    private static JsonNode? Evaluate(string expr, Context ctx, JsonObject? row, int index)
    {
        if (expr.Length == 0) return null;
        switch (expr)
        {
            case "count" or "rowCount": return JsonValue.Create(ctx.Rows.Count);
            case "@index": return index >= 0 ? JsonValue.Create(index) : null;
            case "@number": return index >= 0 ? JsonValue.Create(index + 1) : null;
        }
        var parts = expr.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && parts[0] is "sum" or "avg" or "min" or "max" or "pct")
        {
            var field = Unquote(parts[1]);
            if (!ctx.HasField(field)) ctx.Warnings.Add($"找不到欄位「{field}」");
            var nums = ctx.Numbers(field).ToList();
            if (parts[0] == "pct")
            {
                var v = ToDouble(row?[field]);
                var max = ctx.Max(field);
                return v is null || max is null or 0 ? JsonValue.Create(0) : JsonValue.Create(Math.Round(Math.Max(0, v.Value / max.Value * 100), 1));
            }
            if (nums.Count == 0) return null;
            return JsonValue.Create(parts[0] switch { "sum" => nums.Sum(), "avg" => nums.Average(), "min" => nums.Min(), _ => nums.Max() });
        }
        var name = Unquote(expr);
        if (row is null) return null;
        if (!row.ContainsKey(name))
        {
            if (!ctx.HasField(name)) ctx.Warnings.Add($"找不到欄位「{name}」");
            return null;
        }
        return row[name];
    }

    [GeneratedRegex(@"^(.+?)\s*(>=|<=|==|!=|>|<)\s*(.+)$")]
    private static partial Regex ConditionRegex();

    private static bool Condition(string cond, Context ctx, JsonObject? row, int index)
    {
        var negate = cond.StartsWith('!');
        if (negate) cond = cond[1..].Trim();
        var m = ConditionRegex().Match(cond);
        bool result;
        if (!m.Success)
        {
            result = Truthy(Evaluate(cond, ctx, row, index));
        }
        else
        {
            var left = Evaluate(m.Groups[1].Value.Trim(), ctx, row, index);
            var rightText = m.Groups[3].Value.Trim();
            JsonNode? right = rightText.Length >= 2 && rightText[0] is '"' or '\'' && rightText[^1] == rightText[0]
                ? JsonValue.Create(rightText[1..^1])
                : double.TryParse(rightText, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) ? JsonValue.Create(num)
                : Evaluate(rightText, ctx, row, index);
            var (l, r) = (ToDouble(left), ToDouble(right));
            var cmp = l is not null && r is not null
                ? l.Value.CompareTo(r.Value)
                : string.Compare(Text(left), Text(right), StringComparison.Ordinal);
            result = m.Groups[2].Value switch
            {
                ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, "<=" => cmp <= 0,
                "==" => cmp == 0, _ => cmp != 0,
            };
        }
        return negate ? !result : result;
    }

    private static readonly NumberFormatInfo Nf = CultureInfo.InvariantCulture.NumberFormat;

    private static string Format(JsonNode? value, string? format)
    {
        if (value is null) return "";
        var d = ToDouble(value);
        switch (format)
        {
            case "currency" when d is not null: return "$" + Math.Round(d.Value).ToString("#,##0", Nf);
            case "percent" when d is not null: return (d.Value * 100).ToString("0.0", Nf) + "%";
            case "ratio" when d is not null: return Math.Clamp(d.Value * 100, 0, 100).ToString("0.#", Nf);
            case "int" when d is not null: return Math.Round(d.Value).ToString("#,##0", Nf);
            case "number" when d is not null: return d.Value.ToString("#,##0.##", Nf);
            case "date": var t = Text(value); return t.Length >= 10 ? t[..10] : t;
            case "upper": return Text(value).ToUpperInvariant();
            case "lower": return Text(value).ToLowerInvariant();
            case null or "" when d is not null: return d.Value.ToString("#,##0.##", Nf);
            default: return Text(value);
        }
    }

    private static string Text(JsonNode? v) => v switch
    {
        null => "",
        JsonValue jv when jv.TryGetValue<string>(out var s) => s,
        _ => v.ToJsonString(),
    };

    private static double? ToDouble(JsonNode? v)
    {
        if (v is not JsonValue jv) return null;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<int>(out var i)) return i;
        if (jv.TryGetValue<decimal>(out var m)) return (double)m;
        return null;
    }

    private static bool Truthy(JsonNode? v) => v switch
    {
        null => false,
        JsonValue jv when jv.TryGetValue<bool>(out var b) => b,
        _ when ToDouble(v) is double d => d != 0,
        _ => Text(v).Length > 0,
    };

    private static string Unquote(string s) => s.Length >= 2 && s[0] is '"' or '\'' && s[^1] == s[0] ? s[1..^1] : s;
}
