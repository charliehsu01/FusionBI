using FusionBI.Application.Abstractions;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.Application.Settings;

/// <summary>
/// 設定的讀寫。回傳給前端時遮罩所有機密；前端送回遮罩值（或 null）代表「沿用原值」。
/// </summary>
public sealed class SettingsService(ISettingsStore store)
{
    public const string Mask = "••••••••";

    public async Task<AppSettings> GetMaskedAsync(CancellationToken ct) => MaskAll(await store.GetAsync(ct));

    public async Task<LlmSettings> UpdateLlmAsync(LlmSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming.AzureOpenAi.ApiKey = Keep(incoming.AzureOpenAi.ApiKey, current.Llm.AzureOpenAi.ApiKey);
        incoming.Anthropic.ApiKey = Keep(incoming.Anthropic.ApiKey, current.Llm.Anthropic.ApiKey);
        KeepFoundry(incoming, current.Llm);
        incoming.MaxOutputTokens = Math.Clamp(incoming.MaxOutputTokens, 256, 64_000);
        incoming.DesignGuide = string.IsNullOrWhiteSpace(incoming.DesignGuide) || incoming.DesignGuide.Trim() == Ai.DesignGuide.Default.Trim()
            ? null // 和預設一樣就不存，之後預設更新時跟著更新
            : incoming.DesignGuide.Trim();
        if (incoming.DesignGuide?.Length > Ai.DesignGuide.MaxLength)
            throw new ArgumentException($"報表設計規範太長（最多 {Ai.DesignGuide.MaxLength} 字）。");
        current.Llm = incoming;
        await store.SaveAsync(current, ct);
        return MaskAll(current).Llm;
    }

    /// <summary>合併前端送來的 LLM 設定與已存的金鑰（用於「測試連線」而不存檔）。</summary>
    public async Task<LlmSettings> MergeLlmAsync(LlmSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming.AzureOpenAi.ApiKey = Keep(incoming.AzureOpenAi.ApiKey, current.Llm.AzureOpenAi.ApiKey);
        incoming.Anthropic.ApiKey = Keep(incoming.Anthropic.ApiKey, current.Llm.Anthropic.ApiKey);
        KeepFoundry(incoming, current.Llm);
        return incoming;
    }

    private static void KeepFoundry(LlmSettings incoming, LlmSettings current)
    {
        incoming.OpenAi ??= new OpenAiSettings();
        incoming.OpenAi.ApiKey = Keep(incoming.OpenAi.ApiKey, current.OpenAi?.ApiKey);
        incoming.AzureFoundry ??= new AzureFoundrySettings();
        incoming.AzureFoundry.ApiKey = Keep(incoming.AzureFoundry.ApiKey, current.AzureFoundry.ApiKey);
        incoming.AzureFoundry.ClientSecret = Keep(incoming.AzureFoundry.ClientSecret, current.AzureFoundry.ClientSecret);
    }

    public async Task<GeneralSettings> UpdateGeneralAsync(GeneralSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming.DataCacheSeconds = Math.Clamp(incoming.DataCacheSeconds, 0, 86_400);
        incoming.MaxRowsPerVisual = Math.Clamp(incoming.MaxRowsPerVisual, 10, 100_000);
        incoming.MaxRowsPerDataset = Math.Clamp(incoming.MaxRowsPerDataset, 100, 5_000_000);
        incoming.MaxAgentSteps = Math.Clamp(incoming.MaxAgentSteps, 2, 30);
        current.General = incoming;
        await store.SaveAsync(current, ct);
        return incoming;
    }

