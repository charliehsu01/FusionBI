using System.Text.Json.Nodes;

namespace FusionBI.Domain.Reports;

/// <summary>
/// 報表規格（宣告式）。LLM 只負責產生它；存檔後每次執行都照規格跑、不經過 LLM，所以結果可重現。
/// </summary>
public sealed class ReportSpec
{
    public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>報表參數（例如日期區間）：dataset 參數用 {{name}}、widget SQL 用 $name 引用。</summary>
    public List<ReportParameter> Parameters { get; set; } = [];

    /// <summary>資料集：每個 = 對某個資料來源（MCP 連線）呼叫一次 tool，結果在 DuckDB 中成為同名資料表。</summary>
    public List<DatasetSpec> Datasets { get; set; } = [];

    /// <summary>報表層級的預設篩選（Power BI「此報表上的篩選」）。</summary>
    public List<FilterSpec> Filters { get; set; } = [];

    public List<ReportPage> Pages { get; set; } = [];

    /// <summary>
    /// 選填：報表內 dataset 之間的關聯（"orders.customer_id" → "customers.customer_id"）。
    /// 未定義時會依語意模型自動推導；用於篩選傳遞。
    /// </summary>
    public List<ReportRelationship> Relationships { get; set; } = [];

    /// <summary>
    /// 手動融合的衍生資料表（Power BI「合併查詢」）：以其他 dataset / 衍生表為來源的 SELECT，
    /// 在 DuckDB 中建成 VIEW，套用篩選後的資料、可被視覺效果直接使用。
    /// </summary>
    public List<DerivedTable> Views { get; set; } = [];

    /// <summary>選填：報表主題（配色盤、背景、卡片、文字顏色等）。未設定時使用預設樣式。</summary>
    public ReportTheme? Theme { get; set; }

    /// <summary>選填：建立報表時填的需求（報告對象、目的、說明、版面風格）。之後新增頁面、請 Copilot 修改時當作背景。</summary>
    public ReportBrief? Brief { get; set; }

    /// <summary>上次儲存的時間（伺服器設定）。用來發現「開啟之後別人已經改過」的情況，避免默默覆蓋。</summary>
    public DateTimeOffset? SavedAt { get; set; }

    /// <summary>擁有者與分享（伺服器管理；存報表時不採用前端送來的值）。</summary>
    public ReportSharing? Access { get; set; }

    /// <summary>目前使用者的權限（只在回應裡出現，不會存檔）。</summary>
    public ReportAccessLevel? MyAccess { get; set; }

    public IEnumerable<WidgetSpec> AllWidgets => Pages.SelectMany(p => p.Widgets);
}

public sealed class ReportRelationship
{
    /// <summary>「多」端欄位，例如 orders.customer_id</summary>
    public string From { get; set; } = "";
    /// <summary>「一」端欄位，例如 customers.customer_id</summary>
    public string To { get; set; } = "";
}

public sealed class DerivedTable
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>單一 SELECT；可引用 datasets 與排在前面的衍生表。</summary>
    public string Sql { get; set; } = "";
    /// <summary>選填：由「合併」畫面建立時保存設定，方便再次編輯（SQL 由此產生）。</summary>
    public MergeDefinition? Merge { get; set; }
}

public sealed class MergeDefinition
{
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";
    /// <summary>inner | left | right | full</summary>
    public string JoinType { get; set; } = "left";
    public List<JoinKey> Keys { get; set; } = [];
    /// <summary>輸出欄位：table.column → alias</summary>
    public List<MergeColumn> Columns { get; set; } = [];
}

public sealed class JoinKey
{
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";
}

public sealed class MergeColumn
{
    /// <summary>left | right</summary>
    public string Side { get; set; } = "left";
    public string Column { get; set; } = "";
    public string Alias { get; set; } = "";
}

/// <summary>不寫 SQL 的視覺效果設定（欄位模式），SQL 由前端依此產生。</summary>
public sealed class VisualQuery
{
    public string Table { get; set; } = "";
    public string? Dimension { get; set; }
    /// <summary>維度是日期時的分組粒度：day | month | quarter | year</summary>
    public string? DateGrain { get; set; }
    public string? Series { get; set; }
    public List<VisualMeasure> Measures { get; set; } = [];
    public int? Limit { get; set; }
    /// <summary>value_desc | value_asc | dimension</summary>
    public string? Sort { get; set; }

