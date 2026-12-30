using FusionBI.Domain.Sources;

namespace FusionBI.Domain.Settings;

/// <summary>可在設定頁修改、持久化的系統設定。</summary>
public sealed class AppSettings
{
    public LlmSettings Llm { get; set; } = new();
    public List<DataSourceConnection> Sources { get; set; } = [];
    public GeneralSettings General { get; set; } = new();
    public EntraIdSettings EntraId { get; set; } = new();

    /// <summary>登入方式；舊版設定沒有這一段（null），由 <see cref="LoginSettings.Effective"/> 推算。</summary>
    public LoginSettings? Login { get; set; }

    public CompanySsoSettings CompanySso { get; set; } = new();

    /// <summary>讓其他系統用 iframe 嵌入報表（API 金鑰換短效 token）。</summary>
    public EmbedSettings Embed { get; set; } = new();

    /// <summary>網站名稱與圖示（舊版設定沒有這一段時用預設的 FusionBI）。</summary>
    public BrandingSettings Branding { get; set; } = new();

    /// <summary>快照畫面的浮水印（舊版設定沒有這一段時用預設值）。</summary>
    public SnapshotSettings Snapshot { get; set; } = new();

    /// <summary>角色與每個角色能用的工具（RBAC）。</summary>
    public AccessSettings Access { get; set; } = new();
}

/// <summary>
/// Microsoft Entra ID（Azure AD）單一登入。管理員在「設定 → 登入方式」設定，存檔後立即生效（不需重啟）；是否啟用由 <see cref="LoginSettings"/> 決定。
/// 使用 OpenID Connect 授權碼流程 + PKCE。
/// </summary>
public sealed class EntraIdSettings
{
    public bool Enabled { get; set; }

    /// <summary>
    /// Spa：瀏覽器用 PKCE 換取 ID token 再交給後端驗證（Azure 登記為「單一頁面應用程式」，不需要用戶端密碼）。
    /// Web：後端用授權碼 + 用戶端密碼換取 ID token（Azure 登記為「Web」）。
    /// </summary>
    public EntraLoginMode Mode { get; set; } = EntraLoginMode.Spa;

    /// <summary>目錄（租用戶）識別碼，或租用戶網域（例如 contoso.onmicrosoft.com）。</summary>
    public string TenantId { get; set; } = "";

    /// <summary>應用程式（用戶端）識別碼。</summary>
    public string ClientId { get; set; } = "";

    /// <summary>用戶端密碼（加密儲存，回傳前端時遮罩）。</summary>
    public string? ClientSecret { get; set; }

    /// <summary>登入頁按鈕文字。</summary>
    public string ButtonText { get; set; } = "使用 Microsoft 帳號登入";

    /// <summary>第一次用 Entra ID 登入時，自動建立「一般員工」帳號；關閉時只有管理員事先建立的帳號能登入。</summary>
    public bool AutoCreateUsers { get; set; } = true;

    /// <summary>選填：只允許這些 email 網域（逗號分隔，例如 contoso.com）。</summary>
    public string AllowedDomains { get; set; } = "";

    /// <summary>選填：固定回呼網址（反向代理改變了網址時使用）；留空則依目前網址自動產生。</summary>
    public string RedirectUri { get; set; } = "";

    /// <summary>登入服務位址：一般為 https://login.microsoftonline.com（中國區、政府雲可修改）。</summary>
    public string Authority { get; set; } = "https://login.microsoftonline.com";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(TenantId) && !string.IsNullOrWhiteSpace(ClientId)
        && (Mode == EntraLoginMode.Spa || !string.IsNullOrWhiteSpace(ClientSecret));

    /// <summary>回傳網址的路徑：SPA 模式由前端頁面接收，Web 模式由後端 API 接收。</summary>
    public string CallbackPath => Mode == EntraLoginMode.Spa ? "/auth/entra/callback" : "/api/auth/entra/callback";
}

public enum EntraLoginMode { Spa, Web }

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
    /// 已不使用（舊版設定檔可能還有這個值，讀進來後忽略）：帳號密碼登入一律開放註冊，
    /// 第一次用新的帳號密碼登入時自動建立「一般員工」帳號；新帳號沒有角色，看不到任何工具，要由工具管理員分配。
    /// </summary>
    public bool OpenLogin { get; set; } = true;

    /// <summary>
    /// Demo 模式：登入頁顯示預設管理員帳號（只在預設密碼仍有效時顯示），且不強制修改預設 / 初始密碼。
    /// 正式上線請關閉。
    /// </summary>
    public bool DemoMode { get; set; } = true;

    /// <summary>自訂資料集：單一上傳檔案的大小上限（MB）。</summary>
    public int UploadMaxFileMb { get; set; } = 50;

    /// <summary>自訂資料集：每位使用者上傳檔案的總空間（MB）；管理員不受限。</summary>
    public int UploadQuotaMbPerUser { get; set; } = 500;
}

