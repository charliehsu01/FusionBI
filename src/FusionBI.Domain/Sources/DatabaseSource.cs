using System.Text.RegularExpressions;

namespace FusionBI.Domain.Sources;

/// <summary>資料庫直接連線支援的資料庫。</summary>
public enum DatabaseEngine
{
    SqlServer,
    Oracle,
}

/// <summary>
/// 資料庫直接連線（DataSourceKind.Database）的設定。
/// 員工看不到整個資料庫：只有管理員開放的資料表 / 檢視表與自訂查詢會出現在資料目錄。
/// </summary>
public sealed class DatabaseSourceSettings
{
    public const int DefaultMaxRows = 100_000;
    public const int MaxMaxRows = 1_000_000;

    public DatabaseEngine Engine { get; set; } = DatabaseEngine.SqlServer;

    /// <summary>主機名稱或 IP（SQL Server 具名執行個體可寫 host\instance）。</summary>
    public string Host { get; set; } = "";

    /// <summary>連接埠；省略 = SQL Server 1433、Oracle 1521。</summary>
    public int? Port { get; set; }

    /// <summary>SQL Server：資料庫名稱（選填，省略用帳號的預設資料庫）。Oracle：服務名稱（必填，例如 ORCLPDB1）。</summary>
    public string? Database { get; set; }

    /// <summary>帳號。SQL Server 留空 = Windows 驗證（IIS 應用程式集區的身分）。</summary>
    public string? User { get; set; }

    /// <summary>密碼：存檔時加密、畫面上遮罩；也可以寫 ${環境變數名稱}。</summary>
    public string? Password { get; set; }

    /// <summary>其他連線參數，例如 SQL Server 的 Encrypt=True;TrustServerCertificate=True。</summary>
    public string? Options { get; set; }

    /// <summary>每次查詢最多取回的列數（資料會放進記憶體計算，太大的表請用自訂查詢先篩選或彙總）。</summary>
    public int MaxRows { get; set; } = DefaultMaxRows;

    /// <summary>開放給報表使用的資料表 / 檢視表。</summary>
    public List<DatabaseTable> Tables { get; set; } = [];

    /// <summary>管理員寫好的查詢（只能 SELECT / WITH），可以帶參數。</summary>
    public List<DatabaseQuery> Queries { get; set; } = [];

    /// <summary>預設連接埠。</summary>
    public int EffectivePort => Port ?? (Engine == DatabaseEngine.Oracle ? 1521 : 1433);
}

/// <summary>開放的資料表或檢視表（Name = schema.名稱，例如 dbo.Orders、SALES.V_MONTHLY）。</summary>
public sealed class DatabaseTable
{
    public string Name { get; set; } = "";
    /// <summary>顯示在資料目錄的說明（選填）。</summary>
    public string? Description { get; set; }
}

/// <summary>自訂查詢：每個查詢就是一個資料集（tool 名稱 = Name）。</summary>
public sealed class DatabaseQuery
{
    /// <summary>識別碼（報表引用）：小寫英數與 _，例如 monthly_sales。</summary>
    public string Name { get; set; } = "";
    /// <summary>顯示名稱（選填）。</summary>
    public string? Label { get; set; }
    public string? Description { get; set; }
    /// <summary>只能是 SELECT 或 WITH 開頭的單一查詢。參數：SQL Server 寫 @名稱、Oracle 寫 :名稱。</summary>
    public string Sql { get; set; } = "";
    public List<DatabaseQueryParameter> Parameters { get; set; } = [];
}

public enum DatabaseParameterType
{
    String,
    Number,
    Date,
}