    /// <summary>內建組件的欄位模式：角色 → 原始欄位（含彙總方式、日期分組）。</summary>
    public Dictionary<string, RoleBinding>? Roles { get; set; }
}

public sealed class RoleBinding
{
    public string Field { get; set; } = "";
    /// <summary>彙總型角色（例如熱力圖的值）：sum | avg | count | countDistinct | min | max</summary>
    public string? Aggregate { get; set; }
    /// <summary>分組角色是日期時：day | week | weekday | month | quarter | year</summary>
    public string? DateGrain { get; set; }
}

public sealed class VisualMeasure
{
    public string Field { get; set; } = "";
    /// <summary>sum | avg | count | countDistinct | min | max</summary>
    public string Aggregate { get; set; } = "sum";
    public string Alias { get; set; } = "";
}

public sealed class ReportPage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<WidgetSpec> Widgets { get; set; } = [];
}

public sealed class ReportParameter
{
    public string Name { get; set; } = "";
    public ParameterType Type { get; set; } = ParameterType.String;
    public string? Label { get; set; }
    public JsonNode? Default { get; set; }
}

public enum ParameterType { String, Number, Date }

public sealed class DatasetSpec
{
    /// <summary>DuckDB 中的資料表名稱（SQL 識別字）。</summary>
    public string Name { get; set; } = "";

    /// <summary>資料來源連線 id（設定頁中定義的 MCP 連線）。</summary>
    public string Source { get; set; } = "";

    /// <summary>要呼叫的 MCP tool 名稱，例如 Toolbox 的自訂 tool 或 Tableau 的 query-datasource。</summary>
    public string Tool { get; set; } = "";

    /// <summary>tool 參數；任何層級的字串都可用 {{param}} 引用報表參數。</summary>
    public JsonObject Args { get; set; } = new();

    /// <summary>
    /// 資料位置：tool 回傳內容中，要當成資料表的那一層（JSON Pointer，例如 /data/data、/result/detail）。
    /// 省略 = 系統自動找出資料列。回傳裡有好幾組資料、自動拿錯時才需要指定。
    /// </summary>
    public string? DataPath { get; set; }
}

public sealed class WidgetSpec
{
    public string Id { get; set; } = "";
    public WidgetType Type { get; set; } = WidgetType.Table;
    public string Title { get; set; } = "";

    /// <summary>DuckDB SQL（單一 SELECT / WITH）。slicer 可省略，系統會自動產生。</summary>
    public string Sql { get; set; } = "";

    /// <summary>類別軸 / 分組欄位（SQL 輸出欄位名稱）。</summary>
    public string? X { get; set; }

    /// <summary>數值欄位（SQL 輸出欄位名稱）。</summary>
    public List<string>? Y { get; set; }

    /// <summary>依此欄位拆成多條系列（圖例）。</summary>
    public string? Series { get; set; }

    /// <summary>
    /// 交叉篩選對應的來源欄位，格式 "dataset.field"。
    /// 點選圖表上的類別時，會以這個欄位篩選整份報表（Power BI 的 cross-filter）。slicer 也用這個欄位。
    /// </summary>
    public string? Field { get; set; }

    public ValueFormat? Format { get; set; }

    /// <summary>12 欄格線中的寬度。</summary>
    public int Width { get; set; } = 6;

    /// <summary>高度（列數，1 列約 80px）。</summary>
    public int Height { get; set; } = 4;

    /// <summary>選填：欄位模式（不寫 SQL）的設定。</summary>
    public VisualQuery? Query { get; set; }

    /// <summary>HTML 區塊（type = html）的範本：用 {{欄位}}、{{#each rows}} 等語法帶入 SQL 結果。SQL 可省略（純文字說明）。</summary>
    public string? Html { get; set; }

    /// <summary>文字區塊（type = text）的內容：純文字，可換行；可用 {{參數名稱}} 帶入報表參數目前的值（例如期間）。</summary>
    public string? Text { get; set; }

    /// <summary>文字區塊的樣式（字級、粗體、對齊、顏色、背景）。</summary>
    public TextStyle? TextStyle { get; set; }

    /// <summary>
    /// 內建組件（熱力圖、甘特圖…）的欄位對應：角色 → SQL 輸出欄位名稱，例如 { "row": "region", "column": "month", "value": "sales" }。
    /// 可用的角色見 <see cref="VisualComponents"/>。
    /// </summary>
    public Dictionary<string, string>? Roles { get; set; }

