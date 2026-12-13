using FusionBI.Domain.Sources;

namespace FusionBI.Domain.Settings;

/// <summary>可在設定頁修改、持久化的系統設定。</summary>
public sealed class AppSettings
{
    public LlmSettings Llm { get; set; } = new();
    public List<DataSourceConnection> Sources { get; set; } = [];
    public GeneralSettings General { get; set; } = new();
}

public sealed class GeneralSettings
{
    /// <summary>MCP 取回資料的快取秒數。</summary>
    public int DataCacheSeconds { get; set; } = 300;
    public int MaxRowsPerVisual { get; set; } = 5000;
    /// <summary>每次 tool 呼叫最多載入的列數（防止記憶體爆量）。</summary>
    public int MaxRowsPerDataset { get; set; } = 500_000;
    /// <summary>Q&A agent 最多呼叫幾次工具。</summary>
    public int MaxAgentSteps { get; set; } = 10;

    /// <summary>
    /// 開放登入：輸入任何新帳號與密碼都能直接登入，第一次登入時自動建立「一般員工」帳號（之後要用同一組密碼）。
    /// 已存在的帳號仍需正確密碼。管理員可在「設定 → 使用者」關閉。
    /// </summary>
    public bool OpenLogin { get; set; } = true;

    /// <summary>
    /// Demo 模式：登入頁顯示預設管理員帳號（只在預設密碼仍有效時顯示），且不強制修改預設 / 初始密碼。
    /// 正式上線請關閉。
    /// </summary>
    public bool DemoMode { get; set; } = true;
}

public sealed class LlmSettings
{
    public LlmProvider Provider { get; set; } = LlmProvider.None;
    public AzureOpenAiSettings AzureOpenAi { get; set; } = new();
    public AnthropicSettings Anthropic { get; set; } = new();
    /// <summary>選填；推理模型（o 系列、gpt-5）不接受 temperature，留空即不送。</summary>
    public double? Temperature { get; set; }
    public int MaxOutputTokens { get; set; } = 8192;
}

public enum LlmProvider { None, AzureOpenAi, Anthropic }

public sealed class AzureOpenAiSettings
{
    public string Endpoint { get; set; } = "";
    public string? ApiKey { get; set; }
    public string Deployment { get; set; } = "";
    public string ApiVersion { get; set; } = "2024-10-21";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Deployment);
}

public sealed class AnthropicSettings
{
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-sonnet-5-5";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}
