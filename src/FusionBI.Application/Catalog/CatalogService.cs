using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Catalog;

/// <summary>
/// 彙整所有啟用中資料來源的目錄（資料集、欄位、範例資料）與語意模型。
/// 讀目錄很慢（每個 tool 都要實際呼叫一次才能推斷欄位），所以：
///   1. 結果存到磁碟（重啟後也能立即顯示），超過 <see cref="FreshFor"/> 才在背景更新；
///   2. 第一次讀取時最多等 <see cref="FirstLoadWait"/>，沒讀完的來源先標成「讀取中」，不擋住其他來源；
///   3. 同一個來源同時只會有一個讀取工作。
/// </summary>
public sealed class CatalogService(
    ISettingsStore settingsStore,
    IModelStore modelStore,
    IConnectorRegistry connectors,
    ICatalogCacheStore cacheStore,
    Uploads.UploadService uploads,
    Platform.PlatformDataService platform,
    Access.ToolAccessService access,
    ILogger<CatalogService> logger)
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FirstLoadWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DescribeTimeout = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, CachedSourceCatalog> _memory = new();
    private readonly Dictionary<string, Task<SourceCatalog>> _inflight = [];

    /// <param name="allTools">true = 不套用角色權限（工具管理員設定角色時用）</param>
    public async Task<Abstractions.Catalog> GetAsync(bool refresh, CancellationToken ct, bool allTools = false)
    {
        var settings = await settingsStore.GetAsync(ct);
        var model = await modelStore.GetAsync(ct);
        var scope = allTools ? Domain.Settings.ToolScope.All : await access.ScopeAsync(ct);

        // 角色沒有開放任何工具的來源，整個不列出
        var enabled = settings.Sources.Where(s => s.Enabled).ToList();
        var sources = await Task.WhenAll(enabled.Select(source => GetSourceAsync(source, model, refresh, ct)));

        var visible = sources.Zip(enabled).Select(p => p.First with
        {
            Datasets = p.First.Datasets
                .Where(d => model.Find(p.First.SourceId, d.Key)?.Hidden != true && scope.Allows(p.Second, d.FetchTool))
                .Select(d => Annotate(d, model)).ToList(),
        }).Where((s, i) => scope.Unrestricted || s.Datasets.Count > 0 || enabled[i].BuiltIn || scope.Allows(enabled[i], "\u0000")).ToList();

        // 自訂資料集（上傳的 CSV / Excel）：依目前使用者的權限列出，不快取
        var mine = await uploads.CatalogAsync(ct);
        visible.Add(mine with
        {
            Datasets = mine.Datasets.Where(d => model.Find(mine.SourceId, d.Key)?.Hidden != true).Select(d => Annotate(d, model)).ToList(),
        });

        // 平台資料：只有系統管理員看得到
        if (platform.Catalog() is { } p) visible.Add(p);

        return new Abstractions.Catalog(visible, model.Relationships, model.Notes);
    }

    private async Task<SourceCatalog> GetSourceAsync(DataSourceConnection source, SemanticModel model, bool refresh, CancellationToken ct)
    {
        var key = CacheKey(source, model);

        if (!refresh)
        {
            if (!_memory.TryGetValue(source.Id, out var cached) || cached.Key != key)
            {
                var disk = await cacheStore.GetAsync(source.Id, ct);
                if (disk is not null && disk.Key == key)
                {
                    _memory[source.Id] = disk;
                    cached = disk;
                }
                else
                {
                    cached = null;
                }
            }

            if (cached is not null)
            {
                // 有快取就立即回傳；太舊的話在背景更新，下次開啟就是新的
                if (DateTimeOffset.UtcNow - cached.FetchedAt > FreshFor) _ = StartDescribe(source, model, key);
                return cached.Catalog with { SourceName = source.Name, FetchedAt = cached.FetchedAt };
            }
        }

        var task = StartDescribe(source, model, key);
        try
        {
            return await task.WaitAsync(FirstLoadWait, ct);
        }
        catch (TimeoutException)
        {
            // 手動重新整理時若還沒讀完，先顯示舊的內容（標示更新中），不要整個變空白
            if (_memory.TryGetValue(source.Id, out var old) && old.Key == key)
                return old.Catalog with { SourceName = source.Name, FetchedAt = old.FetchedAt, Loading = true };
            return new SourceCatalog(source.Id, source.Name, source.Kind, [],
                "仍在讀取這個資料來源的資料集（第一次需要逐一呼叫每個 tool 推斷欄位，會比較久），完成後會自動顯示。", Loading: true);
        }
    }

    /// <summary>啟動（或沿用進行中的）目錄讀取；不受呼叫端取消影響，讀完一定寫入快取。</summary>
    private Task<SourceCatalog> StartDescribe(DataSourceConnection source, SemanticModel model, string key)
    {
        var inflightKey = source.Id + "|" + key;
        lock (_inflight)
        {
            if (_inflight.TryGetValue(inflightKey, out var running) && !running.IsCompleted) return running;
            var task = Task.Run(() => DescribeAndCacheAsync(source, model, key), CancellationToken.None);
            _inflight[inflightKey] = task;
            return task;
        }
    }

    private async Task<SourceCatalog> DescribeAndCacheAsync(DataSourceConnection source, SemanticModel model, string key)
    {
        using var timeout = new CancellationTokenSource(DescribeTimeout);
        try
        {
            var catalog = await connectors.Get(source.Kind).DescribeAsync(source, model, timeout.Token);
            var entry = new CachedSourceCatalog(key, DateTimeOffset.UtcNow, catalog);
            _memory[source.Id] = entry;
            await cacheStore.SaveAsync(source.Id, entry, CancellationToken.None);
            return catalog with { FetchedAt = entry.FetchedAt };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "讀取資料來源 {Source} 的目錄失敗", source.Name);
            // 讀取失敗時，若還有舊的快取就繼續用舊的，只附上提醒
            if (_memory.TryGetValue(source.Id, out var old) && old.Key == key)
                return old.Catalog with { Error = "更新目錄失敗，顯示的是先前讀到的內容：" + ex.Message, FetchedAt = old.FetchedAt };
            var message = ex is OperationCanceledException ? "讀取目錄逾時（超過 5 分鐘）。" : ex.Message;
            return new SourceCatalog(source.Id, source.Name, source.Kind, [], message);
        }
    }

    /// <summary>
    /// 套上語意模型裡最新的說明（資料集 / 欄位）。說明只是文字，改了不需要重新呼叫 tool，
    /// 所以不放進快取 key，而是每次讀取時再套。
    /// </summary>
    private static CatalogDataset Annotate(CatalogDataset d, SemanticModel model)
    {
        var a = model.Find(d.Source, d.Key);
        if (a is null) return d;
        return d with
        {
            Description = string.IsNullOrWhiteSpace(a.Description) ? d.Description : a.Description,
            Fields = d.Fields.Select(f => a.FieldDescriptions.TryGetValue(f.Name, out var desc) && !string.IsNullOrWhiteSpace(desc)
                ? f with { Description = desc } : f).ToList(),
        };
    }

    /// <summary>連線設定與範例參數（決定實際怎麼呼叫 tool）都沒變，快取才有效。</summary>
    private static string CacheKey(DataSourceConnection source, SemanticModel model)
    {
        var sampleArgs = model.Datasets.Where(d => d.Source == source.Id && d.SampleArgs is { Count: > 0 })
            .OrderBy(d => d.Dataset, StringComparer.Ordinal)
            .Select(d => d.Dataset + "=" + FusionJson.Canonical(d.SampleArgs!));
        var raw = source.Fingerprint() + "\n" + string.Join("\n", sampleArgs);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
    }

    /// <summary>把目錄濃縮成給 LLM 看的文字（控制 token 用量）。</summary>
    public static string Describe(Abstractions.Catalog catalog, bool includeSamples, int maxChars = 60_000)
    {
        var sb = new StringBuilder();
        foreach (var source in catalog.Sources)
        {
            sb.AppendLine($"## 資料來源 `{source.SourceId}`（{source.SourceName}，類型 {source.Kind}）");
            if (source.Error is not null) sb.AppendLine($"⚠ 無法讀取：{source.Error}");
            foreach (var ds in source.Datasets)
            {
                sb.AppendLine($"### 資料集 key=`{ds.Key}` 名稱：{ds.Name}");
                if (!string.IsNullOrWhiteSpace(ds.Description)) sb.AppendLine($"說明：{ds.Description}");
                sb.AppendLine($"取資料：source=`{source.SourceId}` tool=`{ds.FetchTool}` 預設 args={FusionJson.Truncate(ds.DefaultArgs.ToJsonString(), 1500)}");
                if (ds.InputSchema is not null && source.Kind != DataSourceKind.Tableau)
                    sb.AppendLine($"inputSchema：{FusionJson.Truncate(ds.InputSchema.ToJsonString(), 1500)}");
                if (!string.IsNullOrWhiteSpace(ds.FetchHint)) sb.AppendLine($"提示：{ds.FetchHint}");
                if (ds.Fields.Count > 0)
                {
                    sb.Append("欄位：");
                    sb.AppendLine(string.Join("、", ds.Fields.Select(f =>
                        $"{f.Name}({f.Type ?? "?"}{(f.Role is null ? "" : "," + f.Role)}){(string.IsNullOrWhiteSpace(f.Description) ? "" : "「" + f.Description + "」")}")));
                }
                if (includeSamples && ds.SampleRows.Count > 0)
                    sb.AppendLine("範例：" + FusionJson.Truncate(string.Join(" ", ds.SampleRows.Take(2).Select(r => r.ToJsonString())), 800));
                if (ds.Error is not null) sb.AppendLine($"⚠ {ds.Error}");
            }
            sb.AppendLine();
        }

        if (catalog.Relationships.Count > 0)
        {
            sb.AppendLine("## 關聯（可跨資料來源 JOIN）");
            foreach (var r in catalog.Relationships)
                sb.AppendLine($"- {r.From} → {r.To}（{r.Cardinality}）{r.Description}");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(catalog.Notes))
        {
            sb.AppendLine("## 業務說明 / 指標定義");
            sb.AppendLine(catalog.Notes);
        }

        return FusionJson.Truncate(sb.ToString(), maxChars);
    }
}