    /// <summary>內建組件的專屬設定，例如熱力圖的 scale、甘特圖的 timeUnit。可用的設定見 <see cref="VisualComponents"/>。</summary>
    public JsonObject? Options { get; set; }

    /// <summary>交叉分析篩選器的排列方式、值的順序、單選或複選。</summary>
    public SlicerStyle? SlicerStyle { get; set; }

    /// <summary>選填：標題下方的灰色說明（單位、期間、計算方式），例如「依月統計，單位：萬元」。文字區塊則顯示在主文字下方。</summary>
    public string? Subtitle { get; set; }

    /// <summary>KPI 卡片的樣式：圖示、比較說明、趨勢小圖。</summary>
    public KpiStyle? KpiStyle { get; set; }

    /// <summary>表格的樣式：合併分組欄、轉置、欄位內長條、正負長條、目標燈號、欄標題分組。</summary>
    public TableStyle? TableStyle { get; set; }

    /// <summary>這個視覺效果自己的顯示樣式（外框、配色、圖例、座標軸、資料標籤）；不影響整份報表的主題。</summary>
    public VisualStyle? Style { get; set; }
}

/// <summary>
/// 單一視覺效果的顯示樣式（「樣式」窗格）。每一項都可省略 = 照報表主題 / 預設。
/// 外框（hideTitle、background）適用所有視覺效果；其餘只影響圖表（長條、折線、面積、圓餅、散佈…）。
/// </summary>
public sealed class VisualStyle
{
    public static readonly IReadOnlyList<string> LegendPositions = ["auto", "top", "bottom", "right", "none"];

    /// <summary>隱藏標題列（標題、副標題）。</summary>
    public bool? HideTitle { get; set; }

    /// <summary>卡片底色 #RRGGBB（省略 = 主題卡片色）。</summary>
    public string? Background { get; set; }

    /// <summary>標題文字顏色 #RRGGBB（省略 = 主題文字色）。</summary>
    public string? TitleColor { get; set; }

    /// <summary>副標題文字顏色 #RRGGBB（省略 = 主題的次要文字色）。</summary>
    public string? SubtitleColor { get; set; }

    /// <summary>內文顏色 #RRGGBB：圖表的座標軸、圖例、資料標籤，表格、KPI、交叉篩選器的文字（省略 = 主題文字色）。</summary>
    public string? TextColor { get; set; }

    /// <summary>這張圖的配色（依系列順序），例如 ["#4472C4", "#ED7D31"]；省略 = 主題配色。</summary>
    public List<string>? Colors { get; set; }

    /// <summary>圖例位置：auto（預設）、top、bottom、right、none（隱藏）。</summary>
    public string? Legend { get; set; }

    /// <summary>在長條 / 資料點上顯示數值。</summary>
    public bool? DataLabels { get; set; }

    /// <summary>X 軸標題（橫條圖是數值軸）。</summary>
    public string? XTitle { get; set; }

    /// <summary>Y 軸標題。</summary>
    public string? YTitle { get; set; }

    /// <summary>false = 隱藏數值軸的格線。</summary>
    public bool? GridLines { get; set; }

    /// <summary>折線 / 面積圖：true 平滑曲線、false 直線；省略 = 依報表風格。</summary>
    public bool? Smooth { get; set; }
}

/// <summary>
/// KPI 卡片樣式。KPI 有填 x（時間欄位）且 SQL 回傳多列（依時間排序）時：
/// 最後一列是目前的值、倒數第二列是比較基準（算出漲跌幅），全部的列畫成趨勢小圖。
/// 沒有 x 但 y 有兩個欄位時：第二個欄位當比較基準（例如去年同期）。
/// </summary>
public sealed class KpiStyle
{
    public static readonly IReadOnlyList<string> Icons =
        ["money", "cart", "users", "user", "chart", "trend", "target", "box", "clock", "star", "globe", "percent", "check", "alert", "file", "spark"];
    public static readonly IReadOnlyList<string> Sparklines = ["line", "bar", "none"];

    /// <summary>左上角的圖示（見 Icons）；省略 = 不顯示。</summary>
    public string? Icon { get; set; }

    /// <summary>漲跌幅旁的說明，例如「較上月」「YoY」；省略 = 「較前期」。</summary>
    public string? CompareLabel { get; set; }

    /// <summary>true = 數字越小越好（成本、客訴、延遲）：下降顯示綠色。</summary>
    public bool? Invert { get; set; }

