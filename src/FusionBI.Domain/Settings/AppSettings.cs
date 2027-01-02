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

    /// <summary>自訂資料集：讓使用者自己連個人或單位的資料庫（SQL Server / Oracle），不用請管理員註冊成公司資料來源。</summary>
    public bool AllowPersonalDatabases { get; set; } = true;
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

    /// <summary>
    /// 一般使用者用的模型（<see cref="LlmModels.Id"/>，例如 anthropic:claude-sonnet-5-5）。
    /// 留空 = 「使用中的供應商」的主要模型。
    /// </summary>
    public string? DefaultModel { get; set; }

    /// <summary>報表管理員在 Copilot 可以切換的模型（系統管理員可以切換所有已設定的模型）。</summary>
    public List<string> ReportAdminModels { get; set; } = [];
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
    /// <summary>同一個連線（同一組金鑰）的其他模型 / 部署名稱，可以給報表管理員、系統管理員在 Copilot 切換。</summary>
    public List<string> ExtraModels { get; set; } = [];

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
    /// <summary>同一個連線（同一組金鑰）的其他模型 / 部署名稱，可以給報表管理員、系統管理員在 Copilot 切換。</summary>
    public List<string> ExtraModels { get; set; } = [];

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
    /// <summary>同一個連線（同一組金鑰）的其他模型 / 部署名稱，可以給報表管理員、系統管理員在 Copilot 切換。</summary>
    public List<string> ExtraModels { get; set; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}

public sealed class AnthropicSettings
{
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-sonnet-5-5";
    public string BaseUrl { get; set; } = "https://api.anthropic.com";
    /// <summary>同一個連線（同一組金鑰）的其他模型 / 部署名稱，可以給報表管理員、系統管理員在 Copilot 切換。</summary>
    public List<string> ExtraModels { get; set; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}

/// <summary>Copilot 可以選的一個模型：某個已設定的供應商連線 + 模型（或部署）名稱。</summary>
public sealed record LlmModelChoice(string Id, LlmProvider Provider, string Model, string Label);

/// <summary>
/// 模型的選擇規則：每個已設定的供應商連線，主要模型加上「其他模型」都是一個選擇。
/// 一般使用者一律用預設模型；報表管理員可以在允許的清單裡切換；系統管理員可以切換所有已設定的模型。
/// </summary>
public static class LlmModels
{
    public const int MaxExtraModels = 20;

    public static string Key(LlmProvider p) => p switch
    {
        LlmProvider.AzureOpenAi => "azureopenai",
        LlmProvider.Anthropic => "anthropic",
        LlmProvider.AzureFoundry => "foundry",
        LlmProvider.OpenAi => "openai",
        _ => "none",
    };

    public static string Id(LlmProvider p, string model) => $"{Key(p)}:{model.Trim()}";

    private static string ProviderLabel(LlmProvider p) => p switch
    {
        LlmProvider.AzureOpenAi => "Azure OpenAI",
        LlmProvider.Anthropic => "Anthropic Claude",
        LlmProvider.AzureFoundry => "Azure AI Foundry",
        LlmProvider.OpenAi => "OpenAI",
        _ => "",
    };

    /// <summary>所有可以用的模型（只列已設定好的連線；AI 停用時是空的）。第一個是使用中的供應商的主要模型。</summary>
    public static IReadOnlyList<LlmModelChoice> Available(LlmSettings s)
    {
        if (s.Provider == LlmProvider.None) return [];
        var list = new List<LlmModelChoice>();
        void Add(LlmProvider p, bool configured, string main, IEnumerable<string>? extra)
        {
            if (!configured) return;
            foreach (var m in new[] { main }.Concat(extra ?? []).Select(x => x?.Trim() ?? "").Where(x => x.Length > 0).Distinct(StringComparer.Ordinal))
                list.Add(new LlmModelChoice(Id(p, m), p, m, $"{ProviderLabel(p)} · {m}"));
        }
        var order = new[] { s.Provider }.Concat(new[] { LlmProvider.Anthropic, LlmProvider.OpenAi, LlmProvider.AzureOpenAi, LlmProvider.AzureFoundry }.Where(p => p != s.Provider));
        foreach (var p in order)
        {
            switch (p)
            {
                case LlmProvider.AzureOpenAi: Add(p, s.AzureOpenAi.IsConfigured, s.AzureOpenAi.Deployment, s.AzureOpenAi.ExtraModels); break;
                case LlmProvider.Anthropic: Add(p, s.Anthropic.IsConfigured, s.Anthropic.Model, s.Anthropic.ExtraModels); break;
                case LlmProvider.AzureFoundry: Add(p, s.AzureFoundry.IsConfigured, s.AzureFoundry.Model, s.AzureFoundry.ExtraModels); break;
                case LlmProvider.OpenAi: Add(p, s.OpenAi.IsConfigured, s.OpenAi.Model, s.OpenAi.ExtraModels); break;
            }
        }
        return list;
    }

