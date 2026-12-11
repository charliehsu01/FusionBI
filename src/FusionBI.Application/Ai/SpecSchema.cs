using System.Text.Json.Nodes;

namespace FusionBI.Application.Ai;

/// <summary>給 LLM 的 JSON Schema 與共用提示詞片段。</summary>
internal static class SpecSchema
{
    public const string VisualTypes = "kpi | table | bar | hbar | stacked | line | area | pie | donut | scatter | slicer";

    public static JsonObject Dataset() => Obj(
        ("name", Str("DuckDB 資料表名稱（小寫英文、底線），widget SQL 用它")),
        ("source", Str("資料來源 id（見目錄中的 `source`）")),
        ("tool", Str("要呼叫的 tool（見目錄中的 tool）")),
        ("args", new JsonObject { ["type"] = "object", ["description"] = "tool 參數；可用 \"{{param}}\" 代入報表參數" }))
        .Required("name", "source", "tool", "args");

    public static JsonObject Widget() => Obj(
        ("id", Str("唯一 id，例如 v1")),
        ("type", Str(VisualTypes)),
        ("title", Str("標題")),
        ("sql", Str("DuckDB SQL（單一 SELECT/WITH），只查 datasets 的資料表；$param 引用參數。slicer 可留空")),
        ("x", Str("類別軸欄位（SQL 輸出欄位名）")),
        ("y", new JsonObject { ["type"] = "array", ["items"] = Str("數值欄位（SQL 輸出欄位名）") }),
        ("series", Str("選填：依此欄位拆成多系列")),
        ("field", Str("交叉篩選 / slicer 的來源欄位：dataset.column（x 直接對應某個原始欄位時務必填寫）")),
        ("format", Str("number | currency | percent")),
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
