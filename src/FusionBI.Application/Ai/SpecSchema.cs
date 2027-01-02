using System.Text.Json.Nodes;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Ai;

/// <summary>給 LLM 的 JSON Schema 與共用提示詞片段。</summary>
internal static class SpecSchema
{
    public const string VisualTypes = "kpi | table | bar | hbar | stacked | line | area | pie | donut | scatter | heatmap | gantt | gauge | barlist | slicer | html | text";

    /// <summary>HTML 區塊的範本語法說明（給 LLM）。</summary>
    public const string HtmlHelp =
        "type = html 時必填：HTML 範本，用 SQL 結果填入。語法：{{欄位}}（第一列的值）、{{欄位 | currency|number|int|percent|date}}、" +
        "{{sum 欄位}} {{avg 欄位}} {{max 欄位}} {{min 欄位}} {{count}}、{{#each rows limit=10}}…{{@number}}…{{/each}}（逐列）、" +
        "{{pct 欄位}}（該列占最大值的百分比，畫長條：<div class=\"bar\"><span style=\"width:{{pct 欄位}}%\"></span></div>）、" +
        "{{#if 欄位 > 0}}…{{else}}…{{/if}}（右邊也可以是另一個欄位，例如 {{#if 本期 >= 上期}}）、{{比率欄位 | ratio}}（0–1 轉 0–100，給進度條寬度用）。" +
        "可用樣式 class：card、kpi（.label/.value）、grid-2/3/4、row、big、muted、small、up、down、badge green/red/amber/blue、dot green/red/amber、" +
        "bar（水平長條，bar lg 較粗）、banner（強調色橫幅）、timeline（時間軸，每個子 div 一個節點）、heat（熱度格子，grid-template-columns 用 style 設定，" +
        "格子背景 style=\"background:color-mix(in srgb, var(--fb-accent,#118DFF) {{pct 欄位}}%, #F3F2F1)\"）、" +
        "cols（HTML 直條圖：<div class=\"cols\">{{#each rows}}<div class=\"col\"><div class=\"v\">{{值 | int}}</div><div class=\"track\"><span style=\"height:{{pct 值}}%\"></span></div><div class=\"l\">{{名稱}}</div></div>{{/each}}</div>）。" +
        "也可以寫 style 屬性；報表主題的顏色可用 var(--fb-accent)、var(--fb-text)、var(--fb-card)、var(--fb-c1)…var(--fb-c12)。" +
        "不能用 script；長條、直條、排名、進度、KPI 卡、燈號、熱度、時間軸、說明文字都能做（折線趨勢與散佈圖做不到）。SQL 可省略（純文字）。";

    /// <summary>內建組件（熱力圖、甘特圖…）的說明，由組件登錄表產生。</summary>
    public static string ComponentHelp()
    {
        static string Def(JsonNode? d) => d is null ? "" : $"，預設 {d.ToJsonString()}";
        var sb = new System.Text.StringBuilder("內建組件：x / y / series 不用填，改填 roles（角色 → SQL 輸出欄位的別名）與 options（選填，省略用預設）。\n");
        foreach (var c in VisualComponents.All)
        {
            sb.Append($"- type = {c.Key}（{c.Label}）：{c.AiHint}\n  roles：");
            sb.Append(string.Join("、", c.Roles.Select(r => $"{r.Name}{(r.Required ? "（必填）" : "")}= {r.Label}：{r.Help}")));
            sb.Append("\n  options：");
            sb.Append(string.Join("、", c.Options.Select(o => o.Name + " " + o.Kind switch
            {
                OptionKind.Enum => $"({string.Join("|", o.Values!)}{Def(o.Default)})",
                OptionKind.Bool => $"(true|false{Def(o.Default)})",
                OptionKind.Number => $"(數字{(o.Min is not null ? $" {o.Min}–{o.Max}" : "")}{Def(o.Default)})",
                _ => "(#RRGGBB)",
            } + $" {o.Label}")));
            sb.Append($"\n  建議大小 width {c.DefaultWidth}、height {c.DefaultHeight}。\n");
        }
        return sb.ToString();
    }

    public static JsonObject Dataset() => Obj(
        ("name", Str("DuckDB 資料表名稱（小寫英文、底線），widget SQL 用它")),
        ("source", Str("資料來源 id（見目錄中的 `source`）")),
        ("tool", Str("要呼叫的 tool（見目錄中的 tool）")),
        ("args", new JsonObject { ["type"] = "object", ["description"] = "tool 參數；可用 \"{{param}}\" 代入報表參數" }),
        ("dataPath", Str("資料位置（JSON Pointer，例如 /data/data）：使用者選定 tool 回傳的哪一層當資料表。一般省略；目前報表已有這個值時要原樣保留")))
        .Required("name", "source", "tool", "args");

