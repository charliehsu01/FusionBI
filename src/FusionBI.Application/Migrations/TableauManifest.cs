namespace FusionBI.Application.Migrations;

/// <summary>
/// 轉移清單：從 Tableau 工作簿 XML 讀出的結構（資料來源、欄位、計算欄位、參數、工作表、儀表板）。
/// 不含任何資料列，也不含連線的帳號密碼。
/// </summary>
public sealed class TableauManifest
{
    public string WorkbookName { get; set; } = "";
    public string? SourceBuild { get; set; }
    /// <summary>封裝工作簿裡有擷取檔（.hyper）：不讀取，只記下來。</summary>
    public bool HasExtract { get; set; }
    public List<TabDatasource> Datasources { get; set; } = [];
    public List<TabParameter> Parameters { get; set; } = [];
    public List<TabWorksheet> Worksheets { get; set; } = [];
    public List<TabDashboard> Dashboards { get; set; } = [];
    public List<TabAction> Actions { get; set; } = [];
    /// <summary>解析時發現、但不影響轉換的提醒。</summary>
    public List<string> Notes { get; set; } = [];
}

public sealed class TabDatasource
{
    /// <summary>工作簿內部名稱，例如 federated.0k2m…（工作表用這個引用）。</summary>
    public string Name { get; set; } = "";
    public string Caption { get; set; } = "";
    /// <summary>sqlserver、oracle、postgres、excel-direct、textscan…</summary>
    public string? ConnectionClass { get; set; }
    public string? Server { get; set; }
    public string? Database { get; set; }
    public bool HasExtract { get; set; }
    public List<TabTable> Tables { get; set; } = [];
    public List<TabJoin> Joins { get; set; } = [];
    public List<TabField> Fields { get; set; } = [];
    public List<TabCalc> Calcs { get; set; } = [];
    /// <summary>資料來源篩選（例如列層級安全性），用欄位名稱描述。</summary>
    public List<string> Filters { get; set; } = [];
}

public sealed class TabTable
{
    /// <summary>工作簿內的名稱（orders、自訂 SQL 查詢）。</summary>
    public string Id { get; set; } = "";
    /// <summary>資料庫的資料表，例如 dbo.orders；自訂 SQL 時是 null。</summary>
    public string? Table { get; set; }
    public string? CustomSql { get; set; }
    public List<TabColumn> Columns { get; set; } = [];
}

public sealed class TabColumn
{
    /// <summary>資料庫的欄位名稱。</summary>
    public string Remote { get; set; } = "";
    /// <summary>工作簿裡的名稱（重複時 Tableau 會加上「 (表名)」）。</summary>
    public string Local { get; set; } = "";
    public string DataType { get; set; } = "string";
}

public sealed class TabJoin
{
    public string LeftTable { get; set; } = "";
    public string LeftColumn { get; set; } = "";
    public string RightTable { get; set; } = "";
    public string RightColumn { get; set; } = "";
    /// <summary>inner | left | right | full | relationship</summary>
    public string Kind { get; set; } = "left";
}

public sealed class TabField
{
    /// <summary>工作簿裡的名稱（不含中括號）。</summary>
    public string Name { get; set; } = "";
    public string? Caption { get; set; }
    public string DataType { get; set; } = "string";
    public string Role { get; set; } = "dimension";
    public string? Format { get; set; }
    public bool Hidden { get; set; }
    public string? SemanticRole { get; set; }
    public Dictionary<string, string> Aliases { get; set; } = [];

    public string Label => string.IsNullOrWhiteSpace(Caption) ? Name : Caption!;
}

public sealed class TabCalc
{
    public string Name { get; set; } = "";
    public string Caption { get; set; } = "";
    public string DataType { get; set; } = "string";
    public string Role { get; set; } = "dimension";
    public string Formula { get; set; } = "";
    public string? Format { get; set; }
}

public sealed class TabParameter
{
    /// <summary>工作簿裡的名稱，例如 Parameter 1。</summary>
    public string Name { get; set; } = "";
    public string Caption { get; set; } = "";
    public string DataType { get; set; } = "string";
    public string? Value { get; set; }
    public List<string> Members { get; set; } = [];
    public string? Min { get; set; }
    public string? Max { get; set; }
}

/// <summary>工作表裡引用的一個欄位，例如 [federated.x].[sum:sales:qk]。</summary>
public sealed class TabShelf
{
    public string Datasource { get; set; } = "";
    /// <summary>原始的 instance 名稱，例如 sum:sales:qk。</summary>
    public string Instance { get; set; } = "";
    /// <summary>欄位名稱，例如 sales；度量名稱 / 度量值是 :Measure Names / Multiple Values。</summary>
    public string Field { get; set; } = "";
    /// <summary>none、sum、avg、ctd、usr、tmn、yr…</summary>
    public string Derivation { get; set; } = "none";
    /// <summary>nk（離散）、qk（連續）、ok（順序）。</summary>
    public string Kind { get; set; } = "nk";
}

public sealed class TabEncoding
{
    /// <summary>color、size、text、label、tooltip、lod、wedge-size…</summary>
    public string Kind { get; set; } = "";
    public TabShelf Field { get; set; } = new();
}

public sealed class TabFilter
{
    public TabShelf Field { get; set; } = new();
    /// <summary>members、range、top、other</summary>
    public string Kind { get; set; } = "other";
    public List<string> Members { get; set; } = [];
    public bool Exclude { get; set; }
    public string? Min { get; set; }
    public string? Max { get; set; }
    /// <summary>前 N 名：數字或參數（[Parameters].[Parameter 1]）。</summary>
    public string? TopCount { get; set; }
    public string? TopBy { get; set; }
    public bool TopDescending { get; set; } = true;
}

public sealed class TabSort
{
    public TabShelf Field { get; set; } = new();
    public TabShelf? Using { get; set; }
    public bool Descending { get; set; }
}

public sealed class TabWorksheet
{
    public string Name { get; set; } = "";
    public string? Title { get; set; }
    public string Mark { get; set; } = "Automatic";
    public List<string> Datasources { get; set; } = [];
    public List<TabShelf> Rows { get; set; } = [];
    public List<TabShelf> Cols { get; set; } = [];
    public List<TabEncoding> Encodings { get; set; } = [];
    public List<TabFilter> Filters { get; set; } = [];
    public List<TabSort> Sorts { get; set; } = [];
    public bool Hidden { get; set; }
}

public sealed class TabZone
{
    /// <summary>worksheet、text、title、filter、paramctrl、legend、bitmap、web、blank、story…</summary>
    public string Type { get; set; } = "worksheet";
    public string? Name { get; set; }
    public string? Param { get; set; }
    public string? Text { get; set; }
    /// <summary>以 100000 為整個儀表板寬高的座標。</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    public bool Floating { get; set; }
}

public sealed class TabDashboard
{
    public string Name { get; set; } = "";
    /// <summary>固定大小時的像素；自動大小是 null。</summary>
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool IsStory { get; set; }
    public List<TabZone> Zones { get; set; } = [];
    /// <summary>故事：每個故事點擷取的儀表板或工作表。</summary>
    public List<string> StoryPoints { get; set; } = [];
}

public sealed class TabAction
{
    public string Name { get; set; } = "";
    /// <summary>filter、highlight、url、other</summary>
    public string Kind { get; set; } = "other";
    public string? SourceDashboard { get; set; }
    public string? SourceSheet { get; set; }
}