    public async Task<DataSourceConnection> UpsertSourceAsync(DataSourceConnection incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming.Id = string.IsNullOrWhiteSpace(incoming.Id) ? NewSourceId(incoming.Name, current.Sources) : incoming.Id.Trim();
        if (!Domain.Reports.SpecValidator.Slug().IsMatch(incoming.Id))
            throw new ArgumentException("資料來源 id 只能用小寫英數、- 與 _。");
        if (Domain.Sources.BuiltInSources.RemovedBuiltIns.Contains(incoming.Id))
            throw new ArgumentException("這個 id 保留給已移除的內建範例，請換一個 id。");

        var existing = current.Sources.FirstOrDefault(s => s.Id == incoming.Id);
        if (incoming.BuiltIn)
        {
            // 內建範例：只能啟用 / 停用，其他設定鎖定
            if (existing is null) throw new ArgumentException("這個 id 保留給內建範例資料來源，請換一個 id。");
            existing.Enabled = incoming.Enabled;
            await store.SaveAsync(current, ct);
            return existing;
        }
        if (incoming.Kind == DataSourceKind.Database)
        {
            var errors = DatabaseSourceValidator.Validate(incoming.Database);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        }
        else incoming.Database = null;
        if (existing is not null)
        {
            MergeSecrets(incoming.Env, existing.Env);
            MergeSecrets(incoming.Headers, existing.Headers);
            MergeDatabasePassword(incoming, existing);
            current.Sources[current.Sources.IndexOf(existing)] = incoming;
        }
        else
        {
            foreach (var p in incoming.Env.Concat(incoming.Headers).Where(p => p.Value == Mask)) p.Value = null;
            if (incoming.Database is { Password: Mask } db) db.Password = null;
            current.Sources.Add(incoming);
        }

        await store.SaveAsync(current, ct);
        return MaskSource(incoming);
    }

    /// <summary>合併前端送來的連線與已存的機密（用於「測試連線」而不存檔）。</summary>
    public async Task<DataSourceConnection> MergeSourceAsync(DataSourceConnection incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        var existing = current.Sources.FirstOrDefault(s => s.Id == incoming.Id);
        if (incoming.BuiltIn)
        {
            // 內建範例：只能啟用 / 停用，其他設定鎖定
            if (existing is null) throw new ArgumentException("這個 id 保留給內建範例資料來源，請換一個 id。");
            existing.Enabled = incoming.Enabled;
            await store.SaveAsync(current, ct);
            return existing;
        }
        if (existing is not null)
        {
            MergeSecrets(incoming.Env, existing.Env);
            MergeSecrets(incoming.Headers, existing.Headers);
            MergeDatabasePassword(incoming, existing);
        }
        else if (incoming.Database is { Password: Mask } db) db.Password = null;
        return incoming;
    }

    /// <summary>畫面上的密碼是遮罩（或留空）時，沿用已存的密碼。</summary>
    private static void MergeDatabasePassword(DataSourceConnection incoming, DataSourceConnection existing)
    {
        if (incoming.Database is not { } db) return;
        // 留空或遮罩 = 不變更（Windows 驗證不需要密碼，留著也不影響）
        if (string.IsNullOrEmpty(db.Password) || db.Password == Mask) db.Password = existing.Database?.Password;
    }

    public async Task<bool> DeleteSourceAsync(string id, CancellationToken ct)
    {
        if (Domain.Sources.BuiltInSources.Ids.Contains(id))
            throw new ArgumentException("內建範例資料來源不能刪除，不需要時可以停用。");
        var current = await store.GetAsync(ct);
        var removed = current.Sources.RemoveAll(s => s.Id == id) > 0;
        if (removed) await store.SaveAsync(current, ct);
        return removed;
    }

    private static string? Keep(string? incoming, string? existing) =>
        incoming is null || incoming == Mask ? existing : incoming;

    private static void MergeSecrets(List<SecretPair> incoming, List<SecretPair> existing)
    {
        foreach (var p in incoming.Where(p => p.Value == Mask || (p.Secret && p.Value is null)))
            p.Value = existing.FirstOrDefault(e => e.Name == p.Name)?.Value;
    }