    /// <summary>一般使用者的預設模型：管理員指定的那個（還能用的話），否則使用中的供應商的主要模型。</summary>
    public static LlmModelChoice? Default(LlmSettings s, IReadOnlyList<LlmModelChoice> available) =>
        available.FirstOrDefault(c => c.Id == s.DefaultModel) ?? available.FirstOrDefault();

    /// <summary>這個人在 Copilot 可以選哪些模型（一般使用者只有預設模型）。</summary>
    public static IReadOnlyList<LlmModelChoice> Pickable(LlmSettings s, IReadOnlyList<LlmModelChoice> available, bool isAdmin, bool isReportAdmin)
    {
        var def = Default(s, available);
        if (isAdmin) return available;
        if (!isReportAdmin) return def is null ? [] : [def];
        var allowed = s.ReportAdminModels.ToHashSet(StringComparer.Ordinal);
        return available.Where(c => c == def || allowed.Contains(c.Id)).ToList();
    }

    /// <summary>這次要用的模型：選的模型在可選清單裡就用它，否則用預設模型（不會因為選了不能用的模型就失敗）。</summary>
    public static LlmModelChoice? Pick(LlmSettings s, string? requested, bool isAdmin, bool isReportAdmin)
    {
        var available = Available(s);
        var pickable = Pickable(s, available, isAdmin, isReportAdmin);
        return (string.IsNullOrWhiteSpace(requested) ? null : pickable.FirstOrDefault(c => c.Id == requested)) ?? Default(s, available);
    }

    /// <summary>換成指定的供應商與模型（其他設定不變），給 client factory 建立連線用。</summary>
    public static LlmSettings For(LlmSettings s, LlmModelChoice c) => new()
    {
        Provider = c.Provider,
        Temperature = s.Temperature,
        MaxOutputTokens = s.MaxOutputTokens,
        DesignGuide = s.DesignGuide,
        DefaultModel = s.DefaultModel,
        ReportAdminModels = s.ReportAdminModels,
        AzureOpenAi = c.Provider == LlmProvider.AzureOpenAi
            ? new AzureOpenAiSettings { Endpoint = s.AzureOpenAi.Endpoint, ApiKey = s.AzureOpenAi.ApiKey, Deployment = c.Model, ApiVersion = s.AzureOpenAi.ApiVersion }
            : s.AzureOpenAi,
        Anthropic = c.Provider == LlmProvider.Anthropic
            ? new AnthropicSettings { ApiKey = s.Anthropic.ApiKey, Model = c.Model, BaseUrl = s.Anthropic.BaseUrl }
            : s.Anthropic,
        AzureFoundry = c.Provider == LlmProvider.AzureFoundry
            ? new AzureFoundrySettings
            {
                Endpoint = s.AzureFoundry.Endpoint, Protocol = s.AzureFoundry.Protocol, Model = c.Model, AuthMode = s.AzureFoundry.AuthMode,
                ApiKey = s.AzureFoundry.ApiKey, TenantId = s.AzureFoundry.TenantId, ClientId = s.AzureFoundry.ClientId,
                ClientSecret = s.AzureFoundry.ClientSecret, TokenScope = s.AzureFoundry.TokenScope,
            }
            : s.AzureFoundry,
        OpenAi = c.Provider == LlmProvider.OpenAi
            ? new OpenAiSettings { ApiKey = s.OpenAi.ApiKey, Model = c.Model, BaseUrl = s.OpenAi.BaseUrl, Organization = s.OpenAi.Organization, Project = s.OpenAi.Project }
            : s.OpenAi,
    };

    /// <summary>整理管理員送來的設定：其他模型去空白、去重複、限制數量；名稱不能有換行。</summary>
    public static List<string> Clean(IEnumerable<string>? names, string main) =>
        (names ?? []).Select(x => x?.Trim() ?? "").Where(x => x.Length is > 0 and <= 200 && !x.Any(char.IsControl) && x != main.Trim())
            .Distinct(StringComparer.Ordinal).Take(MaxExtraModels).ToList();
}

