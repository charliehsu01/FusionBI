namespace FusionBI.Domain.Reports;

/// <summary>
/// 版面風格的一個位置：放什麼視覺效果、多大、用途是什麼。
/// AI 依序把資料填進每個位置；寬高由版面決定，保證對齊。
/// </summary>
/// <param name="Purpose">這個位置要呈現什麼（給 AI 看的說明，例如「最重要的 KPI」）。</param>
public sealed record LayoutSlot(WidgetType Type, int Width, int Height, string Purpose);

/// <summary>預設的版面風格：一組排好的位置，再加上建議的配色。</summary>
/// <param name="BestFor">適合的報告類型（顯示在選擇畫面）。</param>
/// <param name="Notes">給 AI 的額外做法說明（例如表格樣式怎麼設定）。</param>
public sealed record ReportLayout(string Id, string Name, string Description, string BestFor, IReadOnlyList<LayoutSlot> Slots, ReportTheme? Theme = null, string? Notes = null);

/// <summary>
/// 內建版面風格。每一列的寬度加起來都是 12、同一列高度一致，所以一定整齊。
/// 新增版面時遵守這兩條規則（測試會檢查）。
/// </summary>
public static class ReportLayouts
{
    private static LayoutSlot Header(string purpose = "頁面標題列（柔和底色）：主標題寫主題或結論，subtitle 寫範圍與資料來源") => new(WidgetType.Text, 12, 1, purpose);

    private static ReportTheme Soft(string bg, string accent, params string[] palette) =>
        new() { Background = bg, Card = "#FFFFFF", Text = "#1D2433", Accent = accent, Palette = [.. palette], Radius = 14 };

