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
        CleanModels(incoming);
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

    /// <summary>其他模型名稱去重複、限制數量；預設模型與報表管理員可用的模型只留格式正確的識別碼。</summary>
    private static void CleanModels(LlmSettings s)
    {
        s.AzureOpenAi.ExtraModels = LlmModels.Clean(s.AzureOpenAi.ExtraModels, s.AzureOpenAi.Deployment);
        s.Anthropic.ExtraModels = LlmModels.Clean(s.Anthropic.ExtraModels, s.Anthropic.Model);
        s.AzureFoundry.ExtraModels = LlmModels.Clean(s.AzureFoundry.ExtraModels, s.AzureFoundry.Model);
        s.OpenAi.ExtraModels = LlmModels.Clean(s.OpenAi.ExtraModels, s.OpenAi.Model);
        static bool Valid(string? id) => id is { Length: > 0 and <= 240 } && id.Contains(':') && !id.Any(char.IsControl);
        s.DefaultModel = Valid(s.DefaultModel) ? s.DefaultModel!.Trim() : null;
        s.ReportAdminModels = (s.ReportAdminModels ?? []).Where(Valid).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).Take(100).ToList();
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
        if (incoming.Kind == DataSourceKind.OpenApi)
        {
            NormalizeOpenApi(incoming.OpenApi);
            var errors = OpenApiSourceValidator.Validate(incoming.OpenApi);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        }
        else incoming.OpenApi = null;
        if (existing is not null)
        {
            MergeSecrets(incoming.Env, existing.Env);
            MergeSecrets(incoming.Headers, existing.Headers);
            MergeDatabasePassword(incoming, existing);
            MergeOpenApiSecret(incoming, existing);
            current.Sources[current.Sources.IndexOf(existing)] = incoming;
        }
        else
        {
            foreach (var p in incoming.Env.Concat(incoming.Headers).Where(p => p.Value == Mask)) p.Value = null;
            if (incoming.Database is { Password: Mask } db) db.Password = null;
            if (incoming.OpenApi?.Auth is { Secret: Mask } oa) oa.Secret = null;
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
            MergeOpenApiSecret(incoming, existing);
        }
        else
        {
            if (incoming.Database is { Password: Mask } db) db.Password = null;
            if (incoming.OpenApi?.Auth is { Secret: Mask } oa) oa.Secret = null;
        }
        return incoming;
    }

    /// <summary>REST API 的金鑰：畫面上是遮罩或留空時沿用已存的（換驗證方式成「不需要」時清掉）。</summary>
    private static void MergeOpenApiSecret(DataSourceConnection incoming, DataSourceConnection existing)
    {
        if (incoming.OpenApi?.Auth is not { } auth) return;
        if (auth.Type == OpenApiAuthType.None) { auth.Secret = null; return; }
        if (string.IsNullOrEmpty(auth.Secret) || auth.Secret == Mask) auth.Secret = existing.OpenApi?.Auth?.Secret;
    }

    private static void NormalizeOpenApi(OpenApiSourceSettings? s)
    {
        if (s is null) return;
        s.SpecUrl = string.IsNullOrWhiteSpace(s.SpecUrl) ? null : s.SpecUrl.Trim();
        s.SpecText = string.IsNullOrWhiteSpace(s.SpecText) ? null : s.SpecText;
        s.BaseUrl = string.IsNullOrWhiteSpace(s.BaseUrl) ? null : s.BaseUrl.Trim().TrimEnd('/');
        s.Auth ??= new OpenApiAuth();
        s.Auth.Name = s.Auth.Name?.Trim();
        s.Auth.Username = s.Auth.Username?.Trim();
        foreach (var op in s.Operations)
        {
            op.Key = (op.Key ?? "").Trim();
            op.Path = (op.Path ?? "").Trim();
            op.Label = string.IsNullOrWhiteSpace(op.Label) ? null : op.Label.Trim();
            op.Description = string.IsNullOrWhiteSpace(op.Description) ? null : op.Description.Trim();
            op.DataPath = string.IsNullOrWhiteSpace(op.DataPath) ? null : op.DataPath.Trim();
            op.Paging ??= new OpenApiPaging();
            op.Paging.Param = op.Paging.Param?.Trim();
            op.Paging.SizeParam = string.IsNullOrWhiteSpace(op.Paging.SizeParam) ? null : op.Paging.SizeParam.Trim();
            op.Paging.NextPath = string.IsNullOrWhiteSpace(op.Paging.NextPath) ? null : op.Paging.NextPath.Trim();
        }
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
                ExtraModels = s.Llm.OpenAi?.ExtraModels ?? [],
            },
            Temperature = s.Llm.Temperature,
            MaxOutputTokens = s.Llm.MaxOutputTokens,
            DesignGuide = s.Llm.DesignGuide,
            DefaultModel = s.Llm.DefaultModel,
            ReportAdminModels = s.Llm.ReportAdminModels ?? [],
            AzureOpenAi = new AzureOpenAiSettings
            {
                Endpoint = s.Llm.AzureOpenAi.Endpoint,
                Deployment = s.Llm.AzureOpenAi.Deployment,
                ApiVersion = s.Llm.AzureOpenAi.ApiVersion,
                ApiKey = string.IsNullOrEmpty(s.Llm.AzureOpenAi.ApiKey) ? null : Mask,
                ExtraModels = s.Llm.AzureOpenAi.ExtraModels ?? [],
            },
            Anthropic = new AnthropicSettings
            {
                Model = s.Llm.Anthropic.Model,
                BaseUrl = s.Llm.Anthropic.BaseUrl,
                ApiKey = string.IsNullOrEmpty(s.Llm.Anthropic.ApiKey) ? null : Mask,
                ExtraModels = s.Llm.Anthropic.ExtraModels ?? [],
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
                ExtraModels = s.Llm.AzureFoundry.ExtraModels ?? [],
            },
        },
        Sources = s.Sources.Select(MaskSource).ToList(),
        Login = LoginSettings.Effective(s),
        CompanySso = MaskCompanySso(s.CompanySso ?? new CompanySsoSettings()),
        Embed = MaskEmbed(s.Embed ?? new EmbedSettings()),
        Branding = s.Branding ?? new BrandingSettings(),
        Snapshot = s.Snapshot ?? new SnapshotSettings(),
    };

    /// <summary>金鑰雜湊不回傳給前端（只顯示開頭）。</summary>
    private static EmbedSettings MaskEmbed(EmbedSettings e) => new()
    {
        IdleMinutes = e.IdleMinutes,
        MaxHours = e.MaxHours,
        PublicBaseUrl = e.PublicBaseUrl,
        Apps = e.Apps.Select(MaskApp).ToList(),
    };

    private static EmbedApp MaskApp(EmbedApp a) => new()
    {
        Id = a.Id, Name = a.Name, Enabled = a.Enabled, KeyPrefix = a.KeyPrefix, TokenSeconds = a.TokenSeconds,
        AllowedCallers = [.. a.AllowedCallers], AllowedOrigins = [.. a.AllowedOrigins], CreatedAt = a.CreatedAt,
    };

    // ───────────── 嵌入（其他系統用 iframe 嵌入報表） ─────────────

    /// <summary>嵌入的共用設定（閒置失效、最長時間、對外網址）；系統清單不動。</summary>
    /// <summary>品牌設定：網站名稱、圖示、上傳的 logo。CustomLogo 留空代表沿用原本上傳的圖。</summary>
    public async Task<BrandingSettings> UpdateBrandingAsync(BrandingSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        var old = current.Branding ?? new BrandingSettings();
        var next = new BrandingSettings
        {
            Name = BrandingRules.Normalize(incoming.Name),
            Icon = (incoming.Icon ?? "bars").Trim(),
            CustomLogo = string.IsNullOrEmpty(incoming.CustomLogo) ? old.CustomLogo : incoming.CustomLogo.Trim(),
            LogoVersion = old.LogoVersion,
        };
        if (incoming.CustomLogo == "") next.CustomLogo = old.CustomLogo;
        var errors = BrandingRules.Validate(next);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        if (next.CustomLogo != old.CustomLogo || next.LogoVersion is null)
            next.LogoVersion = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(next.CustomLogo ?? next.Icon)))[..12].ToLowerInvariant();
        current.Branding = next;
        await store.SaveAsync(current, ct);
        return next;
    }

    /// <summary>快照設定：浮水印文字與字的大小。沒帶的欄位沿用原本的設定；文字空字串 = 不加浮水印。</summary>
    public async Task<SnapshotSettings> UpdateSnapshotAsync(SnapshotSettings incoming, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        var old = current.Snapshot ?? new SnapshotSettings();
        var next = new SnapshotSettings
        {
            Watermark = incoming.Watermark is null ? old.Watermark : incoming.Watermark.Trim(),
            WatermarkSize = incoming.WatermarkSize ?? old.WatermarkSize,
        };
        var errors = SnapshotSettings.Validate(next);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        current.Snapshot = next;
        await store.SaveAsync(current, ct);
        return next;
    }

    /// <summary>刪除上傳的 logo（改回內建圖示）。</summary>
    public async Task<BrandingSettings> RemoveBrandingLogoAsync(CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        var b = current.Branding ?? new BrandingSettings();
        b.CustomLogo = null;
        if (b.Icon == BrandingRules.Custom) b.Icon = "bars";
        current.Branding = b;
        await store.SaveAsync(current, ct);
        return b;
    }

    public async Task<EmbedSettings> UpdateEmbedAsync(EmbedSettings incoming, CancellationToken ct)
    {
        incoming.PublicBaseUrl = (incoming.PublicBaseUrl ?? "").Trim().TrimEnd('/');
        var errors = EmbedKeys.Validate(incoming);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
        var current = await store.GetAsync(ct);
        current.Embed ??= new EmbedSettings();
        current.Embed.IdleMinutes = incoming.IdleMinutes;
        current.Embed.MaxHours = incoming.MaxHours;
        current.Embed.PublicBaseUrl = incoming.PublicBaseUrl;
        await store.SaveAsync(current, ct);
        return MaskEmbed(current.Embed);
    }

    private static void Normalize(EmbedApp app)
    {
        app.Name = (app.Name ?? "").Trim();
        app.AllowedCallers = (app.AllowedCallers ?? []).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (app.TokenSeconds == 0) app.TokenSeconds = 60;
        app.AllowedOrigins = (app.AllowedOrigins ?? []).Select(o => o.Trim().TrimEnd('/')).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var errors = EmbedKeys.Validate(app);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
    }

    /// <summary>新增可以嵌入報表的系統；回傳 API 金鑰（只有這一次看得到）。</summary>
    public async Task<(EmbedApp App, string Key)> CreateEmbedAppAsync(EmbedApp input, CancellationToken ct)
    {
        Normalize(input);
        var current = await store.GetAsync(ct);
        current.Embed ??= new EmbedSettings();
        if (current.Embed.Apps.Count >= 50) throw new ArgumentException("最多 50 個嵌入系統。");
        var (key, hash, prefix) = EmbedKeys.Generate();
        var app = new EmbedApp
        {
            Id = "app-" + Guid.NewGuid().ToString("N")[..10],
            Name = input.Name, Enabled = true, KeyHash = hash, KeyPrefix = prefix,
            AllowedCallers = input.AllowedCallers, TokenSeconds = input.TokenSeconds, AllowedOrigins = input.AllowedOrigins,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        current.Embed.Apps.Add(app);
        await store.SaveAsync(current, ct);
        return (MaskApp(app), key);
    }

    public async Task<EmbedApp?> UpdateEmbedAppAsync(string id, EmbedApp input, CancellationToken ct)
    {
        Normalize(input);
        var current = await store.GetAsync(ct);
        var app = current.Embed?.Apps.FirstOrDefault(a => a.Id == id);
        if (app is null) return null;
        app.Name = input.Name;
        app.Enabled = input.Enabled;
        app.AllowedCallers = input.AllowedCallers;
        app.TokenSeconds = input.TokenSeconds;
        app.AllowedOrigins = input.AllowedOrigins;
        await store.SaveAsync(current, ct);
        return MaskApp(app);
    }

    /// <summary>重新產生金鑰：舊的金鑰立即失效（已經開著的嵌入畫面不受影響，下次重新開啟時要用新金鑰）。</summary>
    public async Task<(EmbedApp App, string Key)?> RegenerateEmbedKeyAsync(string id, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        var app = current.Embed?.Apps.FirstOrDefault(a => a.Id == id);
        if (app is null) return null;
        var (key, hash, prefix) = EmbedKeys.Generate();
        app.KeyHash = hash;
        app.KeyPrefix = prefix;
        await store.SaveAsync(current, ct);
        return (MaskApp(app), key);
    }

    public async Task<bool> DeleteEmbedAppAsync(string id, CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        if (current.Embed is null || current.Embed.Apps.RemoveAll(a => a.Id == id) == 0) return false;
        await store.SaveAsync(current, ct);
        return true;
    }

    /// <summary>
    /// 內建的「發佈視窗」系統：管理員在報表的發佈視窗產生帶 token 的網址時使用，不需要先到設定新增。
    /// 第一次使用時自動建立（沒有 API 金鑰，外部系統不能用它換 token）；停用或刪除它，用它開的畫面會立即失效。
    /// </summary>
    public async Task<EmbedApp> EnsurePublishEmbedAppAsync(CancellationToken ct)
    {
        var current = await store.GetAsync(ct);
        current.Embed ??= new EmbedSettings();
        if (current.Embed.Apps.FirstOrDefault(a => a.Id == EmbedApp.PublishId) is { } existing) return existing;
        var app = new EmbedApp
        {
            Id = EmbedApp.PublishId, Name = "發佈視窗（內建）", Enabled = true, KeyHash = "", KeyPrefix = "",
            TokenSeconds = 60, CreatedAt = DateTimeOffset.UtcNow,
        };
        current.Embed.Apps.Insert(0, app);
        await store.SaveAsync(current, ct);
        return app;
    }

    /// <summary>用 API 金鑰找到啟用中的嵌入系統（找不到或已停用 = null）。</summary>
    public async Task<EmbedApp?> FindEmbedAppByKeyAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200) return null;
        var embed = (await store.GetAsync(ct)).Embed ?? new EmbedSettings();
        return embed.Apps.FirstOrDefault(a => a.Enabled && EmbedKeys.Matches(a, key.Trim()));
    }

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
        OpenApi = MaskOpenApi(c.OpenApi),
    };

    /// <summary>REST API 金鑰遮罩（${ENV} 佔位符照原樣顯示）。</summary>
    private static OpenApiSourceSettings? MaskOpenApi(OpenApiSourceSettings? o)
    {
        if (o is null) return null;
        var copy = System.Text.Json.JsonSerializer.Deserialize<OpenApiSourceSettings>(System.Text.Json.JsonSerializer.Serialize(o))!;
        if (!string.IsNullOrEmpty(copy.Auth?.Secret) && !copy.Auth.Secret.StartsWith("${", StringComparison.Ordinal)) copy.Auth.Secret = Mask;
        return copy;
    }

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
