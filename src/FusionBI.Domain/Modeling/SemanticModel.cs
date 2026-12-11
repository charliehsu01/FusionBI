namespace FusionBI.Domain.Modeling;

/// <summary>
/// 語意模型（Power BI 的「模型檢視」）：跨資料來源的關聯、資料集說明、業務指標定義。
/// AI 產生報表與問答時都會看這份模型。
/// </summary>
public sealed class SemanticModel
{
    public List<Relationship> Relationships { get; set; } = [];
    public List<DatasetAnnotation> Datasets { get; set; } = [];
    /// <summary>業務說明 / 指標定義（例如「營收 = SUM(amount)」）。</summary>
    public string? Notes { get; set; }

    public DatasetAnnotation? Find(string source, string dataset) =>
        Datasets.FirstOrDefault(d => d.Source == source && d.Dataset == dataset);
}

/// <summary>兩個資料集欄位之間的 JOIN 關係，可跨資料來源（例如 BigQuery 訂單 ↔ Tableau 客戶）。</summary>
public sealed class Relationship
{
    public ModelFieldRef From { get; set; } = new();
    public ModelFieldRef To { get; set; } = new();
    public Cardinality Cardinality { get; set; } = Cardinality.ManyToOne;
    public string? Description { get; set; }
}

public sealed class ModelFieldRef
{
    public string Source { get; set; } = "";
    public string Dataset { get; set; } = "";
    public string Field { get; set; } = "";

    public override string ToString() => $"{Source}:{Dataset}.{Field}";
}

public enum Cardinality { ManyToOne, OneToOne, OneToMany, ManyToMany }

/// <summary>對某個資料集的補充說明。</summary>
public sealed class DatasetAnnotation
{
    public string Source { get; set; } = "";
    /// <summary>資料集識別：Toolbox 是 tool 名稱，Tableau 是 datasource LUID。</summary>
    public string Dataset { get; set; } = "";
    public string? Description { get; set; }
    /// <summary>推斷欄位時呼叫 tool 用的範例參數（Toolbox 有必填參數時需要）。</summary>
    public System.Text.Json.Nodes.JsonObject? SampleArgs { get; set; }
    public Dictionary<string, string> FieldDescriptions { get; set; } = [];
    /// <summary>從目錄中隱藏（不給 AI 看）。</summary>
    public bool Hidden { get; set; }
}