    public static readonly IReadOnlyList<ReportLayout> All =
    [
        new("executive", "經營總覽",
            "標題列下 4 張帶漲跌與趨勢小圖的 KPI，主趨勢搭配占比甜甜圈，再用排行條、比較圖與目標儀表拆解，明細放最後。資訊完整又有層次。",
            "給主管的月報、季報、營運儀表板",
            [
                Header(),
                new(WidgetType.Kpi, 3, 2, "最重要的指標（例如本月營收，含漲跌與趨勢）"),
                new(WidgetType.Kpi, 3, 2, "第二重要的指標（例如毛利率）"),
                new(WidgetType.Kpi, 3, 2, "數量類指標（例如訂單數，長條趨勢）"),
                new(WidgetType.Kpi, 3, 2, "效率或平均類指標（例如客單價）"),
                new(WidgetType.Area, 8, 4, "主要指標隨時間的趨勢（1–2 個指標，漸層面積）"),
                new(WidgetType.Donut, 4, 4, "主要指標的組成占比（6 類以內，中間顯示合計）"),
                new(WidgetType.Barlist, 4, 4, "排行榜（前 8 名，顯示名次）"),
                new(WidgetType.Bar, 4, 4, "另一個維度的比較"),
                new(WidgetType.Gauge, 4, 4, "關鍵比率對目標（例如毛利率對目標）"),
                new(WidgetType.Table, 12, 4, "重點明細（前 20 筆，依重要性排序）"),
            ],
            Soft("#F4F6FB", "#4F46E5", "#4F6BED", "#45B5A4", "#F2B544", "#E8744A", "#8E6CE8", "#3FA7E0")),

        new("trend", "趨勢追蹤",
            "可篩選的時間趨勢報表：篩選器與 3 張 KPI 同列，中間一張大面積趨勢圖，下方拆成分組趨勢與組成變化，明細放最後。",
            "週報、月報、追蹤成長或季節性",
            [
                Header("頁面標題列（柔和底色）：說明追蹤的指標與期間"),
                new(WidgetType.Slicer, 3, 2, "主要類別篩選（例如區域或產品線）"),
                new(WidgetType.Kpi, 3, 2, "本期主要指標（含漲跌與趨勢）"),
                new(WidgetType.Kpi, 3, 2, "第二個指標"),
                new(WidgetType.Kpi, 3, 2, "期間累計或平均"),
                new(WidgetType.Area, 12, 4, "主要指標的時間趨勢（大圖，漸層面積）"),
                new(WidgetType.Line, 6, 4, "依類別分組的趨勢（3–5 條線）"),
                new(WidgetType.Stacked, 6, 4, "各期的組成變化（堆疊）"),
                new(WidgetType.Table, 12, 4, "各期明細"),
            ],
            Soft("#F2F7F6", "#0F8A7A", "#0F8A7A", "#45B5A4", "#F2B544", "#5B7BD5", "#E8744A", "#9C8ADE")),

        new("ranking", "排行比較",
            "聚焦在「誰最好、誰最差」：3 張 KPI 後，左邊大型排行條、右邊占比與比較，最後是完整排名表。",
            "業績排名、產品 / 客戶 / 門市比較",
            [
                Header("頁面標題列（柔和底色）：說明比較的對象與依據"),
                new(WidgetType.Kpi, 4, 2, "整體總量（含漲跌與趨勢）"),
                new(WidgetType.Kpi, 4, 2, "第一名的數值或占比"),
                new(WidgetType.Kpi, 4, 2, "比較對象的數量"),
                new(WidgetType.Barlist, 7, 6, "排行榜（前 10 名，顯示名次與占比）"),
                new(WidgetType.Donut, 5, 3, "前幾名的占比（其餘合併為其他）"),
                new(WidgetType.Bar, 5, 3, "第二個比較維度"),
                new(WidgetType.Table, 12, 4, "完整排名表（含排名、數值、占比）"),
            ],
            Soft("#FBF7F8", "#D6336C", "#D6336C", "#7C3AED", "#F59E0B", "#3B82F6", "#10B981", "#EF4444")),

        new("matrix", "交叉分析",
            "兩個維度交叉看：熱力圖找出熱點，旁邊排行條補充，下方用比較圖與關聯圖拆開看。",
            "區域 × 月份、產品 × 通路、時段分析",
            [
                Header("頁面標題列（柔和底色）：說明交叉的兩個維度"),
                new(WidgetType.Kpi, 3, 2, "主要指標（含漲跌與趨勢）"),
                new(WidgetType.Kpi, 3, 2, "最高的組合"),
                new(WidgetType.Kpi, 3, 2, "第二個指標"),
                new(WidgetType.Kpi, 3, 2, "平均或比率"),
                new(WidgetType.Heatmap, 8, 5, "兩個維度交叉的熱力圖"),
                new(WidgetType.Barlist, 4, 5, "第一個維度的排名"),
                new(WidgetType.Bar, 6, 4, "第二個維度的比較"),
                new(WidgetType.Scatter, 6, 4, "兩個指標的關聯（每個點是一個類別）"),
            ],
            Soft("#F7F5FC", "#6D5BD0", "#6D5BD0", "#9B8AFB", "#F6B44C", "#53B9AB", "#E6798A", "#3FA7E0")),

        new("project", "專案進度",
            "專案 / 排程類資料：上方進度指標與完成率儀表，中間甘特圖看時程，下方看各狀態分布與待辦明細。",
            "專案追蹤、排程、工作進度",
            [
                Header("頁面標題列（柔和底色）：說明專案範圍與時間"),
                new(WidgetType.Kpi, 3, 2, "工作總數"),
                new(WidgetType.Kpi, 3, 2, "進行中"),
                new(WidgetType.Kpi, 3, 2, "延遲或風險數（越少越好）"),
                new(WidgetType.Kpi, 3, 2, "平均進度"),
                new(WidgetType.Gantt, 12, 6, "工作時程甘特圖"),
                new(WidgetType.Gauge, 4, 4, "整體完成率（對目標）"),
                new(WidgetType.Stacked, 4, 4, "各負責人 / 階段的狀態分布"),
                new(WidgetType.Barlist, 4, 4, "待辦最多的負責人"),
            ],
            Soft("#F5F7FA", "#2563EB", "#2563EB", "#16A34A", "#F59E0B", "#EA580C", "#DC2626", "#64748B")),

        new("brief", "精簡摘要",
            "一頁看完：大標題下 3 張重點 KPI，用分段標題帶出兩個重點，每個重點配一張主圖與一張輔助圖。",
            "給高層的一頁摘要、簡報用、手機閱讀",
            [
                Header("報告標題列（柔和底色）：主標題一句話說出結論"),
                new(WidgetType.Kpi, 4, 2, "最重要的數字（含漲跌與趨勢）"),
                new(WidgetType.Kpi, 4, 2, "第二重要的數字"),
                new(WidgetType.Kpi, 4, 2, "第三重要的數字"),
                new(WidgetType.Text, 12, 1, "分段標題：重點一（卡片底色、粗體）"),
                new(WidgetType.Area, 8, 4, "支撐重點一的主圖"),
                new(WidgetType.Gauge, 4, 4, "重點一的關鍵比率"),
                new(WidgetType.Text, 12, 1, "分段標題：重點二（卡片底色、粗體）"),
                new(WidgetType.Barlist, 6, 4, "支撐重點二的排行（前 8 名）"),
                new(WidgetType.Donut, 6, 4, "重點二的組成"),
            ],
            Soft("#FBF8F4", "#EA6A1F", "#F08A24", "#6366F1", "#14B8A6", "#EC4899", "#EAB308", "#64748B")),

        new("operations", "營運監控看板",
            "企業內部常見的監控看板：灰色標題列、細框直角的面板。上方兩張核心指標的月趨勢折線，接著目標燈號矩陣與年度比較，下方是依分組合併的兩期比較表（灰色長條 + 紅藍增減）與目標燈號表。",
            "庫存、產能、良率、費用等要對目標追蹤的月報；工廠與營運單位的監控看板",
            [
                Header("頁面標題列（灰色橫條）：text 寫看板名稱，subtitle 寫資料月份（例如「資料月份：2026/11」）"),
                new(WidgetType.Line, 6, 4, "第一個核心指標的月趨勢（實際值一條折線，最近 12–13 期，標題例如「庫存趨勢」）"),
                new(WidgetType.Line, 6, 4, "第二個核心指標的月趨勢（實際值一條折線）"),
                new(WidgetType.Table, 6, 4, "目標燈號矩陣：SQL 一列一個類別，tableStyle.transpose true，列依序是 指標A 實際值、指標A 燈號、指標B 實際值、指標B 燈號"),
                new(WidgetType.Line, 6, 4, "年度比較：x = 月份（01–12）、series = 年度，近 3 年各一條線"),
                new(WidgetType.Table, 12, 6, "依分組的兩期比較表：merge 分組欄，兩個期間的數值 display bar，最右邊是增減量 display diverging"),
                new(WidgetType.Table, 6, 6, "依分組的目標燈號表：merge 分組欄，實際值加上燈號"),
                new(WidgetType.Table, 6, 6, "依分組的目標差距：merge 分組欄，差距（實際 − 目標）display diverging"),
            ],
            new ReportTheme
            {
                Look = "classic", Background = "#FFFFFF", Card = "#F7F7F7", Text = "#3A3A3A", Accent = "#4472C4", Radius = 0,
                Palette = ["#5B9B47", "#4472C4", "#9E9AC8", "#ED7D31", "#A5A5A5", "#FFC000"],
            },
            """
            這個版面一定要用 tableStyle 做出監控表的樣子（欄位名稱要和 SQL 的別名一致）：
            - 目標燈號矩陣：SQL 一列一個類別，例如
              SELECT 類別, 庫存, 庫存 AS 庫存燈號, 庫存目標, 週轉天數, 週轉天數 AS 週轉燈號, 週轉目標 FROM … ORDER BY …
              tableStyle {"transpose": true, "columns": [
                {"name": "庫存燈號", "display": "status", "target": "庫存目標", "label": "目標"},
                {"name": "庫存目標", "hidden": true},
                {"name": "週轉燈號", "display": "status", "target": "週轉目標", "label": "目標"},
                {"name": "週轉目標", "hidden": true}]}
              沒有目標資料時，燈號用「實際 − 去年同期」這類差值（正數紅燈），不要寫 target。
            - 兩期比較表：SQL 依 分組欄、項目 排序，回傳 分組欄、項目、上期、本期、增減（本期 − 上期）…；
              tableStyle {"merge": ["分組欄"], "columns": [
                {"name": "上期", "display": "bar", "group": "庫存", "label": "2026/10"},
                {"name": "本期", "display": "bar", "group": "庫存", "label": "2026/11"},
                {"name": "增減", "display": "diverging", "label": "庫存增減", "legend": ["減少", "增加"]}]}
              label 寫實際的期間；有第二個指標時也一樣用 group 分組。
            - 目標燈號表：merge 分組欄，實際值 display bar，燈號欄 display status + target，目標欄 hidden。
            - 目標差距表：merge 分組欄，差距 display diverging（越大越好的指標填 invert true）。
            - 折線圖不用 subtitle 以外的裝飾；年度比較用 series = 年度。標題列 textStyle background "soft"。
            """),
    ];