    private static string NewSourceId(string name, List<DataSourceConnection> existing)
    {
        var baseId = new string((name ?? "source").ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (baseId.Length == 0 || !char.IsAsciiLetterOrDigit(baseId[0])) baseId = "source";
        if (baseId.Length > 40) baseId = baseId[..40];
        var id = baseId;
        for (var i = 2; existing.Any(s => s.Id == id); i++) id = $"{baseId}-{i}";
        return id;
    }

    /// <summary>單一登入設定（client secret 送回遮罩代表沿用原值）。</summary>
    public async Task<EntraIdSettings> UpdateEntraIdAsync(EntraIdSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming = await MergeEntraIdAsync(incoming, ct);
        incoming.Enabled = LoginSettings.Effective(current).Method == LoginMethod.EntraId; // 是否啟用由「登入方式」決定
        if (incoming.Enabled && !incoming.IsConfigured)
            throw new ArgumentException(incoming.Mode == EntraLoginMode.Spa
                ? "要啟用 Entra ID 登入，請先填寫租用戶識別碼與應用程式（用戶端）識別碼。"
                : "要啟用 Entra ID 登入（Web 模式），請先填寫租用戶識別碼、應用程式（用戶端）識別碼與用戶端密碼。");
        current.EntraId = incoming;
        await store.SaveAsync(current, ct);
        return MaskAll(current).EntraId;
    }

    /// <summary>合併前端送來的設定與已存的 client secret（用於「測試設定」而不存檔）。</summary>
    public async Task<EntraIdSettings> MergeEntraIdAsync(EntraIdSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        incoming.TenantId = incoming.TenantId.Trim();
        incoming.ClientId = incoming.ClientId.Trim();
        incoming.AllowedDomains = incoming.AllowedDomains.Trim();
        incoming.RedirectUri = incoming.RedirectUri.Trim();
        incoming.Authority = string.IsNullOrWhiteSpace(incoming.Authority) ? "https://login.microsoftonline.com" : incoming.Authority.Trim().TrimEnd('/');
        if (!incoming.Authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !incoming.Authority.StartsWith("http://127.0.0.1", StringComparison.Ordinal) && !incoming.Authority.StartsWith("http://localhost", StringComparison.Ordinal))
            throw new ArgumentException("登入服務位址必須是 https://。");
        if (incoming.RedirectUri.Length > 0)
        {
            // 回傳網址必須指到 FusionBI 的回呼端點，否則 Microsoft 登入完會回到錯的地方
            if (!Uri.TryCreate(incoming.RedirectUri, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new ArgumentException("回傳網址必須是完整網址，例如 https://bi.contoso.com/api/auth/entra/callback。");
            var path = uri.AbsolutePath.TrimEnd('/');
            var expected = incoming.CallbackPath;
            var ok = path.EndsWith(expected, StringComparison.OrdinalIgnoreCase)
                     && (incoming.Mode == EntraLoginMode.Web || !path.EndsWith("/api/auth/entra/callback", StringComparison.OrdinalIgnoreCase));
            if (!ok)
                throw new ArgumentException($"回傳網址結尾必須是 {expected}（{(incoming.Mode == EntraLoginMode.Spa ? "SPA 模式由 FusionBI 前端頁面" : "Web 模式由 FusionBI 後端")}接收登入結果）。");
            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
                throw new ArgumentException("回傳網址必須是 https://（Azure 只允許 localhost 使用 http）。");
        }
        if (string.IsNullOrWhiteSpace(incoming.ButtonText)) incoming.ButtonText = "使用 Microsoft 帳號登入";
        incoming.ClientSecret = Keep(incoming.ClientSecret, current.EntraId.ClientSecret);
        return incoming;
    }

    private static AppSettings MaskAll(AppSettings s) => new()
    {
        General = s.General,
        EntraId = new EntraIdSettings
        {
            Enabled = s.EntraId.Enabled,
            Mode = s.EntraId.Mode,
            TenantId = s.EntraId.TenantId,
            ClientId = s.EntraId.ClientId,
            ClientSecret = string.IsNullOrEmpty(s.EntraId.ClientSecret) ? null : Mask,
            ButtonText = s.EntraId.ButtonText,
            AutoCreateUsers = s.EntraId.AutoCreateUsers,
            AllowedDomains = s.EntraId.AllowedDomains,
            RedirectUri = s.EntraId.RedirectUri,
            Authority = s.EntraId.Authority,
        },
        Llm = new LlmSettings
        {
            Provider = s.Llm.Provider,
            OpenAi = new OpenAiSettings
            {
                Model = s.Llm.OpenAi?.Model ?? OpenAiSettings.DefaultModel,
                BaseUrl = s.Llm.OpenAi?.BaseUrl ?? OpenAiSettings.DefaultBaseUrl,
                Organization = s.Llm.OpenAi?.Organization,
                Project = s.Llm.OpenAi?.Project,
                ApiKey = string.IsNullOrEmpty(s.Llm.OpenAi?.ApiKey) ? null : Mask,
            },
            Temperature = s.Llm.Temperature,
            MaxOutputTokens = s.Llm.MaxOutputTokens,
            DesignGuide = s.Llm.DesignGuide,
            AzureOpenAi = new AzureOpenAiSettings
            {
                Endpoint = s.Llm.AzureOpenAi.Endpoint,
                Deployment = s.Llm.AzureOpenAi.Deployment,
                ApiVersion = s.Llm.AzureOpenAi.ApiVersion,
                ApiKey = string.IsNullOrEmpty(s.Llm.AzureOpenAi.ApiKey) ? null : Mask,
            },
            Anthropic = new AnthropicSettings
            {
                Model = s.Llm.Anthropic.Model,
                BaseUrl = s.Llm.Anthropic.BaseUrl,
                ApiKey = string.IsNullOrEmpty(s.Llm.Anthropic.ApiKey) ? null : Mask,
            },
            AzureFoundry = new AzureFoundrySettings
            {
                Endpoint = s.Llm.AzureFoundry.Endpoint,
                Protocol = s.Llm.AzureFoundry.Protocol,
                Model = s.Llm.AzureFoundry.Model,
                AuthMode = s.Llm.AzureFoundry.AuthMode,
                TenantId = s.Llm.AzureFoundry.TenantId,
                ClientId = s.Llm.AzureFoundry.ClientId,
                TokenScope = s.Llm.AzureFoundry.TokenScope,
                ApiKey = string.IsNullOrEmpty(s.Llm.AzureFoundry.ApiKey) ? null : Mask,
                ClientSecret = string.IsNullOrEmpty(s.Llm.AzureFoundry.ClientSecret) ? null : Mask,
            },
        },
        Sources = s.Sources.Select(MaskSource).ToList(),
        Login = LoginSettings.Effective(s),
        CompanySso = MaskCompanySso(s.CompanySso ?? new CompanySsoSettings()),
    };

    private static CompanySsoSettings MaskCompanySso(CompanySsoSettings c)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<CompanySsoSettings>(System.Text.Json.JsonSerializer.Serialize(c))!;
        foreach (var h in copy.ValidateHeaders.Where(h => h.Secret && !string.IsNullOrEmpty(h.Value) && !IsEnvReference(h.Value)))
            h.Value = Mask;
        return copy;
    }

    private static bool IsEnvReference(string? v) => v is not null && v.StartsWith("${", StringComparison.Ordinal) && v.EndsWith('}');

    /// <summary>登入方式。選 Entra ID / 公司內部登入時，該方式必須先設定好。</summary>
    public async Task<LoginSettings> UpdateLoginAsync(LoginSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        if (incoming.Method == LoginMethod.EntraId && !current.EntraId.IsConfigured)
            throw new ArgumentException("請先在下方填好 Microsoft Entra ID 的設定並儲存，再切換成 Entra ID 登入。");
        if (incoming.Method == LoginMethod.CompanySso && !(current.CompanySso ?? new()).IsConfigured)
            throw new ArgumentException("請先在下方填好公司內部登入的設定並儲存，再切換成公司內部登入。");
        if (incoming.Method == LoginMethod.Local) incoming.AutoRedirect = false;
        current.Login = incoming;
        current.EntraId.Enabled = incoming.Method == LoginMethod.EntraId; // 舊欄位保持一致（降版時也正確）
        await store.SaveAsync(current, ct);
        return incoming;
    }

    /// <summary>公司內部登入設定（機密標頭送回遮罩代表沿用原值）。</summary>
    public async Task<CompanySsoSettings> UpdateCompanySsoAsync(CompanySsoSettings incoming, CancellationToken ct)
    {
        incoming = await MergeCompanySsoAsync(incoming, ct);
        var errors = CompanySsoValidator.Validate(incoming);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        var current = await store.GetAsync(ct);
        current.CompanySso = incoming;
        await store.SaveAsync(current, ct);
        return MaskCompanySso(incoming);
    }

    /// <summary>合併前端送來的設定與已存的機密標頭（用於測試而不存檔）。</summary>
    public async Task<CompanySsoSettings> MergeCompanySsoAsync(CompanySsoSettings incoming, CancellationToken ct)
    {
        var current = (await store.GetAsync(ct)).CompanySso ?? new CompanySsoSettings();
        static string T(string? v) => (v ?? "").Trim();
        incoming.LoginUrl = T(incoming.LoginUrl);
        incoming.ReturnUrlParameter = T(incoming.ReturnUrlParameter);
        incoming.CallbackUrl = T(incoming.CallbackUrl);
        incoming.TokenName = T(incoming.TokenName);
        incoming.ValidateUrl = T(incoming.ValidateUrl);
        incoming.ValidateBody ??= "";
        incoming.SuccessField = T(incoming.SuccessField);
        incoming.SuccessValue = T(incoming.SuccessValue);
        incoming.MessageField = T(incoming.MessageField);
        incoming.UserIdField = T(incoming.UserIdField);
        incoming.DisplayNameField = T(incoming.DisplayNameField);
        incoming.EmailField = T(incoming.EmailField);
        incoming.LogoutUrl = T(incoming.LogoutUrl);
        incoming.ButtonText = T(incoming.ButtonText) is { Length: > 0 } b ? b : "使用公司帳號登入";
        incoming.ValidateHeaders = (incoming.ValidateHeaders ?? []).Where(h => !string.IsNullOrWhiteSpace(h.Name)).ToList();
        foreach (var h in incoming.ValidateHeaders) h.Name = h.Name.Trim();
        MergeSecrets(incoming.ValidateHeaders, current.ValidateHeaders);
        return incoming;
    }

    private static DataSourceConnection MaskSource(DataSourceConnection c) => new()
    {
        Id = c.Id, Name = c.Name, Kind = c.Kind, Transport = c.Transport, Enabled = c.Enabled,
        Endpoint = c.Endpoint, Command = c.Command, Args = [.. c.Args], SampleDataPath = c.SampleDataPath,
        TimeoutSeconds = c.TimeoutSeconds,
        Env = c.Env.Select(MaskPair).ToList(),
        Headers = c.Headers.Select(MaskPair).ToList(),
        Database = MaskDatabase(c.Database),
    };

    /// <summary>資料庫密碼遮罩（${ENV} 佔位符照原樣顯示）；其他設定照原樣給管理員編輯。</summary>
    private static DatabaseSourceSettings? MaskDatabase(DatabaseSourceSettings? d)
    {
        if (d is null) return null;
        var copy = System.Text.Json.JsonSerializer.Deserialize<DatabaseSourceSettings>(System.Text.Json.JsonSerializer.Serialize(d))!;
        if (!string.IsNullOrEmpty(copy.Password) && !copy.Password.StartsWith("${", StringComparison.Ordinal)) copy.Password = Mask;
        return copy;
    }

    private static SecretPair MaskPair(SecretPair p) => new()
    {
        Name = p.Name,
        Secret = p.Secret,
        // ${ENV} 佔位符本身不是機密，照原樣顯示
        Value = p.Secret && !(p.Value?.StartsWith("${", StringComparison.Ordinal) ?? false)
            ? (string.IsNullOrEmpty(p.Value) ? null : Mask)
            : p.Value,
    };
}