    /// <summary>趨勢小圖：line（預設）、bar、none。</summary>
    public string? Sparkline { get; set; }
}

/// <summary>
/// 表格樣式（企業看板常見的寫法）。全部選填；沒填就是一般表格。
/// </summary>
public sealed class TableStyle
{
    public const int MaxColumns = 40;

    /// <summary>要合併的分組欄（由左到右，例如 ["事業群"]）：連續相同的值只顯示一次、跨列合併，並以分組交錯底色。</summary>
    public List<string>? Merge { get; set; }

    /// <summary>
    /// 轉置：第一欄的值變成欄標題、其餘每個欄位變成一列。
    /// 適合「指標 × 類別」的小矩陣，例如列是 庫存 / 目標燈號 / 週轉天數，欄是各產品類別。
    /// </summary>
    public bool? Transpose { get; set; }

    /// <summary>總計列：true 顯示、false 不顯示；省略 = 沒有設定樣式時自動判斷，有設定樣式時不顯示。</summary>
    public bool? Totals { get; set; }

    /// <summary>個別欄位的顯示方式（依欄位名稱對應 SQL 回傳的欄位）。</summary>
    public List<TableColumnStyle>? Columns { get; set; }
}

/// <summary>表格中一個欄位的顯示方式。</summary>
public sealed class TableColumnStyle
{
    /// <summary>text = 一般文字（預設）；bar = 數字加欄位內長條；diverging = 正負長條（減少往左、增加往右）；status = 燈號圓點。</summary>
    public static readonly IReadOnlyList<string> Displays = ["text", "bar", "diverging", "status"];

    /// <summary>SQL 回傳的欄位名稱。</summary>
    public string Name { get; set; } = "";

    /// <summary>顯示方式（見 Displays）。</summary>
    public string? Display { get; set; }

    /// <summary>
    /// status：要比較的目標欄位。數值超過目標 = 紅、未超過 = 綠、目標或數值空白 = 灰。
    /// 省略時看這個欄位自己的值：正數 = 紅、0 或負數 = 綠；也接受 good / bad / warn / none 等文字。
    /// </summary>
    public string? Target { get; set; }

    /// <summary>true = 數字越大越好：status 改成超過目標為綠；diverging 改成增加為藍（好）、減少為紅。</summary>
    public bool? Invert { get; set; }

    /// <summary>欄標題上方的分組標題（相鄰且相同的會合併），例如兩個期間的欄位都寫「庫存」。</summary>
    public string? Group { get; set; }

    /// <summary>顯示的欄標題（省略 = 欄位名稱）。</summary>
    public string? Label { get; set; }

    /// <summary>true = 不顯示（例如只拿來當 status 目標的欄位）。</summary>
    public bool? Hidden { get; set; }

    /// <summary>
    /// 圖例文字。status：[超過目標, 未超過, 無資料]；diverging：[減少, 增加]。省略用預設的中文說明。
    /// </summary>
    public List<string>? Legend { get; set; }
}

/// <summary>交叉分析篩選器的顯示設定。全部選填。</summary>
public sealed class SlicerStyle
{
    public static readonly string[] Layouts = ["vertical", "horizontal", "dropdown"];
    public static readonly string[] Sorts = ["data", "asc", "desc"];

    /// <summary>vertical = 直式清單（預設）；horizontal = 橫向按鈕（適合放在報表上方一整排）；dropdown = 下拉選單（省空間）。</summary>
    public string? Layout { get; set; }
    /// <summary>值的順序：data = 照查詢結果（預設）；asc = 由小到大 / A→Z；desc = 由大到小 / Z→A。</summary>
    public string? Sort { get; set; }
    /// <summary>true = 一次只能選一個（點別的值會換掉）。</summary>
    public bool? Single { get; set; }
}

public enum WidgetType { Kpi, Table, Bar, Hbar, Stacked, Line, Area, Pie, Donut, Scatter, Slicer, Html, Text, Heatmap, Gantt, Gauge, Barlist }

/// <summary>文字區塊的樣式。所有欄位選填；沒填的用預設（16px、靠左、垂直置中、主題文字色、透明背景）。</summary>
public sealed class TextStyle
{
    public const int MinSize = 10;
    public const int MaxSize = 72;

