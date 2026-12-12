using System.Text.RegularExpressions;

namespace FusionBI.Domain.Reports;

public static partial class SpecValidator
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,62}$")]
    public static partial Regex Identifier();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    public static partial Regex Slug();

    /// <param name="knownSources">已設定的資料來源 id；null 表示不檢查。</param>
    /// <param name="forExecution">
    /// true：只檢查執行必要的部分（編輯中的草稿可以先跑，x / y 未設定的視覺效果由前端自動選欄位）。
    /// false：存檔用的完整檢查。
    /// </param>
    public static IReadOnlyList<string> Validate(ReportSpec spec, ISet<string>? knownSources = null, bool forExecution = false)
    {
        var errors = new List<string>();

        if (!Slug().IsMatch(spec.Id)) errors.Add($"id「{spec.Id}」只能用小寫英數、- 與 _，最長 64 字。");
        if (string.IsNullOrWhiteSpace(spec.Title)) errors.Add("title 不可空白。");

        var paramNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in spec.Parameters)
        {
            if (!Identifier().IsMatch(p.Name)) errors.Add($"參數名稱「{p.Name}」不合法。");
            else if (!paramNames.Add(p.Name)) errors.Add($"參數「{p.Name}」重複。");
        }

        if (spec.Datasets.Count == 0) errors.Add("至少需要一個 dataset。");
        var datasets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in spec.Datasets)
        {
            if (!Identifier().IsMatch(d.Name) || d.Name.StartsWith("__", StringComparison.Ordinal))
                errors.Add($"dataset 名稱「{d.Name}」不合法（需為 SQL 識別字，且不可用 __ 開頭）。");
            else if (!datasets.Add(d.Name)) errors.Add($"dataset「{d.Name}」重複。");

            if (string.IsNullOrWhiteSpace(d.Source)) errors.Add($"dataset「{d.Name}」缺少 source。");
            else if (knownSources is not null && !knownSources.Contains(d.Source))
                errors.Add($"dataset「{d.Name}」的資料來源「{d.Source}」不存在，請到設定頁新增。");
            if (string.IsNullOrWhiteSpace(d.Tool)) errors.Add($"dataset「{d.Name}」缺少 tool。");
        }

        foreach (var v in spec.Views)
        {
            if (!Identifier().IsMatch(v.Name) || v.Name.StartsWith("__", StringComparison.Ordinal))
                errors.Add($"衍生資料表名稱「{v.Name}」不合法。");
            else if (!datasets.Add(v.Name)) errors.Add($"衍生資料表「{v.Name}」與其他資料表同名。");
            if (!SqlGuard.IsSingleSelect(v.Sql)) errors.Add($"衍生資料表「{v.Name}」的 SQL 只能是單一 SELECT / WITH 查詢。");
        }

        foreach (var f in spec.Filters)
            ValidateFieldRef(f.Field, "篩選", datasets, errors);

        if (spec.Pages.Count == 0) errors.Add("至少需要一個頁面。");
        var pageIds = new HashSet<string>(StringComparer.Ordinal);
        var widgetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in spec.Pages)
        {
            if (string.IsNullOrWhiteSpace(page.Id) || !pageIds.Add(page.Id)) errors.Add($"頁面 id「{page.Id}」空白或重複。");
            foreach (var w in page.Widgets) ValidateWidget(w, widgetIds, datasets, errors, forExecution);
        }

        return errors;
    }

    private static void ValidateWidget(WidgetSpec w, HashSet<string> ids, HashSet<string> datasets, List<string> errors, bool forExecution)
    {
        var label = $"視覺效果「{(string.IsNullOrWhiteSpace(w.Title) ? w.Id : w.Title)}」";
        if (string.IsNullOrWhiteSpace(w.Id) || !ids.Add(w.Id)) errors.Add($"{label} 的 id 空白或重複。");

        if (w.Type == WidgetType.Slicer)
        {
            if (!ValidateFieldRef(w.Field, label, datasets, errors) && string.IsNullOrWhiteSpace(w.Field))
                errors.Add($"{label}（slicer）需要 field，例如 \"customers.region\"。");
            if (!string.IsNullOrWhiteSpace(w.Sql) && !SqlGuard.IsSingleSelect(w.Sql))
                errors.Add($"{label} 的 SQL 只能是單一 SELECT / WITH 查詢。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(w.Sql)) errors.Add($"{label} 缺少 SQL。");
            else if (!SqlGuard.IsSingleSelect(w.Sql)) errors.Add($"{label} 的 SQL 只能是單一 SELECT / WITH 查詢。");

            if (!forExecution)
            {
                var needsX = w.Type is not (WidgetType.Kpi or WidgetType.Table);
                if (needsX && string.IsNullOrWhiteSpace(w.X)) errors.Add($"{label} 需要 x 欄位。");
                if (w.Type != WidgetType.Table && (w.Y is null || w.Y.Count == 0)) errors.Add($"{label} 需要至少一個 y 欄位。");
            }
            if (!string.IsNullOrWhiteSpace(w.Field)) ValidateFieldRef(w.Field, label, datasets, errors);
        }

        w.Width = Math.Clamp(w.Width, 1, 12);
        w.Height = Math.Clamp(w.Height, 1, 12);
    }

    private static bool ValidateFieldRef(string? value, string label, HashSet<string> datasets, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!FieldRef.TryParse(value, out var f))
        {
            errors.Add($"{label} 的欄位「{value}」格式應為 dataset.field。");
            return false;
        }
        if (!datasets.Contains(f.Dataset))
        {
            errors.Add($"{label} 的欄位「{value}」引用了不存在的 dataset「{f.Dataset}」。");
            return false;
        }
        return true;
    }
}

public static partial class SqlGuard
{
    [GeneratedRegex(@"^\s*(SELECT|WITH|FROM|VALUES)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StartsWithQuery();

    [GeneratedRegex(@"'(?:[^']|'')*'|""(?:[^""]|"""")*""|--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex LiteralsAndComments();

    /// <summary>只允許單一查詢敘述。（另外 DuckDB 端已關閉外部存取，SQL 只能碰記憶體內的資料表。）</summary>
    public static bool IsSingleSelect(string sql)
    {
        var stripped = LiteralsAndComments().Replace(sql, " ").Trim().TrimEnd(';').Trim();
        return StartsWithQuery().IsMatch(stripped) && !stripped.Contains(';', StringComparison.Ordinal);
    }

    public static string Normalize(string sql) => sql.Trim().TrimEnd(';').Trim();
}