public sealed class DatabaseQueryParameter
{
    public string Name { get; set; } = "";
    public DatabaseParameterType Type { get; set; } = DatabaseParameterType.String;
    /// <summary>必填：報表沒有傳值、也沒有預設值時查詢會失敗。</summary>
    public bool Required { get; set; }
    /// <summary>預設值（文字；日期寫 yyyy-MM-dd）。</summary>
    public string? Default { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// 檢查管理員寫的查詢是否「唯讀」：單一個 SELECT / WITH 查詢，不含會修改資料或呼叫外部的語法。
/// 這是第二道防線——第一道是用唯讀帳號連線。
/// </summary>
public static partial class SqlSafety
{
    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|MERGE|UPSERT|DROP|ALTER|CREATE|TRUNCATE|EXEC|EXECUTE|GRANT|REVOKE|DENY|INTO|CALL|OPENROWSET|OPENQUERY|OPENDATASOURCE|OPENXML|WAITFOR|SHUTDOWN|DBCC|BULK|DBMS_\w+|UTL_\w+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Forbidden();

    [GeneratedRegex(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StartsWithSelect();

    /// <summary>不是唯讀查詢時回傳原因；可以執行回傳 null。</summary>
    public static string? ReadOnlyProblem(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return "查詢不可空白。";
        if (sql.Length > 50_000) return "查詢太長（最多 50,000 字）。";
        var code = StripLiterals(sql, out var unterminated);
        if (unterminated) return "查詢中有沒結束的字串、註解或引號。";
        code = code.Trim().TrimEnd(';').TrimEnd();
        if (code.Contains(';')) return "一次只能執行一個查詢（不能用分號接多個指令）。";
        if (!StartsWithSelect().IsMatch(code)) return "只能使用 SELECT 或 WITH 開頭的查詢。";
        var bad = Forbidden().Match(code);
        if (bad.Success) return $"查詢中不能使用「{bad.Value.ToUpperInvariant()}」（只允許讀取資料的 SELECT）。";
        return null;
    }

    /// <summary>
    /// 去掉註解、字串與加了引號的識別碼（換成空白），剩下真正的 SQL 關鍵字給檢查用。
    /// </summary>
    public static string StripLiterals(string sql, out bool unterminated)
    {
        var sb = new System.Text.StringBuilder(sql.Length);
        unterminated = false;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                sb.Append(' ');
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) { unterminated = true; return sb.ToString(); }
                i = end + 2;
                sb.Append(' ');
                continue;
            }
            if (c is '\'' or '"' or '[' or '`')
            {
                var close = c == '[' ? ']' : c;
                var j = i + 1;
                while (true)
                {
                    if (j >= sql.Length) { unterminated = true; return sb.ToString(); }
                    if (sql[j] == close)
                    {
                        // 兩個連續的引號是跳脫（'it''s'、]] ）
                        if (j + 1 < sql.Length && sql[j + 1] == close) { j += 2; continue; }
                        break;
                    }
                    j++;
                }
                // 字串換成 ''、識別碼換成 x，保留語法形狀
                sb.Append(c == '\'' ? " '' " : " x ");
                i = j + 1;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"(?<![@\w])@(?!@)([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex SqlServerParam();

    [GeneratedRegex(@"(?<![:\w]):([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex OracleParam();

    /// <summary>查詢中用到的參數名稱（SQL Server @名稱、Oracle :名稱；字串與註解裡的不算）。</summary>
    public static IReadOnlyList<string> ParametersIn(string sql, DatabaseEngine engine)
    {
        var code = StripLiterals(sql, out _);
        var re = engine == DatabaseEngine.Oracle ? OracleParam() : SqlServerParam();
        return re.Matches(code).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>儲存資料庫連線設定前的檢查（錯誤訊息給管理員看）。</summary>
public static partial class DatabaseSourceValidator
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_]{0,63}$")]
    private static partial Regex QueryName();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$")]
    private static partial Regex ParamName();

    public static IReadOnlyList<string> Validate(DatabaseSourceSettings? s)
    {
        var errors = new List<string>();
        if (s is null) { errors.Add("請填寫資料庫連線設定。"); return errors; }
        if (string.IsNullOrWhiteSpace(s.Host)) errors.Add("請填寫主機名稱或 IP。");
        else if (s.Host.Any(char.IsControl) || s.Host.Contains(';')) errors.Add("主機名稱格式不正確。");
        if (s.Port is { } port && (port < 1 || port > 65535)) errors.Add("連接埠要介於 1–65535。");
        if (s.Engine == DatabaseEngine.Oracle && string.IsNullOrWhiteSpace(s.Database)) errors.Add("Oracle 請填寫服務名稱（例如 ORCLPDB1）。");
        if (s.Database?.Contains(';') == true || s.User?.Contains(';') == true) errors.Add("資料庫名稱與帳號不能包含分號；其他參數請寫在「其他連線參數」。");
        if (s.Engine == DatabaseEngine.Oracle && string.IsNullOrWhiteSpace(s.User)) errors.Add("Oracle 請填寫帳號。");
        if (s.MaxRows < 1 || s.MaxRows > DatabaseSourceSettings.MaxMaxRows) errors.Add($"最多取回列數要介於 1–{DatabaseSourceSettings.MaxMaxRows:N0}。");
        if (s.Tables.Count + s.Queries.Count > 500) errors.Add("開放的資料表與查詢最多 500 個。");

        var tools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in s.Tables)
        {
            var name = t.Name?.Trim() ?? "";
            var parts = name.Split('.');
            if (name.Length == 0 || parts.Length > 3 || parts.Any(x => x.Length == 0 || x.Length > 128 || x.Any(char.IsControl)))
                errors.Add($"資料表名稱「{name}」格式不正確（寫成 schema.名稱，例如 dbo.Orders）。");
            else if (!tools.Add(name)) errors.Add($"資料表「{name}」重複。");
        }
        foreach (var q in s.Queries)
        {
            var label = string.IsNullOrWhiteSpace(q.Label) ? q.Name : q.Label;
            if (!QueryName().IsMatch(q.Name ?? "")) errors.Add($"查詢「{label}」的識別碼只能用小寫英數與 _（例如 monthly_sales）。");
            else if (!tools.Add(q.Name!)) errors.Add($"查詢識別碼「{q.Name}」和其他查詢或資料表重複。");
            if (SqlSafety.ReadOnlyProblem(q.Sql) is { } problem) errors.Add($"查詢「{label}」：{problem}");
            var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in q.Parameters)
            {
                if (!ParamName().IsMatch(p.Name ?? "")) errors.Add($"查詢「{label}」的參數名稱「{p.Name}」只能用英數與 _，開頭不能是數字。");
                else if (!declared.Add(p.Name!)) errors.Add($"查詢「{label}」的參數「{p.Name}」重複。");
                if (p.Default is { Length: > 0 } d && !DatabaseValues.TryConvert(d, p.Type, out _))
                    errors.Add($"查詢「{label}」的參數「{p.Name}」預設值「{d}」不是{(p.Type == DatabaseParameterType.Date ? "日期（yyyy-MM-dd）" : "數字")}。");
            }
            if (!string.IsNullOrWhiteSpace(q.Sql))
            {
                var used = SqlSafety.ParametersIn(q.Sql, s.Engine);
                var missing = used.Where(u => !declared.Contains(u)).ToList();
                if (missing.Count > 0) errors.Add($"查詢「{label}」用到沒有設定的參數：{string.Join("、", missing)}。");
                var unused = declared.Where(d => !used.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
                if (unused.Count > 0)
                    errors.Add($"查詢「{label}」的參數 {string.Join("、", unused)} 沒有在 SQL 中使用（{(s.Engine == DatabaseEngine.Oracle ? "Oracle 寫成 :名稱" : "SQL Server 寫成 @名稱")}）。");
            }
        }
        return errors;
    }
}

/// <summary>參數值的轉換（文字 → 資料庫的型別）。</summary>
public static class DatabaseValues
{
    public static bool TryConvert(string text, DatabaseParameterType type, out object? value)
    {
        value = null;
        var t = text.Trim();
        switch (type)
        {
            case DatabaseParameterType.Number:
                if (decimal.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n)) { value = n; return true; }
                return false;
            case DatabaseParameterType.Date:
                if (DateTime.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var d)) { value = d; return true; }
                return false;
            default:
                value = text;
                return true;
        }
    }
}