    public static ReportLayout? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>可互相替換的視覺效果（資料不適合時，AI 可以在同一組裡換）。</summary>
    public static bool Compatible(WidgetType slot, WidgetType actual) => slot == actual || Family(slot) == Family(actual);

    private static int Family(WidgetType t) => t switch
    {
        WidgetType.Bar or WidgetType.Hbar or WidgetType.Stacked or WidgetType.Barlist => 1,
        WidgetType.Line or WidgetType.Area => 2,
        WidgetType.Pie or WidgetType.Donut => 3,
        WidgetType.Kpi or WidgetType.Gauge => 4,
        WidgetType.Table => 5,
        WidgetType.Text => 6,
        WidgetType.Slicer => 7,
        _ => 100 + (int)t,
    };

    /// <summary>
    /// 把頁面套上版面：數量與類型都對得上時，照位置設定寬高並回傳 null；對不上時回傳要 AI 修正的說明。
    /// </summary>
    public static string? Apply(ReportLayout layout, ReportPage page)
    {
        var slots = layout.Slots;
        if (page.Widgets.Count != slots.Count)
            return $"頁面「{page.Name}」要依「{layout.Name}」版面排 {slots.Count} 個視覺效果（目前 {page.Widgets.Count} 個），依序為：{Describe(layout)}";
        for (var i = 0; i < slots.Count; i++)
            if (!Compatible(slots[i].Type, page.Widgets[i].Type))
                return $"頁面「{page.Name}」第 {i + 1} 個位置應該是 {Name(slots[i].Type)}（{slots[i].Purpose}），目前是 {Name(page.Widgets[i].Type)}。版面依序為：{Describe(layout)}";
        for (var i = 0; i < slots.Count; i++)
        {
            page.Widgets[i].Width = slots[i].Width;
            page.Widgets[i].Height = slots[i].Height;
        }
        return null;
    }

