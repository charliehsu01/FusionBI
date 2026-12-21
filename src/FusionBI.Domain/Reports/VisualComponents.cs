using System.Text.Json.Nodes;

namespace FusionBI.Domain.Reports;

/// <summary>欄位角色的資料種類（給屬性面板挑欄位、給 AI 說明用）。</summary>
public enum RoleKind { Category, Number, Date, Text, Any }

/// <summary>組件設定的種類。</summary>
public enum OptionKind { Enum, Bool, Number, Color }

/// <summary>
/// 組件的一個欄位角色，例如熱力圖的「列」「欄」「值」。widget.roles[角色] = SQL 輸出的欄位名稱。
/// </summary>
/// <param name="Measure">欄位模式下是否要彙總（加總、平均…）；其餘角色在彙總型組件中當作分組。</param>
public sealed record VisualRole(string Name, string Label, RoleKind Kind, bool Required, string Help, bool Measure = false);

/// <summary>組件的一個設定，例如熱力圖的色階。存在 widget.options[名稱]。</summary>
/// <param name="VisibleWhen">只有在另一個設定符合時才顯示，格式 "設定=值"（屬性面板用）。</param>
public sealed record VisualOption(
    string Name, string Label, OptionKind Kind, JsonNode? Default, string Help,
    IReadOnlyList<string>? Values = null, IReadOnlyList<string>? ValueLabels = null,
    double? Min = null, double? Max = null, string? VisibleWhen = null, string Group = "一般");

/// <summary>
/// 內建組件：有自己專屬欄位角色與設定的視覺效果（熱力圖、甘特圖…）。
/// 屬性面板、規格驗證與給 AI 的說明都由這份定義自動產生，新增組件只要在這裡登記並寫好繪圖。
/// </summary>
/// <param name="Aggregates">欄位模式產生 SQL 時是否 GROUP BY（熱力圖要，甘特圖一列就是一個工作，不彙總）。</param>
public sealed record VisualComponent(
    WidgetType Type, string Label, string Description, bool Aggregates,
    IReadOnlyList<VisualRole> Roles, IReadOnlyList<VisualOption> Options,
    int DefaultWidth, int DefaultHeight, string AiHint)
{
    public string Key => Type.ToString().ToLowerInvariant();
    public VisualOption? Option(string name) => Options.FirstOrDefault(o => o.Name == name);
}

public static class VisualComponents
{
    private static JsonNode? V(string s) => JsonValue.Create(s);
    private static JsonNode? V(bool b) => JsonValue.Create(b);
    private static JsonNode? V(double d) => JsonValue.Create(d);