    public static JsonObject Widget() => Obj(
        ("id", Str("唯一 id，例如 v1")),
        ("type", Str(VisualTypes)),
        ("title", Str("標題：寫出重點或問題（「各通路營收：業務最高」），不要只寫欄位名稱")),
        ("subtitle", Str("選填但建議填：標題下方的灰色說明，例如「每月合計，單位：萬元」「依營收排名前 8」。text 標題列則是主標題下方的說明")),
        ("sql", Str("DuckDB SQL（單一 SELECT/WITH），只查 datasets 的資料表；$param 引用參數。slicer 可留空")),
        ("x", Str("類別軸欄位（SQL 輸出欄位名）")),
        ("y", new JsonObject { ["type"] = "array", ["items"] = Str("數值欄位（SQL 輸出欄位名）") }),
        ("series", Str("選填：依此欄位拆成多系列")),
        ("field", Str("交叉篩選 / slicer 的來源欄位：dataset.column（x 直接對應某個原始欄位時務必填寫）")),
        ("format", Str("number | currency | percent")),
        ("html", Str(HtmlHelp)),
        ("text", Str("type = text 時的文字內容（純文字、可換行，不需要 SQL）：段落標題、標籤、註解。可用 {{參數名稱}} 帶入報表參數，例如「期間：{{start_date}} ~ {{end_date}}」。")),
        ("textStyle", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "type = text 的樣式（選填）",
            ["properties"] = new JsonObject
            {
                ["size"] = new JsonObject { ["type"] = "integer", ["description"] = "字級 px，10–72；段落標題 20–28，說明文字 13–14" },
                ["bold"] = new JsonObject { ["type"] = "boolean" },
                ["italic"] = new JsonObject { ["type"] = "boolean" },
                ["align"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("left", "center", "right") },
                ["vAlign"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("top", "middle", "bottom") },
                ["color"] = Str("文字顏色 #RRGGBB（省略 = 主題文字色）"),
                ["background"] = Str("省略 = 透明；card = 卡片底色；accent = 主題強調色；soft = 主題色淡色漸層加左側色條（報表標題列首選）；或 #RRGGBB"),
            },
        }),
        ("style", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "選填：這個視覺效果自己的顯示樣式（不影響報表主題）。外框適用所有類型；其餘只影響圖表",
            ["properties"] = new JsonObject
            {
                ["hideTitle"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = 隱藏標題列" },
                ["background"] = Str("卡片底色 #RRGGBB（省略 = 主題卡片色）"),
                ["titleColor"] = Str("標題文字顏色 #RRGGBB（省略 = 主題文字色）"),
                ["subtitleColor"] = Str("副標題文字顏色 #RRGGBB（省略 = 主題次要文字色）"),
                ["textColor"] = Str("內文顏色 #RRGGBB：座標軸、圖例、資料標籤、表格與 KPI 的文字（省略 = 主題文字色）"),
                ["colors"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "這張圖的配色（依系列順序），例如兩張單線趨勢圖各用一個顏色" },
                ["legend"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(VisualStyle.LegendPositions.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()), ["description"] = "圖例位置；none = 隱藏" },
                ["dataLabels"] = new JsonObject { ["type"] = "boolean", ["description"] = "在長條 / 資料點上顯示數值（類別少時好讀）" },
                ["xTitle"] = Str("X 軸標題"),
                ["yTitle"] = Str("Y 軸標題，例如「營收（萬元）」"),
                ["gridLines"] = new JsonObject { ["type"] = "boolean", ["description"] = "false = 隱藏格線" },
                ["smooth"] = new JsonObject { ["type"] = "boolean", ["description"] = "折線 / 面積：true 平滑、false 直線" },
            },
        }),
        ("kpiStyle", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "type = kpi 的卡片樣式（建議填）。想顯示漲跌幅與趨勢小圖：KPI 填 x = 時間欄位，SQL 依時間排序回傳多列（例如每月一列），最後一列是目前的值、倒數第二列是比較基準；或 y 填兩個欄位（目前值、比較值）",
            ["properties"] = new JsonObject
            {
                ["icon"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(KpiStyle.Icons.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()), ["description"] = "左上角圖示：money 金額、cart 訂單、users 客戶、percent 比率、target 目標、box 商品、clock 時間、trend 成長…" },
                ["compareLabel"] = Str("漲跌幅旁的說明，例如「較上月」「較去年同期」「YoY」"),
                ["invert"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = 越小越好（成本、客訴、延遲），下降顯示綠色" },
                ["sparkline"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("line", "bar", "none") },
            },
        }),
        ("tableStyle", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "type = table 的樣式（選填），做出企業看板常見的表格：分組合併、欄位內長條、正負增減長條、目標燈號。欄位名稱要和 SQL 回傳的欄位一致",
            ["properties"] = new JsonObject
            {
                ["merge"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "要合併的分組欄（放在 SQL 最左邊、依它排序），例如 [\"事業群\"]：相同的值跨列合併、分組交錯底色" },
                ["transpose"] = new JsonObject { ["type"] = "boolean", ["description"] = "轉置：第一欄的值變成欄標題、其餘欄位各成一列。用在「指標 × 類別」的小矩陣（例如列 = 庫存 / 燈號 / 週轉天數，欄 = 各產品類別）" },
                ["totals"] = new JsonObject { ["type"] = "boolean", ["description"] = "是否顯示總計列（有設定樣式時預設不顯示）" },
                ["columns"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = Str("SQL 回傳的欄位名稱"),
                            ["display"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("text", "bar", "diverging", "status"), ["description"] = "bar = 數字加灰色欄位內長條；diverging = 增減量的正負長條（減少藍色往左、增加紅色往右）；status = 燈號圓點（和 target 欄位比較：超過紅、未超過綠、無資料灰）" },
                            ["target"] = Str("display = status 時要比較的目標欄位（通常同時把目標欄位設為 hidden）"),
                            ["invert"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = 越大越好（超過目標為綠、增加為藍）" },
                            ["group"] = Str("欄標題上方的分組標題，相鄰相同的合併，例如兩個期間的欄位都寫「庫存」"),
                            ["label"] = Str("顯示的欄標題，例如期間「2026/11」"),
                            ["hidden"] = new JsonObject { ["type"] = "boolean" },
                            ["legend"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "圖例文字：status 為 [超過目標, 未超過, 無資料]，diverging 為 [減少, 增加]" },
                        },
                        ["required"] = new JsonArray("name"),
                    },
                },
            },
        }),
        ("slicerStyle", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "type = slicer 的顯示方式（選填）。放在報表上方一整排時用 horizontal（height 1）；選項很多又想省空間用 dropdown",
            ["properties"] = new JsonObject
            {
                ["layout"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("vertical", "horizontal", "dropdown") },
                ["sort"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("data", "asc", "desc") },
                ["single"] = new JsonObject { ["type"] = "boolean", ["description"] = "true = 一次只能選一個" },
            },
        }),
        ("roles", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "type = heatmap / gantt / gauge / barlist 必填：欄位角色 → SQL 輸出欄位別名。" + ComponentHelp(),
            ["additionalProperties"] = new JsonObject { ["type"] = "string" },
        }),
        ("options", new JsonObject { ["type"] = "object", ["description"] = "type = heatmap / gantt / gauge / barlist 的專屬設定（選填，見 roles 的說明）；圖表的配色、圖例、座標軸、資料標籤請用 style" }),
        ("width", new JsonObject { ["type"] = "integer", ["description"] = "1-12" }),
        ("height", new JsonObject { ["type"] = "integer", ["description"] = "1-8，1 約 80px；KPI 2、圖表 4、表格 5" }))
        .Required("id", "type", "title");

    public static JsonObject Report() => Obj(
        ("id", Str("小寫英數與 -")),
        ("title", Str("報表標題")),
        ("description", Str("一句話說明")),
        ("parameters", new JsonObject
        {
            ["type"] = "array",
            ["items"] = Obj(
                ("name", Str("參數名")),
                ("type", Str("string | number | date")),
                ("label", Str("顯示名稱")),
                ("default", new JsonObject { ["description"] = "預設值；日期可用 today、today-30、month_start、quarter_start、year_start" })),
        }),
        ("theme", Theme()),
        ("datasets", new JsonObject { ["type"] = "array", ["items"] = Dataset() }),
        ("pages", new JsonObject
        {
            ["type"] = "array",
            ["items"] = Obj(
                ("id", Str("頁面 id")),
                ("name", Str("頁面名稱")),
                ("widgets", new JsonObject { ["type"] = "array", ["items"] = Widget() }))
                .Required("id", "name", "widgets"),
        }))
        .Required("id", "title", "datasets", "pages");

    public static JsonObject Theme() => new()
    {
        ["type"] = "object",
        ["description"] = "報表主題。顏色一律 #RRGGBB。建立新報表時建議填：淺色柔和的頁面背景、白色卡片、圓角 12–16、和諧的 6 色配色（見設計規範）。修改報表時沿用原本的主題。",
        ["properties"] = new JsonObject
        {
            ["palette"] = new JsonObject { ["type"] = "array", ["items"] = Str("#RRGGBB"), ["description"] = "圖表系列配色，依序使用，4–8 色" },
            ["background"] = Str("報表頁面背景色"),
            ["card"] = Str("視覺效果卡片背景色"),
            ["text"] = Str("主要文字顏色（深色背景時用淺色）"),
            ["accent"] = Str("強調色：KPI 數值、重點"),
            ["radius"] = new JsonObject { ["type"] = "integer", ["description"] = "卡片圓角 0–24（直角風格 0，圓潤風格 8–16）" },
            ["look"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("modern", "classic"), ["description"] = "整體風格：modern（預設，柔和陰影、平滑曲線與漸層）；使用者要樸素的商業報表時才用 classic" },
        },
    };

    /// <summary>附參考圖片時加在系統提示詞的規則。</summary>
    public const string StyleRules = """
## 參考圖片（使用者附上的報表樣式）
使用者附了報表或設計的截圖，請「學樣式、不抄數字」：
- 版面：依圖片的排列決定 widgets 的順序與 width / height（12 欄格線，依序由左到右、由上到下排列）。例如上方一排 4 張 KPI → 4 個 width 3 的 kpi。
- 使用者同時指定了版面風格時，以版面風格的位置與數量為準，圖片只參考配色與元件樣式。
- 圖表類型：圖片中是長條就用 bar / hbar，趨勢線用 line / area（平滑漸層），圓餅用 pie / donut，明細用 table；只是類型不同的資料也照這個版型配置。
- 顏色：從圖片取出背景、卡片、文字、強調色與圖表配色，填入 theme（#RRGGBB）。深色背景要搭淺色文字，確保看得清楚；look 用 "modern"（圓角卡片、柔和陰影），圖片是方正、無陰影的傳統報表時才用 "classic"。
- 優先用內建的現代元件仿照圖片，不要用 html 硬做：
  - 帶圖示、漲跌標籤或趨勢小圖的 KPI 卡 → kpi + kpiStyle（icon、compareLabel、sparkline），SQL 依期間回傳多列。
  - 排行榜、帶進度條的清單 → barlist；達成率、儀表、環形進度 → gauge；中間有總數的圓環 → donut。
  - 卡片上的小字說明 → subtitle；頁首色塊標題 → text + textStyle background "soft"。
- 只有內建元件做不到的特殊樣式（狀態燈號、標籤雲、自由圖文排版等）才用 type = html，用 style 屬性與 var(--fb-accent) 等主題變數仿照。
- 數字、標題文字一律來自使用者的資料與需求，不要照抄圖片上的數字或公司名稱；圖片中的指標在資料裡找不到時，用最接近的欄位並在標題中如實命名。
- 圖片看不清楚的部分自行判斷，不要因此不提交規格。
""";

    public const string Rules = """
## 規則
- 只能使用目錄中存在的資料來源、tool 與欄位，絕不捏造欄位或數字。
- 跨資料來源的 data fusion：各自取資料成為 dataset，再在 widget SQL 用 JOIN（依「關聯」中的鍵）。
- Google Toolbox / 一般 MCP：args 依該 tool 的 inputSchema，必填參數一定要給。
- Tableau：tool 用 query-datasource；args.query.fields 只列需要的欄位（維度不加 function、量值加 SUM 等），
  並用 fieldAlias 取英文 snake_case 別名，讓 SQL 好寫。日期/類別篩選放在 args.query.filters。
- SQL 用 DuckDB 語法；欄位名含大寫、空白或中文時用雙引號。輸出欄位用 AS 取清楚別名，x / y 必須與別名完全一致。
- 圖表需排序（時間序列依時間、排名依數值遞減）；類別過多時 LIMIT。
- x 直接是某個原始欄位時，填 field = "dataset.column"，使用者點選圖表即可交叉篩選整份報表。
- 金額用 format=currency，比率用 percent（值為 0~1）。
""";

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Obj(params (string Name, JsonObject Schema)[] props)
    {
        var p = new JsonObject();
        foreach (var (n, s) in props) p[n] = s;
        return new JsonObject { ["type"] = "object", ["properties"] = p };
    }

    private static JsonObject Required(this JsonObject schema, params string[] names)
    {
        schema["required"] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
        return schema;
    }
}