    /// <summary>字級（px，10–72）。</summary>
    public int? Size { get; set; }
    public bool? Bold { get; set; }
    public bool? Italic { get; set; }
    /// <summary>水平對齊：left、center、right。</summary>
    public string? Align { get; set; }
    /// <summary>垂直對齊：top、middle、bottom。</summary>
    public string? VAlign { get; set; }
    /// <summary>文字顏色（#RRGGBB）；沒填用報表主題的文字色。</summary>
    public string? Color { get; set; }
    /// <summary>背景：沒填 = 透明；"card" = 和其他視覺效果一樣的卡片底色；"accent" = 主題強調色（文字自動變白）；
    /// "soft" = 主題色的淡色漸層加左側色條（適合報表標題列）；或 #RRGGBB。</summary>
    public string? Background { get; set; }
}

public enum ValueFormat { Number, Currency, Percent }

/// <summary>篩選條件，作用在 dataset 的欄位上，會連帶影響所有 JOIN 到它的視覺效果。</summary>
public sealed class FilterSpec
{
    /// <summary>"dataset.field"</summary>
    public string Field { get; set; } = "";
    public FilterOperator Operator { get; set; } = FilterOperator.In;
    public List<JsonNode?> Values { get; set; } = [];
}

public enum FilterOperator { In, NotIn, Between, Gte, Lte, Contains }

public readonly record struct FieldRef(string Dataset, string Column)
{
    public static bool TryParse(string? value, out FieldRef field)
    {
        field = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var dot = value.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == value.Length - 1) return false;
        field = new FieldRef(value[..dot], value[(dot + 1)..]);
        return true;
    }

    public override string ToString() => $"{Dataset}.{Column}";
}

/// <summary>建立報表時的需求說明。</summary>
public sealed class ReportBrief
{
    /// <summary>使用者填的欄位（對象、目的、說明）上限（字元數）。</summary>
    public const int MaxLength = 2000;

    /// <summary>AI 整理出的製作指示上限（字元數）：附參考圖片、欄位多時會比較長。</summary>
    public const int PromptMaxLength = 20000;

    /// <summary>報告對象（例如：業務主管、全體同仁）。</summary>
    public string? Audience { get; set; }

    /// <summary>報告目的（要回答什麼問題、要做什麼決定）。</summary>
    public string? Purpose { get; set; }

    /// <summary>報告說明（補充的重點、範圍、要特別看的東西）。</summary>
    public string? Description { get; set; }

    /// <summary>版面風格（ReportLayouts 的 id）；空白 = 交給 AI 自由編排。</summary>
    public string? LayoutId { get; set; }

    /// <summary>經過 AI 優化後、實際用來產生報表的需求。</summary>
    public string? Prompt { get; set; }

    /// <summary>
    /// 製作指示只是留存紀錄：超過上限時截短，不讓它擋住產生或儲存報表。
    /// </summary>
    public void ClipPrompt()
    {
        if (Prompt is { Length: > PromptMaxLength }) Prompt = Prompt[..PromptMaxLength];
    }
}

/// <summary>
/// 報表主題。顏色一律用 #RGB / #RRGGBB / #RRGGBBAA（會直接放進 CSS，驗證時擋掉其他寫法）。
/// 所有欄位都是選填，沒填的沿用預設樣式。
/// </summary>
public sealed class ReportTheme
{
    /// <summary>圖表系列的配色，依序使用（2–12 色）。</summary>
    public List<string>? Palette { get; set; }

    /// <summary>報表頁面背景色。</summary>
    public string? Background { get; set; }

    /// <summary>視覺效果卡片的背景色。</summary>
    public string? Card { get; set; }

    /// <summary>主要文字（標題、數值）顏色。</summary>
    public string? Text { get; set; }

    /// <summary>強調色：KPI 數值、重點標示。</summary>
    public string? Accent { get; set; }

    /// <summary>卡片圓角（0–24 px）。</summary>
    public int? Radius { get; set; }

    /// <summary>整體風格：modern（預設：柔和陰影、圓角卡片、平滑曲線與漸層）或 classic（較樸素的商業報表樣式）。</summary>
    public string? Look { get; set; }

    public static readonly IReadOnlyList<string> Looks = ["modern", "classic"];

    public bool IsEmpty => (Palette is null || Palette.Count == 0) && Background is null && Card is null && Text is null && Accent is null && Radius is null && Look is null;

    public static bool IsColor(string? value) => value is not null && SpecValidator.Color().IsMatch(value);
}