    public static readonly VisualComponent Heatmap = new(
        WidgetType.Heatmap, "熱力圖", "用顏色深淺比較兩個類別交叉的數值，例如「地區 × 月份」的銷售額。", Aggregates: true,
        Roles:
        [
            new("row", "列（縱軸）", RoleKind.Category, true, "每一列是一個類別，例如地區"),
            new("column", "欄（橫軸）", RoleKind.Category, true, "每一欄是一個類別，例如月份、星期"),
            new("value", "值（顏色）", RoleKind.Number, true, "決定格子顏色的數值", Measure: true),
        ],
        Options:
        [
            new("scale", "色階", OptionKind.Enum, V("sequential"), "單色漸層：越大越深；正負兩色：適合成長率、差異（以中間值為界）",
                ["sequential", "diverging"], ["單色漸層", "正負兩色"], Group: "色彩"),
            new("lowColor", "最小值顏色", OptionKind.Color, null, "省略 = 淺灰（單色）或紅色（正負）", Group: "色彩"),
            new("highColor", "最大值顏色", OptionKind.Color, null, "省略 = 主題強調色（單色）或綠色（正負）", Group: "色彩"),
            new("midColor", "中間值顏色", OptionKind.Color, null, "省略 = 白色", VisibleWhen: "scale=diverging", Group: "色彩"),
            new("midpoint", "中間值", OptionKind.Number, V(0), "正負兩色的分界，通常是 0", VisibleWhen: "scale=diverging", Group: "色彩"),
            new("min", "色階最小值", OptionKind.Number, null, "省略 = 依資料自動", Group: "色彩"),
            new("max", "色階最大值", OptionKind.Number, null, "省略 = 依資料自動", Group: "色彩"),
            new("showValues", "格子內顯示數值", OptionKind.Bool, V(true), "格子太多（超過 400 格）時自動隱藏", Group: "顯示"),
            new("showLegend", "顯示色階圖例", OptionKind.Bool, V(true), "", Group: "顯示"),
            new("cellGap", "格子間距", OptionKind.Number, V(2), "px", Min: 0, Max: 8, Group: "顯示"),
            new("rowOrder", "列排序", OptionKind.Enum, V("data"), "",
                ["data", "label", "total_desc", "total_asc"], ["照查詢順序", "依名稱", "合計由大到小", "合計由小到大"], Group: "排序"),
            new("columnOrder", "欄排序", OptionKind.Enum, V("data"), "",
                ["data", "label", "total_desc", "total_asc"], ["照查詢順序", "依名稱", "合計由大到小", "合計由小到大"], Group: "排序"),
            new("filterBy", "點選格子時篩選", OptionKind.Enum, V("row"), "搭配「交叉篩選欄位」：要用列還是欄的值篩選整份報表",
                ["row", "column"], ["列的值", "欄的值"], Group: "互動"),
        ],
        DefaultWidth: 6, DefaultHeight: 4,
        AiHint: "兩個類別交叉比較數值（地區×月份、星期×時段、產品×通路）。SQL 每列一格：列類別、欄類別、彙總值。");

    public static readonly VisualComponent Gantt = new(
        WidgetType.Gantt, "甘特圖", "依開始、結束日期畫出每個工作的時程，可分組、顯示進度、里程碑與相依關係。", Aggregates: false,
        Roles:
        [
            new("task", "工作名稱", RoleKind.Text, true, "每一列一個工作"),
            new("start", "開始日期", RoleKind.Date, true, "日期或日期時間"),
            new("end", "結束日期", RoleKind.Date, false, "只有日期時視為當天結束（含當天）；沒有結束日期的工作畫成里程碑"),
            new("group", "分組 / 泳道", RoleKind.Category, false, "例如專案、部門、負責人；同組排在一起並用同一種顏色"),
            new("progress", "進度", RoleKind.Number, false, "0–1 或 0–100（%）"),
            new("status", "狀態", RoleKind.Category, false, "例如 已完成 / 進行中 / 延遲；可依狀態上色"),
            new("milestone", "里程碑", RoleKind.Any, false, "是（true、1、Y、是）時畫成菱形"),
            new("id", "工作代號", RoleKind.Text, false, "有代號時，相依關係用代號對應"),
            new("dependsOn", "前置工作", RoleKind.Text, false, "前置工作的代號或名稱，多個用逗號分隔；會畫出箭頭"),
        ],
        Options:
        [
            new("timeUnit", "時間刻度", OptionKind.Enum, V("auto"), "",
                ["auto", "day", "week", "month", "quarter"], ["自動", "日", "週", "月", "季"], Group: "時間"),
            new("showToday", "顯示今天", OptionKind.Bool, V(true), "畫一條「今天」的線", Group: "時間"),
            new("colorBy", "上色方式", OptionKind.Enum, V("auto"), "自動：有分組依分組、有狀態依狀態，否則單色",
                ["auto", "group", "status", "single"], ["自動", "依分組", "依狀態", "單色"], Group: "色彩"),
            new("barColor", "長條顏色", OptionKind.Color, null, "省略 = 主題配色的第一色", VisibleWhen: "colorBy=single", Group: "色彩"),
            new("showProgress", "顯示進度", OptionKind.Bool, V(true), "長條中已完成的部分用深色", Group: "顯示"),
            new("showDependencies", "顯示相依箭頭", OptionKind.Bool, V(true), "", Group: "顯示"),
            new("barLabel", "長條上的文字", OptionKind.Enum, V("none"), "",
                ["none", "name", "progress", "dates"], ["不顯示", "工作名稱", "進度 %", "起訖日期"], Group: "顯示"),
            new("sortBy", "排序", OptionKind.Enum, V("start"), "",
                ["start", "group", "data"], ["依開始日期", "依分組，再依開始日期", "照查詢順序"], Group: "排序"),
            new("filterBy", "點選長條時篩選", OptionKind.Enum, V("task"), "搭配「交叉篩選欄位」",
                ["task", "group", "status"], ["工作名稱", "分組", "狀態"], Group: "互動"),
        ],
        DefaultWidth: 12, DefaultHeight: 5,
        AiHint: "專案時程、排程、工單進度。SQL 不彙總，每列一個工作，輸出名稱、開始、結束日期（DATE），可加分組、進度、狀態。");

