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
        incoming.MaxOutputTokens = Math.Clamp(incoming.MaxOutputTokens, 256, 64_000);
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
        return incoming;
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
            current.Sources[current.Sources.IndexOf(existing)] = incoming;
        }
        else
        {
            foreach (var p in incoming.Env.Concat(incoming.Headers).Where(p => p.Value == Mask)) p.Value = null;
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
        }
        return incoming;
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

    private static AppSettings MaskAll(AppSettings s) => new()
    {
        General = s.General,
        Llm = new LlmSettings
        {
            Provider = s.Llm.Provider,
            Temperature = s.Llm.Temperature,
            MaxOutputTokens = s.Llm.MaxOutputTokens,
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
        },
        Sources = s.Sources.Select(MaskSource).ToList(),
    };

    private static DataSourceConnection MaskSource(DataSourceConnection c) => new()
    {
        Id = c.Id, Name = c.Name, Kind = c.Kind, Transport = c.Transport, Enabled = c.Enabled,
        Endpoint = c.Endpoint, Command = c.Command, Args = [.. c.Args], SampleDataPath = c.SampleDataPath,
        TimeoutSeconds = c.TimeoutSeconds,
        Env = c.Env.Select(MaskPair).ToList(),
        Headers = c.Headers.Select(MaskPair).ToList(),
    };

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
