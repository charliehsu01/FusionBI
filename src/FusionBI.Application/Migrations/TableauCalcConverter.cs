using System.Globalization;
using System.Text;

namespace FusionBI.Application.Migrations;

/// <summary>轉換結果的狀態。</summary>
public static class CalcStatus
{
    /// <summary>規則直接轉換。</summary>
    public const string Rule = "rule";
    /// <summary>規則轉不了，要請 AI 轉換（LOD、表計算、不認得的函數）。</summary>
    public const string NeedsAi = "needsAi";
    /// <summary>AI 轉換，需要管理員確認。</summary>
    public const string Ai = "ai";
    /// <summary>管理員自己改寫。</summary>
    public const string Manual = "manual";
    /// <summary>不轉換（列層級安全性、群組…），列在未轉移項目。</summary>
    public const string Unsupported = "unsupported";
}

/// <param name="Sql">DuckDB 運算式；欄位用雙引號包住的名稱。</param>
/// <param name="Aggregate">是否為聚合運算式（SUM、COUNTD…）：聚合的用在視覺效果 SQL，列層級的變成衍生資料表的欄位。</param>
public sealed record CalcResult(string Status, string? Sql, bool Aggregate, string? Note);

/// <summary>
/// 把 Tableau 計算欄位的公式轉成 DuckDB SQL 運算式。
/// 支援一般的算術、邏輯、IF / CASE / IIF、常用的數字、字串、日期函數與彙總函數；
/// LOD 運算式、表計算與不認得的函數回傳 <see cref="CalcStatus.NeedsAi"/>；列層級安全性函數回傳 <see cref="CalcStatus.Unsupported"/>。
/// </summary>
public sealed class TableauCalcConverter
{
    /// <summary>欄位名稱（工作簿裡的名稱）→ 在 SQL 裡的欄位名稱與型別。</summary>
    private readonly Func<string, FieldInfo?> fields;
    /// <summary>參數名稱（Parameter 1）→ 報表參數名稱。</summary>
    private readonly Func<string, string?> parameters;

    public sealed record FieldInfo(string Column, string DataType, bool Aggregate = false, string? InlineSql = null);

    public TableauCalcConverter(Func<string, FieldInfo?> fields, Func<string, string?> parameters)
    {
        this.fields = fields;
        this.parameters = parameters;
    }

    private static readonly HashSet<string> Aggregates = new(StringComparer.OrdinalIgnoreCase)
        { "SUM", "AVG", "MIN", "MAX", "COUNT", "COUNTD", "MEDIAN", "ATTR", "STDEV", "STDEVP", "VAR", "VARP", "PERCENTILE" };