    public static readonly VisualComponent Gauge = new(
        WidgetType.Gauge, "儀表", "半圓形儀表，看一個數值落在範圍中的哪裡，例如達成率、滿意度、使用率。", Aggregates: true,
        Roles:
        [
            new("value", "數值", RoleKind.Number, true, "指針指向的數值（取第一列）", Measure: true),
            new("target", "目標", RoleKind.Number, false, "在刻度上畫一條目標線", Measure: true),
        ],
        Options:
        [
            new("min", "最小值", OptionKind.Number, V(0), "", Group: "範圍"),
            new("max", "最大值", OptionKind.Number, V(100), "百分比填 100；比率（0–1）填 1", Group: "範圍"),
            new("bands", "色帶", OptionKind.Enum, V("traffic"), "traffic：紅黃綠三段；single：單色進度；reverse：越大越差（綠黃紅）",
                ["traffic", "single", "reverse"], ["紅黃綠", "單色", "綠黃紅"], Group: "色彩"),
            new("low", "低區上限", OptionKind.Number, null, "省略 = 範圍的 1/3", VisibleWhen: "bands=traffic", Group: "色彩"),
            new("high", "高區下限", OptionKind.Number, null, "省略 = 範圍的 2/3", VisibleWhen: "bands=traffic", Group: "色彩"),
            new("color", "顏色", OptionKind.Color, null, "省略 = 主題強調色", VisibleWhen: "bands=single", Group: "色彩"),
            new("label", "數值下方的文字", OptionKind.Enum, V("none"), "", ["none", "target", "range"], ["不顯示", "目標", "範圍"], Group: "顯示"),
        ],
        DefaultWidth: 4, DefaultHeight: 4,
        AiHint: "單一數值相對於範圍或目標的位置：達成率、NPS、滿意度、使用率、毛利率。SQL 回傳一列：數值（可加目標）；百分比用 0–100 並設 max 100。");

    public static readonly VisualComponent Barlist = new(
        WidgetType.Barlist, "排行條", "名稱、數值與細長進度條的清單，適合排行榜、預算分配、各區成長率。比長條圖更精簡好讀。", Aggregates: true,
        Roles:
        [
            new("label", "名稱", RoleKind.Category, true, "每一列一個項目"),
            new("value", "數值", RoleKind.Number, true, "決定排序與進度條長度", Measure: true),
            new("note", "補充說明", RoleKind.Any, false, "顯示在名稱下方的小字，例如占比或變化"),
        ],
        Options:
        [
            new("limit", "最多幾列", OptionKind.Number, V(8), "", Min: 1, Max: 50, Group: "顯示"),
            new("sort", "排序", OptionKind.Enum, V("desc"), "", ["desc", "asc", "data"], ["由大到小", "由小到大", "照查詢順序"], Group: "顯示"),
            new("showRank", "顯示名次", OptionKind.Bool, V(false), "名稱前面加 1、2、3…", Group: "顯示"),
            new("showShare", "顯示占比", OptionKind.Bool, V(false), "數值後面加上占全部的百分比", Group: "顯示"),
            new("colorMode", "顏色", OptionKind.Enum, V("palette"), "palette：每列不同顏色；single：同一色（第一名最深）",
                ["palette", "single"], ["多色", "單色"], Group: "色彩"),
        ],
        DefaultWidth: 4, DefaultHeight: 4,
        AiHint: "排行榜、預算或來源分配、各區成長率（名稱 + 數值 + 進度條），一張卡放 5–10 列。SQL 每列一個項目：名稱、數值（可加補充說明）。");