public sealed class LlmSettings
{
    public LlmProvider Provider { get; set; } = LlmProvider.None;
    public AzureOpenAiSettings AzureOpenAi { get; set; } = new();
    public AnthropicSettings Anthropic { get; set; } = new();
    public AzureFoundrySettings AzureFoundry { get; set; } = new();
    public OpenAiSettings OpenAi { get; set; } = new();
    /// <summary>選填；推理模型（o 系列、gpt-5）不接受 temperature，留空即不送。</summary>
    public double? Temperature { get; set; }
    public int MaxOutputTokens { get; set; } = 8192;

    /// <summary>
    /// 報表設計規範：AI 產生報表時遵守的版面、圖表選擇與用字原則（Markdown）。
    /// 留空 = 使用內建規範（DesignGuide.Default）。
    /// </summary>
    public string? DesignGuide { get; set; }
}

public enum LlmProvider { None, AzureOpenAi, Anthropic, AzureFoundry, OpenAi }

/// <summary>Foundry 上的模型用哪一種 API：OpenAI 系列與 DeepSeek、Grok、Llama 等走 OpenAI v1；Claude 走 Anthropic Messages。</summary>
public enum FoundryProtocol { OpenAiV1, AnthropicMessages }

public enum AzureAuthMode
{
    /// <summary>API 金鑰。</summary>
    ApiKey,
    /// <summary>Microsoft Entra ID：服務主體（租用戶 / 用戶端識別碼 + 密碼），或在 Azure 上執行時使用受控識別。</summary>
    EntraId,
}

/// <summary>
/// Microsoft Foundry（Azure AI Foundry）上部署的模型。
/// 端點填資源網址即可（https://{name}.services.ai.azure.com），系統依協定接上 /openai/v1 或 /anthropic。
/// </summary>
public sealed class AzureFoundrySettings
{
    public string Endpoint { get; set; } = "";
    public FoundryProtocol Protocol { get; set; } = FoundryProtocol.OpenAiV1;
    /// <summary>部署名稱（Foundry 上建立部署時取的名字）。</summary>
    public string Model { get; set; } = "";
    public AzureAuthMode AuthMode { get; set; } = AzureAuthMode.ApiKey;
    public string? ApiKey { get; set; }
    /// <summary>Entra ID：服務主體的租用戶識別碼；留空且在 Azure 上執行時改用受控識別。</summary>
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>Entra ID 權杖範圍；留空使用 https://ai.azure.com/.default。</summary>
    public string? TokenScope { get; set; }

    public string EffectiveTokenScope => string.IsNullOrWhiteSpace(TokenScope) ? "https://ai.azure.com/.default" : TokenScope!;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Model) &&
        (AuthMode == AzureAuthMode.EntraId || !string.IsNullOrWhiteSpace(ApiKey));
}

public sealed class AzureOpenAiSettings
{
    public string Endpoint { get; set; } = "";
    public string? ApiKey { get; set; }
    public string Deployment { get; set; } = "";
    public string ApiVersion { get; set; } = "2024-10-21";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Deployment);
}

/// <summary>
/// OpenAI 官方 API（platform.openai.com 的 API 金鑰）。
/// BaseUrl 也可以改成其他相容 OpenAI Chat Completions 的服務（例如公司內部的 API 閘道）。
/// </summary>
public sealed class OpenAiSettings
{
    public const string DefaultBaseUrl = "https://api.openai.com/v1";
    public const string DefaultModel = "gpt-6.2-sol";

    public string? ApiKey { get; set; }
    public string Model { get; set; } = DefaultModel;
    public string BaseUrl { get; set; } = DefaultBaseUrl;
    /// <summary>選填：OpenAI 組織識別碼（org-…），帳號屬於多個組織時用來指定計費對象。</summary>
    public string? Organization { get; set; }
    /// <summary>選填：OpenAI 專案識別碼（proj_…）。</summary>
    public string? Project { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}

public sealed class AnthropicSettings
{
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-sonnet-5-5";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}