    private static readonly HashSet<string> TableCalcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "RUNNING_SUM", "RUNNING_AVG", "RUNNING_MIN", "RUNNING_MAX", "RUNNING_COUNT", "WINDOW_SUM", "WINDOW_AVG", "WINDOW_MIN",
        "WINDOW_MAX", "WINDOW_COUNT", "WINDOW_MEDIAN", "WINDOW_STDEV", "WINDOW_VAR", "WINDOW_PERCENTILE", "LOOKUP", "INDEX",
        "FIRST", "LAST", "SIZE", "TOTAL", "RANK", "RANK_DENSE", "RANK_MODIFIED", "RANK_PERCENTILE", "RANK_UNIQUE",
        "PREVIOUS_VALUE", "SCRIPT_REAL", "SCRIPT_STR", "SCRIPT_INT", "SCRIPT_BOOL",
    };

    private static readonly HashSet<string> Security = new(StringComparer.OrdinalIgnoreCase)
        { "USERNAME", "FULLNAME", "USERDOMAIN", "ISMEMBEROF", "ISUSERNAME", "ISFULLNAME", "USERATTRIBUTE", "USERATTRIBUTEINCLUDES" };

    public CalcResult Convert(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula))
            return new CalcResult(CalcStatus.Unsupported, null, false, "群組或分組欄位沒有公式，請改用計算欄位或在資料庫處理。");
        Node node;
        try
        {
            node = new Parser(Tokenizer.Tokenize(formula)).ParseAll();
        }
        catch (FormatException ex)
        {
            return new CalcResult(CalcStatus.NeedsAi, null, false, "公式無法解析：" + ex.Message);
        }
        var ctx = new EmitContext();
        string sql;
        try
        {
            sql = Emit(node, ctx);
        }
        catch (NotSupportedException ex)
        {
            return ctx.Security
                ? new CalcResult(CalcStatus.Unsupported, null, false, "使用者函數（" + ex.Message + "）屬於列層級安全性，請改用 FusionBI 的報表分享與資料來源權限。")
                : new CalcResult(CalcStatus.NeedsAi, null, ctx.Aggregate, ex.Message);
        }
        return new CalcResult(CalcStatus.Rule, sql, ctx.Aggregate, null);
    }

    private sealed class EmitContext
    {
        public bool Aggregate;
        public bool Security;
    }

    // ── 產生 SQL ──

    private string Emit(Node n, EmitContext ctx) => n switch
    {
        Lit l => l.Sql,
        FieldNode f => EmitField(f, ctx),
        ParamNode p => "$" + (parameters(p.Name) ?? throw new NotSupportedException($"找不到參數「{p.Name}」")),
        Unary u => u.Op == "NOT" ? $"NOT ({Emit(u.Operand, ctx)})" : $"{u.Op}{Emit(u.Operand, ctx)}",
        Binary b => EmitBinary(b, ctx),
        InList i => $"{Emit(i.Value, ctx)} IN ({string.Join(", ", i.Items.Select(x => Emit(x, ctx)))})",
        IfNode i => "CASE " + string.Join(" ", i.Branches.Select(br => $"WHEN {Emit(br.Cond, ctx)} THEN {Emit(br.Value, ctx)}")) +
                    (i.Else is null ? "" : $" ELSE {Emit(i.Else, ctx)}") + " END",
        CaseNode c => $"CASE {Emit(c.Subject, ctx)} " + string.Join(" ", c.Whens.Select(w => $"WHEN {Emit(w.Match, ctx)} THEN {Emit(w.Value, ctx)}")) +
                      (c.Else is null ? "" : $" ELSE {Emit(c.Else, ctx)}") + " END",
        Call c => EmitCall(c, ctx),
        Paren p => $"({Emit(p.Inner, ctx)})",
        LodNode l => throw new NotSupportedException($"LOD 運算式（{l.Kind}）需要改寫成視窗函數"),
        _ => throw new NotSupportedException("不支援的語法"),
    };

    private string EmitField(FieldNode f, EmitContext ctx)
    {
        var info = fields(f.Name) ?? throw new NotSupportedException($"找不到欄位「{f.Name}」");
        if (info.Aggregate) ctx.Aggregate = true;
        // 聚合的計算欄位不是欄位，直接把運算式放進來
        if (info.InlineSql is not null) return "(" + info.InlineSql + ")";
        return Quote(info.Column);
    }

    private string EmitBinary(Binary b, EmitContext ctx)
    {
        var left = Emit(b.Left, ctx);
        var right = Emit(b.Right, ctx);
        var op = b.Op switch
        {
            "==" => "=",
            "!=" => "<>",
            "^" => "^",
            "%" => "%",
            "AND" => "AND",
            "OR" => "OR",
            _ => b.Op,
        };
        // 字串相加：Tableau 用 +，SQL 用 ||
        if (op == "+" && (TypeOf(b.Left) == "string" || TypeOf(b.Right) == "string")) op = "||";
        // Tableau 的整數相除是小數
        if (op == "/") return $"{left} / NULLIF({right}, 0)";
        return $"{left} {op} {right}";
    }

    private string? TypeOf(Node n) => n switch
    {
        Lit l => l.Type,
        FieldNode f => fields(f.Name)?.DataType,
        Paren p => TypeOf(p.Inner),
        Binary b when b.Op == "+" => TypeOf(b.Left) == "string" || TypeOf(b.Right) == "string" ? "string" : null,
        Call c when c.Name.ToUpperInvariant() is "STR" or "LEFT" or "RIGHT" or "MID" or "UPPER" or "LOWER" or "TRIM" or "LTRIM" or "RTRIM" or "REPLACE" or "SPLIT" or "DATENAME" => "string",
        IfNode i => i.Branches.Select(br => TypeOf(br.Value)).FirstOrDefault(t => t is not null),
        CaseNode c => c.Whens.Select(w => TypeOf(w.Value)).FirstOrDefault(t => t is not null),
        _ => null,
    };

    private string EmitCall(Call c, EmitContext ctx)
    {
        var name = c.Name.ToUpperInvariant();
        if (Security.Contains(name))
        {
            ctx.Security = true;
            throw new NotSupportedException(name);
        }
        if (TableCalcs.Contains(name))
        {
            ctx.Aggregate = true;
            throw new NotSupportedException($"表計算（{name}）需要依圖表的維度改寫成視窗函數");
        }
        if (Aggregates.Contains(name)) ctx.Aggregate = true;
        string A(int i) => i < c.Args.Count ? Emit(c.Args[i], ctx) : throw new NotSupportedException($"{name} 的參數不足");
        void Need(int count)
        {
            if (c.Args.Count != count) throw new NotSupportedException($"{name} 需要 {count} 個參數");
        }
        string Part(int i) => c.Args[i] is Lit { Type: "string" } l ? DatePart(l.Sql) : throw new NotSupportedException($"{name} 的日期單位要是文字");

        switch (name)
        {
            case "SUM": case "AVG": case "MIN": case "MAX": case "MEDIAN":
                if (c.Args.Count == 2 && name is "MIN" or "MAX") return $"{(name == "MIN" ? "LEAST" : "GREATEST")}({A(0)}, {A(1)})";
                Need(1); return $"{name}({A(0)})";
            case "COUNT": Need(1); return $"COUNT({A(0)})";
            case "COUNTD": Need(1); return $"COUNT(DISTINCT {A(0)})";
            case "ATTR": Need(1); return $"MIN({A(0)})";
            case "STDEV": Need(1); return $"STDDEV_SAMP({A(0)})";
            case "STDEVP": Need(1); return $"STDDEV_POP({A(0)})";
            case "VAR": Need(1); return $"VAR_SAMP({A(0)})";
            case "VARP": Need(1); return $"VAR_POP({A(0)})";
            case "PERCENTILE": Need(2); return $"QUANTILE_CONT({A(0)}, {A(1)})";

            case "IIF":
                if (c.Args.Count is < 3 or > 4) throw new NotSupportedException("IIF 需要 3 或 4 個參數");
                return c.Args.Count == 4
                    ? $"CASE WHEN {A(0)} THEN {A(1)} WHEN NOT ({A(0)}) THEN {A(2)} ELSE {A(3)} END"
                    : $"CASE WHEN {A(0)} THEN {A(1)} ELSE {A(2)} END";
            case "ZN": Need(1); return $"COALESCE({A(0)}, 0)";
            case "IFNULL": Need(2); return $"COALESCE({A(0)}, {A(1)})";
            case "ISNULL": Need(1); return $"({A(0)} IS NULL)";

            case "ABS": case "ROUND": case "FLOOR": case "SQRT": case "EXP": case "LN": case "SIGN": case "POWER": case "SIN": case "COS": case "TAN": case "PI":
                return $"{name}({string.Join(", ", c.Args.Select(a => Emit(a, ctx)))})";
            case "CEILING": Need(1); return $"CEIL({A(0)})";
            case "LOG": return c.Args.Count == 2 ? $"(LN({A(0)}) / LN({A(1)}))" : $"LOG10({A(0)})";
            case "DIV": Need(2); return $"({A(0)} // NULLIF({A(1)}, 0))";
            case "SQUARE": Need(1); return $"POWER({A(0)}, 2)";

            case "LEN": Need(1); return $"LENGTH({A(0)})";
            case "LEFT": case "RIGHT": Need(2); return $"{name}({A(0)}, {A(1)})";
            case "MID": return c.Args.Count == 3 ? $"SUBSTRING({A(0)}, {A(1)}, {A(2)})" : $"SUBSTRING({A(0)}, {A(1)})";
            case "UPPER": case "LOWER": case "TRIM": case "LTRIM": case "RTRIM": Need(1); return $"{name}({A(0)})";
            case "REPLACE": Need(3); return $"REPLACE({A(0)}, {A(1)}, {A(2)})";
            case "CONTAINS": Need(2); return $"CONTAINS({A(0)}, {A(1)})";
            case "STARTSWITH": Need(2); return $"STARTS_WITH({A(0)}, {A(1)})";
            case "ENDSWITH": Need(2); return $"ENDS_WITH({A(0)}, {A(1)})";
            case "FIND": Need(2); return $"STRPOS({A(0)}, {A(1)})";
            case "SPLIT": Need(3); return $"SPLIT_PART({A(0)}, {A(1)}, {A(2)})";
            case "REGEXP_MATCH": Need(2); return $"REGEXP_MATCHES({A(0)}, {A(1)})";
            case "REGEXP_EXTRACT": Need(2); return $"REGEXP_EXTRACT({A(0)}, {A(1)}, 1)";
            case "REGEXP_REPLACE": Need(3); return $"REGEXP_REPLACE({A(0)}, {A(1)}, {A(2)}, 'g')";

            case "STR": Need(1); return $"CAST({A(0)} AS VARCHAR)";
            case "INT": Need(1); return $"CAST(TRUNC({A(0)}) AS BIGINT)";
            case "FLOAT": Need(1); return $"CAST({A(0)} AS DOUBLE)";
            case "DATE": Need(1); return $"CAST({A(0)} AS DATE)";
            case "DATETIME": Need(1); return $"CAST({A(0)} AS TIMESTAMP)";
            case "MAKEDATE": Need(3); return $"MAKE_DATE({A(0)}, {A(1)}, {A(2)})";

            case "YEAR": case "QUARTER": case "MONTH": case "DAY": Need(1); return $"{name}({A(0)})";
            case "WEEK": Need(1); return $"WEEK({A(0)})";
            case "TODAY": return "CURRENT_DATE";
            case "NOW": return "CURRENT_TIMESTAMP";
            case "DATEPART":
            {
                if (c.Args.Count < 2) throw new NotSupportedException("DATEPART 需要 2 個參數");
                var part = Part(0);
                // Tableau 的星期日 = 1，DuckDB 的 dayofweek 星期日 = 0
                return part == "'weekday'" ? $"(DAYOFWEEK({A(1)}) + 1)" : $"DATE_PART({part}, {A(1)})";
            }
            case "DATETRUNC":
                if (c.Args.Count < 2) throw new NotSupportedException("DATETRUNC 需要 2 個參數");
                return $"DATE_TRUNC({Part(0)}, {A(1)})";
            case "DATEDIFF":
                if (c.Args.Count < 3) throw new NotSupportedException("DATEDIFF 需要 3 個參數");
                return $"DATE_DIFF({Part(0)}, {A(1)}, {A(2)})";
            case "DATEADD":
            {
                Need(3);
                var unit = Part(0).Trim('\'').ToUpperInvariant();
                return $"({A(2)} + INTERVAL ({A(1)}) {unit})";
            }
            default:
                throw new NotSupportedException($"函數 {c.Name} 沒有對應的規則");
        }
    }

    private static string DatePart(string literal)
    {
        var p = literal.Trim('\'').ToLowerInvariant();
        return p switch
        {
            "year" or "quarter" or "month" or "week" or "day" or "hour" or "minute" or "second" => $"'{p}'",
            "weekday" => "'weekday'",
            "dayofyear" => "'doy'",
            "iso-year" => "'isoyear'",
            "iso-week" => "'week'",
            _ => throw new NotSupportedException($"日期單位「{p}」沒有對應的規則"),
        };
    }

    internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    // ── 語法樹 ──

    private abstract record Node;
    private sealed record Lit(string Sql, string? Type) : Node;
    private sealed record FieldNode(string Name) : Node;
    private sealed record ParamNode(string Name) : Node;
    private sealed record Unary(string Op, Node Operand) : Node;
    private sealed record Binary(string Op, Node Left, Node Right) : Node;
    private sealed record InList(Node Value, List<Node> Items) : Node;
    private sealed record Branch(Node Cond, Node Value);
    private sealed record IfNode(List<Branch> Branches, Node? Else) : Node;
    private sealed record When(Node Match, Node Value);
    private sealed record CaseNode(Node Subject, List<When> Whens, Node? Else) : Node;
    private sealed record Call(string Name, List<Node> Args) : Node;
    private sealed record Paren(Node Inner) : Node;
    private sealed record LodNode(string Kind) : Node;

    // ── 語法分析 ──

    private enum T { Ident, Field, Param, String, Number, Date, Op, LParen, RParen, Comma, LBrace, RBrace, Colon, End }

    private sealed record Token(T Type, string Text);

    private static class Tokenizer
    {
        public static List<Token> Tokenize(string s)
        {
            var list = new List<Token>();
            var i = 0;
            while (i < s.Length)
            {
                var c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    while (i < s.Length && s[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? s.Length : end + 2;
                    continue;
                }
                if (c == '[')
                {
                    var first = Bracket(s, ref i);
                    // [Parameters].[Parameter 1]、[資料來源].[欄位]
                    if (i + 1 < s.Length && s[i] == '.' && s[i + 1] == '[')
                    {
                        i++;
                        var second = Bracket(s, ref i);
                        list.Add(first == "Parameters" ? new Token(T.Param, second) : new Token(T.Field, second));
                    }
                    else list.Add(new Token(T.Field, first));
                    continue;
                }
                if (c is '\'' or '"')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (true)
                    {
                        if (i >= s.Length) throw new FormatException("字串沒有結束");
                        if (s[i] == c)
                        {
                            if (i + 1 < s.Length && s[i + 1] == c) { sb.Append(c); i += 2; continue; }
                            i++;
                            break;
                        }
                        sb.Append(s[i++]);
                    }
                    list.Add(new Token(T.String, sb.ToString()));
                    continue;
                }
                if (c == '#')
                {
                    var end = s.IndexOf('#', i + 1);
                    if (end < 0) throw new FormatException("日期沒有結束");
                    list.Add(new Token(T.Date, s[(i + 1)..end].Trim()));
                    i = end + 1;
                    continue;
                }
                if (char.IsDigit(c) || c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1]))
                {
                    var start = i;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] is 'e' or 'E')) i++;
                    list.Add(new Token(T.Number, s[start..i]));
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    var start = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    list.Add(new Token(T.Ident, s[start..i]));
                    continue;
                }
                var two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                if (two is "<=" or ">=" or "<>" or "!=" or "==" or "&&" or "||")
                {
                    list.Add(new Token(T.Op, two switch { "&&" => "AND", "||" => "OR", _ => two }));
                    i += 2;
                    continue;
                }
                switch (c)
                {
                    case '(': list.Add(new Token(T.LParen, "(")); break;
                    case ')': list.Add(new Token(T.RParen, ")")); break;
                    case ',': list.Add(new Token(T.Comma, ",")); break;
                    case '{': list.Add(new Token(T.LBrace, "{")); break;
                    case '}': list.Add(new Token(T.RBrace, "}")); break;
                    case ':': list.Add(new Token(T.Colon, ":")); break;
                    case '+' or '-' or '*' or '/' or '%' or '^' or '<' or '>' or '=': list.Add(new Token(T.Op, c.ToString())); break;
                    default: throw new FormatException($"無法辨識的字元「{c}」");
                }
                i++;
            }
            list.Add(new Token(T.End, ""));
            return list;
        }

        private static string Bracket(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (true)
            {
                if (i >= s.Length) throw new FormatException("欄位名稱的中括號沒有結束");
                if (s[i] == ']')
                {
                    if (i + 1 < s.Length && s[i + 1] == ']') { sb.Append(']'); i += 2; continue; }
                    i++;
                    return sb.ToString();
                }
                sb.Append(s[i++]);
            }
        }
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int pos;
        private Token Peek => tokens[pos];
        private Token Next() => tokens[pos++];
        private bool IsKeyword(string k) => Peek.Type == T.Ident && Peek.Text.Equals(k, StringComparison.OrdinalIgnoreCase);

        private void Expect(T type, string what)
        {
            if (Peek.Type != type) throw new FormatException($"這裡應該是「{what}」");
            pos++;
        }

        private void ExpectKeyword(string k)
        {
            if (!IsKeyword(k)) throw new FormatException($"這裡應該是「{k}」");
            pos++;
        }

        public Node ParseAll()
        {
            var n = Expr();
            if (Peek.Type != T.End) throw new FormatException($"多出來的「{Peek.Text}」");
            return n;
        }

        private Node Expr() => Or();

        private Node Or()
        {
            var left = And();
            while (IsKeyword("OR") || Peek is { Type: T.Op, Text: "OR" }) { pos++; left = new Binary("OR", left, And()); }
            return left;
        }

        private Node And()
        {
            var left = Not();
            while (IsKeyword("AND") || Peek is { Type: T.Op, Text: "AND" }) { pos++; left = new Binary("AND", left, Not()); }
            return left;
        }

        private Node Not()
        {
            if (IsKeyword("NOT")) { pos++; return new Unary("NOT", Not()); }
            return Compare();
        }

        private Node Compare()
        {
            var left = Add();
            while (true)
            {
                if (Peek.Type == T.Op && Peek.Text is "=" or "==" or "!=" or "<>" or "<" or ">" or "<=" or ">=")
                {
                    var op = Next().Text;
                    left = new Binary(op, left, Add());
                }
                else if (IsKeyword("IN"))
                {
                    pos++;
                    Expect(T.LParen, "(");
                    var items = new List<Node> { Expr() };
                    while (Peek.Type == T.Comma) { pos++; items.Add(Expr()); }
                    Expect(T.RParen, ")");
                    left = new InList(left, items);
                }
                else return left;
            }
        }

        private Node Add()
        {
            var left = Mul();
            while (Peek.Type == T.Op && Peek.Text is "+" or "-")
            {
                var op = Next().Text;
                left = new Binary(op, left, Mul());
            }
            return left;
        }

        private Node Mul()
        {
            var left = Pow();
            while (Peek.Type == T.Op && Peek.Text is "*" or "/" or "%")
            {
                var op = Next().Text;
                left = new Binary(op, left, Pow());
            }
            return left;
        }

        private Node Pow()
        {
            var left = UnaryExpr();
            if (Peek.Type == T.Op && Peek.Text == "^") { pos++; return new Binary("^", left, Pow()); }
            return left;
        }

        private Node UnaryExpr()
        {
            if (Peek.Type == T.Op && Peek.Text is "-" or "+")
            {
                var op = Next().Text;
                return new Unary(op, UnaryExpr());
            }
            return Primary();
        }

        private Node Primary()
        {
            var t = Next();
            switch (t.Type)
            {
                case T.Number:
                    return new Lit(double.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? t.Text : throw new FormatException($"數字「{t.Text}」格式錯誤"), "number");
                case T.String:
                    return new Lit("'" + t.Text.Replace("'", "''", StringComparison.Ordinal) + "'", "string");
                case T.Date:
                {
                    var text = t.Text.Replace("'", "''", StringComparison.Ordinal);
                    return new Lit(text.Contains(':') ? $"TIMESTAMP '{text}'" : $"DATE '{text}'", "date");
                }
                case T.Field: return new FieldNode(t.Text);
                case T.Param: return new ParamNode(t.Text);
                case T.LParen:
                {
                    var inner = Expr();
                    Expect(T.RParen, ")");
                    return new Paren(inner);
                }
                case T.LBrace: return Lod();
                case T.Ident:
                {
                    var word = t.Text.ToUpperInvariant();
                    if (word is "TRUE" or "FALSE") return new Lit(word, "boolean");
                    if (word == "NULL") return new Lit("NULL", null);
                    if (word == "IF") return If();
                    if (word == "CASE") return Case();
                    if (Peek.Type == T.LParen)
                    {
                        pos++;
                        var args = new List<Node>();
                        if (Peek.Type != T.RParen)
                        {
                            args.Add(Expr());
                            while (Peek.Type == T.Comma) { pos++; args.Add(Expr()); }
                        }
                        Expect(T.RParen, ")");
                        return new Call(t.Text, args);
                    }
                    throw new FormatException($"無法辨識的名稱「{t.Text}」");
                }
                default:
                    throw new FormatException(t.Type == T.End ? "公式不完整" : $"這裡不能出現「{t.Text}」");
            }
        }

        private Node If()
        {
            var branches = new List<Branch>();
            var cond = Expr();
            ExpectKeyword("THEN");
            branches.Add(new Branch(cond, Expr()));
            Node? otherwise = null;
            while (true)
            {
                if (IsKeyword("ELSEIF"))
                {
                    pos++;
                    var c = Expr();
                    ExpectKeyword("THEN");
                    branches.Add(new Branch(c, Expr()));
                }
                else if (IsKeyword("ELSE"))
                {
                    pos++;
                    // ELSE IF … END END（舊寫法）
                    otherwise = Expr();
                }
                else break;
            }
            ExpectKeyword("END");
            return new IfNode(branches, otherwise);
        }

        private Node Case()
        {
            var subject = Expr();
            var whens = new List<When>();
            Node? otherwise = null;
            while (IsKeyword("WHEN"))
            {
                pos++;
                var match = Expr();
                ExpectKeyword("THEN");
                whens.Add(new When(match, Expr()));
            }
            if (whens.Count == 0) throw new FormatException("CASE 至少要有一個 WHEN");
            if (IsKeyword("ELSE")) { pos++; otherwise = Expr(); }
            ExpectKeyword("END");
            return new CaseNode(subject, whens, otherwise);
        }

        private Node Lod()
        {
            // { FIXED [a], [b] : SUM([x]) } 或 { SUM([x]) }：先跳過整段，交給 AI
            var kind = IsKeyword("FIXED") || IsKeyword("INCLUDE") || IsKeyword("EXCLUDE") ? Peek.Text.ToUpperInvariant() : "FIXED";
            var depth = 1;
            while (depth > 0)
            {
                var t = Next();
                if (t.Type == T.End) throw new FormatException("大括號沒有結束");
                if (t.Type == T.LBrace) depth++;
                else if (t.Type == T.RBrace) depth--;
            }
            return new LodNode(kind);
        }
    }
}