    public static readonly IReadOnlyList<VisualComponent> All = [Heatmap, Gantt, Gauge, Barlist];

    public static VisualComponent? Find(WidgetType type) => All.FirstOrDefault(c => c.Type == type);

    public static bool IsComponent(WidgetType type) => Find(type) is not null;

    /// <summary>檢查 roles 與 options（不檢查欄位是否存在於查詢結果，那要執行後才知道）。</summary>
    public static void Validate(VisualComponent c, WidgetSpec w, string label, List<string> errors, bool forExecution)
    {
        var roles = w.Roles ?? new Dictionary<string, string>();
        foreach (var name in roles.Keys)
            if (c.Roles.All(r => r.Name != name))
                errors.Add($"{label}（{c.Label}）沒有「{name}」這個欄位角色，可用：{string.Join("、", c.Roles.Select(r => r.Name))}。");
        if (!forExecution)
            foreach (var r in c.Roles.Where(r => r.Required && string.IsNullOrWhiteSpace(roles.GetValueOrDefault(r.Name))))
                errors.Add($"{label}（{c.Label}）需要 roles.{r.Name}（{r.Label}）。");

        if (w.Options is null) return;
        foreach (var (name, value) in w.Options)
        {
            var o = c.Option(name);
            if (o is null)
            {
                errors.Add($"{label}（{c.Label}）沒有「{name}」這個設定，可用：{string.Join("、", c.Options.Select(x => x.Name))}。");
                continue;
            }
            if (value is null) continue;
            var kind = value.GetValueKind();
            var text = kind == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : null;
            var ok = o.Kind switch
            {
                OptionKind.Bool => kind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False,
                OptionKind.Number => kind == System.Text.Json.JsonValueKind.Number
                    && double.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
                    && (o.Min is null || d >= o.Min) && (o.Max is null || d <= o.Max),
                OptionKind.Color => ReportTheme.IsColor(text),
                OptionKind.Enum => text is not null && o.Values!.Contains(text),
                _ => false,
            };
            if (!ok)
                errors.Add($"{label}（{c.Label}）的設定 {name} 值無效：" + o.Kind switch
                {
                    OptionKind.Bool => "需為 true / false。",
                    OptionKind.Number => "需為數字" + (o.Min is not null ? $"（{o.Min}–{o.Max}）" : "") + "。",
                    OptionKind.Color => "需為 #RRGGBB 顏色。",
                    _ => $"只能是 {string.Join("、", o.Values!)}。",
                });
        }
    }

    /// <summary>執行後檢查：roles 指到的欄位都在查詢結果裡。回傳錯誤訊息或 null。</summary>
    public static string? MissingColumns(VisualComponent c, WidgetSpec w, IEnumerable<string> columns)
    {
        var cols = columns.ToHashSet(StringComparer.Ordinal);
        var missing = (w.Roles ?? []).Where(kv => !string.IsNullOrWhiteSpace(kv.Value) && !cols.Contains(kv.Value))
            .Select(kv => $"{kv.Key} → {kv.Value}").ToList();
        return missing.Count == 0 ? null
            : $"{c.Label}的欄位對應找不到：{string.Join("、", missing)}。查詢結果的欄位：{string.Join("、", cols)}（roles 要填 SQL 輸出欄位的別名）。";
    }
}
