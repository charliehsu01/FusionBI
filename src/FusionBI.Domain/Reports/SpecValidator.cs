using System.Text.RegularExpressions;

namespace FusionBI.Domain.Reports;

public static partial class SpecValidator
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,62}$")]
    public static partial Regex Identifier();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    public static partial Regex Slug();

    [GeneratedRegex("^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    public static partial Regex Color();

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

        if (spec.Theme is { } theme) ValidateTheme(theme, errors);
        if (spec.Brief is { } brief)
        {
            if (new[] { brief.Audience, brief.Purpose, brief.Description }.Any(x => x?.Length > ReportBrief.MaxLength))
                errors.Add($"報表需求的對象、目的或說明太長（每一欄最多 {ReportBrief.MaxLength} 字）。");
            if (brief.Prompt?.Length > ReportBrief.PromptMaxLength)
                errors.Add($"報表的製作指示太長（最多 {ReportBrief.PromptMaxLength} 字）。");
            if (!string.IsNullOrWhiteSpace(brief.LayoutId) && ReportLayouts.Find(brief.LayoutId) is null)
                errors.Add($"找不到版面風格「{brief.LayoutId}」。");
        }

        if (spec.Datasets.Count == 0) errors.Add("至少需要一個 dataset。");
        var datasets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in spec.Datasets)
        {
            if (!Identifier().IsMatch(d.Name) || d.Name.StartsWith("__", StringComparison.Ordinal))
                errors.Add($"dataset 名稱「{d.Name}」不合法（需為 SQL 識別字，且不可用 __ 開頭）。");
            else if (!datasets.Add(d.Name)) errors.Add($"dataset「{d.Name}」重複。");

            if (string.IsNullOrWhiteSpace(d.Source)) errors.Add($"dataset「{d.Name}」缺少 source。");
            // 上傳的 CSV / Excel 是內建的資料來源（不在設定頁的連線清單裡）
            else if (knownSources is not null && d.Source != Uploads.UploadSource.Id && d.Source != Sources.PlatformSource.Id && !knownSources.Contains(d.Source))
                errors.Add($"dataset「{d.Name}」的資料來源「{d.Source}」不存在，請到設定頁新增。");
            if (string.IsNullOrWhiteSpace(d.Tool)) errors.Add($"dataset「{d.Name}」缺少 tool。");
            if (!string.IsNullOrWhiteSpace(d.DataPath) && !d.DataPath.StartsWith('/'))
                errors.Add($"dataset「{d.Name}」的資料位置「{d.DataPath}」格式錯誤：要以 / 開頭，例如 /data/data。");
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

    private static void ValidateTableStyle(TableStyle ts, string label, List<string> errors)
    {
        if (ts.Merge is { Count: > 5 }) errors.Add($"{label} 最多合併 5 個分組欄。");
        if (ts.Columns is not { } cols) return;
        if (cols.Count > TableStyle.MaxColumns) errors.Add($"{label} 的欄位樣式太多（最多 {TableStyle.MaxColumns} 個）。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cols)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) { errors.Add($"{label} 有欄位樣式沒有填欄位名稱（name）。"); continue; }
            if (!seen.Add(c.Name)) errors.Add($"{label} 的欄位「{c.Name}」樣式重複。");
            if (c.Display is not null && !TableColumnStyle.Displays.Contains(c.Display))
                errors.Add($"{label} 的欄位「{c.Name}」顯示方式只能是 {string.Join("、", TableColumnStyle.Displays)}。");
            if (c.Target is not null && c.Display != "status") errors.Add($"{label} 的欄位「{c.Name}」只有 display = status 才能設定 target。");
            if (c.Label?.Length > 60 || c.Group?.Length > 60) errors.Add($"{label} 的欄位「{c.Name}」標題太長（最多 60 字）。");
            if (c.Legend is { } lg && (lg.Count > 3 || lg.Any(x => x is null || x.Length > 30)))
                errors.Add($"{label} 的欄位「{c.Name}」圖例最多 3 項、每項 30 字以內。");
        }
    }

    private static void ValidateVisualStyle(VisualStyle s, string label, List<string> errors)
    {
        static bool Hex(string v) => HexColorPattern().IsMatch(v);
        if (s.Background is { Length: > 0 } bg && !Hex(bg)) errors.Add($"{label} 的底色「{bg}」不是 #RRGGBB 色碼。");
        foreach (var (name, value) in new[] { ("標題顏色", s.TitleColor), ("副標題顏色", s.SubtitleColor), ("內文顏色", s.TextColor) })
            if (value is { Length: > 0 } v && !Hex(v)) errors.Add($"{label} 的{name}「{v}」不是 #RRGGBB 色碼。");
        if (s.Colors is { } colors)
        {
            if (colors.Count > 20) errors.Add($"{label} 的配色最多 20 個顏色。");
            foreach (var c in colors.Where(c => !Hex(c ?? ""))) errors.Add($"{label} 的配色「{c}」不是 #RRGGBB 色碼。");
        }
        if (s.Legend is not null && !VisualStyle.LegendPositions.Contains(s.Legend))
            errors.Add($"{label} 的圖例位置只能是 {string.Join("、", VisualStyle.LegendPositions)}。");
        if (s.XTitle?.Length > 60 || s.YTitle?.Length > 60) errors.Add($"{label} 的座標軸標題太長（最多 60 字）。");
    }

    [GeneratedRegex(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexColorPattern();

    private static void ValidateWidget(WidgetSpec w, HashSet<string> ids, HashSet<string> datasets, List<string> errors, bool forExecution)
    {
        var label = $"視覺效果「{(string.IsNullOrWhiteSpace(w.Title) ? w.Id : w.Title)}」";
        if (string.IsNullOrWhiteSpace(w.Id) || !ids.Add(w.Id)) errors.Add($"{label} 的 id 空白或重複。");

        if (w.Subtitle?.Length > 200) errors.Add($"{label} 的副標題太長（最多 200 字）。");
        if (w.KpiStyle is { } ks)
        {
            if (ks.Icon is not null && !KpiStyle.Icons.Contains(ks.Icon)) errors.Add($"{label} 的圖示「{ks.Icon}」不存在，可用：{string.Join("、", KpiStyle.Icons)}。");
            if (ks.Sparkline is not null && !KpiStyle.Sparklines.Contains(ks.Sparkline)) errors.Add($"{label} 的趨勢小圖只能是 {string.Join("、", KpiStyle.Sparklines)}。");
            if (ks.CompareLabel?.Length > 30) errors.Add($"{label} 的比較說明太長（最多 30 字）。");
        }
        if (w.TableStyle is { } tableStyle) ValidateTableStyle(tableStyle, label, errors);
        if (w.Style is { } style) ValidateVisualStyle(style, label, errors);
        if (w.SlicerStyle is { } ss)
        {
            if (ss.Layout is not null && !SlicerStyle.Layouts.Contains(ss.Layout)) errors.Add($"{label} 的排列方式只能是 {string.Join("、", SlicerStyle.Layouts)}。");
            if (ss.Sort is not null && !SlicerStyle.Sorts.Contains(ss.Sort)) errors.Add($"{label} 的排序只能是 {string.Join("、", SlicerStyle.Sorts)}。");
        }

        if (w.Type == WidgetType.Text)
        {
            if ((w.Text?.Length ?? 0) > 5000) errors.Add($"{label}（文字）內容不能超過 5000 字。");
            if (w.TextStyle is { } ts)
            {
                if (ts.Size is < TextStyle.MinSize or > TextStyle.MaxSize) errors.Add($"{label} 的字級需介於 {TextStyle.MinSize}–{TextStyle.MaxSize}。");
                if (ts.Align is not (null or "left" or "center" or "right")) errors.Add($"{label} 的對齊方式只能是 left、center、right。");
                if (ts.VAlign is not (null or "top" or "middle" or "bottom")) errors.Add($"{label} 的垂直對齊只能是 top、middle、bottom。");
                if (ts.Color is not null && !ReportTheme.IsColor(ts.Color)) errors.Add($"{label} 的文字顏色「{ts.Color}」不是有效的顏色（請用 #RRGGBB）。");
                if (ts.Background is not (null or "card" or "accent" or "soft") && !ReportTheme.IsColor(ts.Background))
                    errors.Add($"{label} 的背景「{ts.Background}」無效（可用 card、accent、soft 或 #RRGGBB）。");
            }
        }
        else if (w.Type == WidgetType.Html)
        {
            if (string.IsNullOrWhiteSpace(w.Html)) errors.Add($"{label}（HTML 區塊）缺少 html 範本。");
            if (!string.IsNullOrWhiteSpace(w.Sql) && !SqlGuard.IsSingleSelect(w.Sql))
                errors.Add($"{label} 的 SQL 只能是單一 SELECT / WITH 查詢。");
        }
        else if (w.Type == WidgetType.Slicer)
        {
            if (!ValidateFieldRef(w.Field, label, datasets, errors) && string.IsNullOrWhiteSpace(w.Field))
                errors.Add($"{label}（slicer）需要 field，例如 \"customers.region\"。");
            if (!string.IsNullOrWhiteSpace(w.Sql) && !SqlGuard.IsSingleSelect(w.Sql))
                errors.Add($"{label} 的 SQL 只能是單一 SELECT / WITH 查詢。");
        }
        else if (VisualComponents.Find(w.Type) is { } component)
        {
            if (string.IsNullOrWhiteSpace(w.Sql)) errors.Add($"{label} 缺少 SQL。");
            else if (!SqlGuard.IsSingleSelect(w.Sql)) errors.Add($"{label} 的 SQL 只能是單一 SELECT / WITH 查詢。");
            VisualComponents.Validate(component, w, label, errors, forExecution);
            if (!string.IsNullOrWhiteSpace(w.Field)) ValidateFieldRef(w.Field, label, datasets, errors);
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

    private static void ValidateTheme(ReportTheme theme, List<string> errors)
    {
        void Check(string? value, string label)
        {
            if (value is not null && !ReportTheme.IsColor(value)) errors.Add($"主題的{label}「{value}」不是有效的顏色（請用 #RRGGBB）。");
        }
        Check(theme.Background, "背景色");
        if (theme.Look is not null && !ReportTheme.Looks.Contains(theme.Look)) errors.Add($"主題風格只能是 {string.Join("、", ReportTheme.Looks)}。");
        Check(theme.Card, "卡片顏色");
        Check(theme.Text, "文字顏色");
        Check(theme.Accent, "強調色");
        if (theme.Palette is { } palette)
        {
            if (palette.Count > 12) errors.Add("主題配色最多 12 色。");
            foreach (var c in palette) Check(c, "配色");
        }
        if (theme.Radius is < 0 or > 24) errors.Add("主題圓角需介於 0–24。");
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
