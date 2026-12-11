using System.Text;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Domain.Sources;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Catalog;

/// <summary>彙整所有啟用中資料來源的目錄（資料集、欄位、範例資料）與語意模型。</summary>
public sealed class CatalogService(
    ISettingsStore settingsStore,
    IModelStore modelStore,
    IConnectorRegistry connectors,
    IMemoryCache cache,
    ILogger<CatalogService> logger)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);

    public async Task<Abstractions.Catalog> GetAsync(bool refresh, CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var model = await modelStore.GetAsync(ct);

        var tasks = settings.Sources.Where(s => s.Enabled).Select(async source =>
        {
            var key = $"catalog|{source.Id}|{source.Fingerprint().GetHashCode(StringComparison.Ordinal)}|{FusionJson.Canonical(FusionJson.ToObject(model))
                .GetHashCode(StringComparison.Ordinal)}";
            if (!refresh && cache.TryGetValue(key, out SourceCatalog? cached) && cached is not null) return cached;
            try
            {
                var catalog = await connectors.Get(source.Kind).DescribeAsync(source, model, ct);
                cache.Set(key, catalog, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheDuration, Size = 100 });
                return catalog;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "讀取資料來源 {Source} 的目錄失敗", source.Name);
                return new SourceCatalog(source.Id, source.Name, source.Kind, [], ex.Message);
            }
        });

        var sources = await Task.WhenAll(tasks);
        var visible = sources.Select(s => s with
        {
            Datasets = s.Datasets.Where(d => model.Find(s.SourceId, d.Key)?.Hidden != true).ToList(),
        }).ToList();

        return new Abstractions.Catalog(visible, model.Relationships, model.Notes);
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
