namespace FusionBI.Domain.Sources;

/// <summary>一個 MCP 資料來源連線（在設定頁管理）。</summary>
public sealed class DataSourceConnection
{
    /// <summary>穩定的識別碼，報表 dataset.source 引用它。</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DataSourceKind Kind { get; set; } = DataSourceKind.GenericMcp;
    public McpTransportKind Transport { get; set; } = McpTransportKind.Http;
    public bool Enabled { get; set; } = true;

    /// <summary>HTTP：Streamable HTTP 端點，例如 http://127.0.0.1:5000/mcp。</summary>
    public string? Endpoint { get; set; }

    /// <summary>HTTP：額外標頭（例如 Authorization）。</summary>
    public List<SecretPair> Headers { get; set; } = [];

    /// <summary>stdio：啟動指令，例如 npx。</summary>
    public string? Command { get; set; }
    public List<string> Args { get; set; } = [];

    /// <summary>stdio：環境變數（例如 Tableau 的 SERVER / SITE_NAME / PAT_NAME / PAT_VALUE）。</summary>
    public List<SecretPair> Env { get; set; } = [];

    /// <summary>Mock：範例資料資料夾。</summary>
    public string? SampleDataPath { get; set; }

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>設定指紋：設定改變時，連線池會重建 MCP client。</summary>
    public string Fingerprint() => string.Join("|",
        Kind, Transport, Endpoint, Command, string.Join(" ", Args), SampleDataPath,
        string.Join(";", Headers.Select(h => h.Name + "=" + h.Value)),
        string.Join(";", Env.Select(e => e.Name + "=" + e.Value)));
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
}

public enum McpTransportKind { Http, Stdio }

/// <summary>名稱 / 值；Secret = true 的值存檔時加密、API 回傳時遮罩。</summary>
public sealed class SecretPair
{
    public string Name { get; set; } = "";
    public string? Value { get; set; }
    public bool Secret { get; set; }
}