    public static string Describe(ReportLayout layout) =>
        string.Join("；", layout.Slots.Select((s, i) => $"{i + 1}. {Name(s.Type)} 寬{s.Width}×高{s.Height}：{s.Purpose}"));

    private static string Name(WidgetType t) => t.ToString().ToLowerInvariant();
}

/// <summary>
/// 版面整理：讓頁面沒有空洞（每一列排滿 12 欄、高度對齊），視覺效果上下左右都對齊。
/// 判斷方式和畫面一樣模擬 CSS grid 的自動排列，所以「左邊一張高圖、右邊疊兩張」這種排法也算整齊。
/// 有空洞時才整理：依序分列、每列排滿、同列等高。不改順序。
/// </summary>
public static class LayoutTidy
{
    public const int Columns = 12;

    public static void Apply(ReportPage page)
    {
        foreach (var w in page.Widgets)
        {
            w.Width = Math.Clamp(w.Width, 1, Columns);
            w.Height = Math.Clamp(w.Height, 1, 12);
        }
        if (IsTidy(page)) return;
        foreach (var row in Rows(page.Widgets))
        {
            var sum = row.Sum(w => w.Width);
            if (sum < Columns) Stretch(row, sum);
            var height = row.Max(w => w.Height);
            foreach (var w in row) w.Height = height;
        }
    }

    /// <summary>頁面是否整齊：照畫面的排法放好後，佔用範圍內沒有空格。</summary>
    public static bool IsTidy(ReportPage page) => Holes(page.Widgets.Select(w => (Math.Clamp(w.Width, 1, Columns), Math.Clamp(w.Height, 1, 12))).ToList()) == 0;

    /// <summary>
    /// 模擬 CSS grid（grid-template-columns: repeat(12)、grid-auto-flow: row）的自動排列，回傳空格數。
    /// 排列游標只往前走：每個視覺效果從游標位置開始找第一個放得下的地方。
    /// </summary>
    public static int Holes(IReadOnlyList<(int Width, int Height)> items)
    {
        var used = new List<bool[]>();
        bool Free(int r, int c, int w, int h)
        {
            for (var y = r; y < r + h; y++)
            {
                if (y >= used.Count) return true;
                for (var x = c; x < c + w; x++) if (used[y][x]) return false;
            }
            return true;
        }
        int row = 0, col = 0;
        foreach (var (w, h) in items)
        {
            while (true)
            {
                if (col + w > Columns) { row++; col = 0; continue; }
                if (Free(row, col, w, h)) break;
                col++;
            }
            while (used.Count < row + h) used.Add(new bool[Columns]);
            for (var y = row; y < row + h; y++)
                for (var x = col; x < col + w; x++) used[y][x] = true;
            col += w;
        }
        return used.Sum(r => r.Count(x => !x));
    }

    /// <summary>依目前寬度把視覺效果分成列（放得下就接在同一列）。</summary>
    public static List<List<WidgetSpec>> Rows(IEnumerable<WidgetSpec> widgets)
    {
        var rows = new List<List<WidgetSpec>>();
        var current = new List<WidgetSpec>();
        var used = 0;
        foreach (var w in widgets)
        {
            if (used + w.Width > Columns && current.Count > 0)
            {
                rows.Add(current);
                current = [];
                used = 0;
            }
            current.Add(w);
            used += w.Width;
        }
        if (current.Count > 0) rows.Add(current);
        return rows;
    }

    /// <summary>這一列沒排滿：依比例放寬，最後一個補齊零頭。</summary>
    private static void Stretch(List<WidgetSpec> row, int sum)
    {
        var total = 0;
        for (var i = 0; i < row.Count; i++)
        {
            var w = i == row.Count - 1 ? Columns - total : Math.Max(1, (int)Math.Round(row[i].Width * (double)Columns / sum));
            row[i].Width = w;
            total += w;
        }
        // 四捨五入讓最後一個變成 0 或負數時，從最寬的那個借
        while (row[^1].Width < 1)
        {
            var widest = row.Take(row.Count - 1).MaxBy(x => x.Width)!;
            widest.Width--;
            row[^1].Width++;
        }
    }
}
