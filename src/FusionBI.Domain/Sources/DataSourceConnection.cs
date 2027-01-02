namespace FusionBI.Domain.Sources;

/// <summary>內建的範例資料來源（全部在本機執行，不需網路與帳號）。</summary>
public static class BuiltInSources
{
    public const string Tableau = "demo-tableau";
    public const string TableauMcp = "demo-tableau-mcp";
    public const string OpenData = "opendata-files";
    public const string Projects = "demo-projects";
    public const string Operations = "demo-operations";
    public const string Sales = "demo-sales";
    /// <summary>轉移報表的練習資料：和 samples/migration/sample.twbx（測試用 Tableau 工作簿）的資料表對應。</summary>
    public const string Migration = "demo-migration";
    public static readonly IReadOnlySet<string> Ids = new HashSet<string>([Sales, Tableau, TableauMcp, Projects, Operations, OpenData, Migration]);

    /// <summary>
    /// 已移除的內建範例：啟動時從設定中移除；id 保留，不能拿來建立別的來源。
    /// demo-toolbox（Google MCP Toolbox 範例）要用 npx 從網路下載 Toolbox 執行檔，不能連網的環境無法使用，已移除。
    /// </summary>
    public static readonly IReadOnlySet<string> RemovedBuiltIns = new HashSet<string>(["demo-toolbox"]);

    /// <summary>舊版預設、已移除的線上範例（id → 端點）。設定檔中若仍是原始設定，啟動時自動移除。</summary>
    public static readonly IReadOnlyDictionary<string, string> Retired = new Dictionary<string, string>
    {
        ["us-public-data"] = "https://mcp.us-public-data.org/mcp",
        ["coingecko"] = "https://mcp.api.coingecko.com/mcp",
    };
}

/// <summary>一個資料來源連線（MCP、本機檔案或資料庫直接連線，在設定頁管理）。</summary>
public sealed class DataSourceConnection
{
    /// <summary>穩定的識別碼，報表 dataset.source 引用它。</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DataSourceKind Kind { get; set; } = DataSourceKind.GenericMcp;
    public McpTransportKind Transport { get; set; } = McpTransportKind.Http;
    public bool Enabled { get; set; } = true;

    /// <summary>HTTP / SSE：端點網址，例如 http://127.0.0.1:5000/mcp 或 http://127.0.0.1:8000/sse。</summary>
    public string? Endpoint { get; set; }

    /// <summary>HTTP / SSE：額外標頭（例如 Authorization）。</summary>
    public List<SecretPair> Headers { get; set; } = [];

    /// <summary>stdio：啟動指令，例如 npx。</summary>
    public string? Command { get; set; }
    public List<string> Args { get; set; } = [];

    /// <summary>stdio：環境變數（例如 Tableau 的 SERVER / SITE_NAME / PAT_NAME / PAT_VALUE）。</summary>
    public List<SecretPair> Env { get; set; } = [];

    /// <summary>Mock：範例資料資料夾。</summary>
    public string? SampleDataPath { get; set; }

    /// <summary>Database：資料庫直接連線（SQL Server / Oracle）的設定。</summary>
    public DatabaseSourceSettings? Database { get; set; }

    /// <summary>OpenApi：REST API（OpenAPI / Swagger 規格）的設定。</summary>
    public OpenApiSourceSettings? OpenApi { get; set; }

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>內建範例資料來源：不能修改或刪除（只能啟用 / 停用）。由 Id 決定，不存檔。</summary>
    public bool BuiltIn => BuiltInSources.Ids.Contains(Id);

    /// <summary>設定指紋：設定改變時，連線池會重建 MCP client。</summary>
    public string Fingerprint() => string.Join("|",
        Kind, Transport, Endpoint, Command, string.Join(" ", Args), SampleDataPath,
        string.Join(";", Headers.Select(h => h.Name + "=" + h.Value)),
        string.Join(";", Env.Select(e => e.Name + "=" + e.Value)),
        Database is null ? "" : System.Text.Json.JsonSerializer.Serialize(Database),
        OpenApi is null ? "" : System.Text.Json.JsonSerializer.Serialize(OpenApi));
}

/// <summary>「平台資料」：整個平台的使用狀況（使用者、報表、分享、快照、事件紀錄），只有系統管理員能用。不是設定頁的連線。</summary>
public static class PlatformSource
{
    public const string Id = "platform";
    public const string Name = "平台資料（系統管理員）";
}

public enum DataSourceKind
{
    /// <summary>Google MCP Toolbox for Databases：每個 tool 是一個資料集。</summary>
    GoogleToolbox,
    /// <summary>Tableau MCP：每個已發佈資料來源是一個資料集，透過 query-datasource 取資料。</summary>
    Tableau,
    /// <summary>其他回傳表格資料的 MCP server。</summary>
    GenericMcp,
    /// <summary>開發用：讀取本機 JSON 範例資料。</summary>
    Mock,
    /// <summary>使用者上傳的 CSV / Excel（不是設定頁的連線，只出現在目錄中）。</summary>
    Upload,
    /// <summary>資料庫直接連線（SQL Server / Oracle）：管理員開放的資料表與自訂查詢，每個是一個資料集。</summary>
    Database,
    /// <summary>REST API（OpenAPI / Swagger 規格）：管理員開放的 GET 端點，每個是一個資料集。</summary>
    OpenApi,
    /// <summary>平台資料（只有系統管理員，不是設定頁的連線，只出現在目錄中）。</summary>
    Platform,
}

public enum McpTransportKind
{
    /// <summary>Streamable HTTP（目前的 MCP 標準）；連線失敗時會自動改用舊版 SSE 重試。</summary>
    Http,
    /// <summary>由本服務啟動子程序，以 stdin/stdout 溝通。</summary>
    Stdio,
    /// <summary>舊版 HTTP+SSE（2024-11-05 規格），端點通常是 /sse。</summary>
    Sse,
}

/// <summary>名稱 / 值；Secret = true 的值存檔時加密、API 回傳時遮罩。</summary>
public sealed class SecretPair
{
    public string Name { get; set; } = "";
    public string? Value { get; set; }
    public bool Secret { get; set; }
}
