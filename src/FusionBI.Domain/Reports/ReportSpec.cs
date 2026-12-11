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

    public IEnumerable<WidgetSpec> AllWidgets => Pages.SelectMany(p => p.Widgets);
}

public sealed class ReportRelationship
{
    /// <summary>「多」端欄位，例如 orders.customer_id</summary>
    public string From { get; set; } = "";
    /// <summary>「一」端欄位，例如 customers.customer_id</summary>
    public string To { get; set; } = "";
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
}

public enum WidgetType { Kpi, Table, Bar, Hbar, Stacked, Line, Area, Pie, Donut, Scatter, Slicer }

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
