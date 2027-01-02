using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Sources;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

public sealed record RunOptions(
    IReadOnlyDictionary<string, JsonNode?>? Parameters = null,
    IReadOnlyList<FilterSpec>? Filters = null,
    string? PageId = null,
    bool Refresh = false);

public sealed record DatasetRunInfo(string Name, string Source, string Tool, int RowCount, bool FromCache, long ElapsedMs, string? Error);

public sealed record VisualResult(string Id, IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<JsonObject> Rows, bool Truncated, string? Error)
{
    /// <summary>HTML 區塊：套上資料後的完整 iframe 文件（沙箱中顯示）。</summary>
    public string? Html { get; init; }
}

public sealed record RunResult(
    DateTimeOffset RanAt,
    IReadOnlyDictionary<string, JsonNode?> Parameters,
    IReadOnlyList<FilterSpec> Filters,
    IReadOnlyList<DatasetRunInfo> Datasets,
    IReadOnlyList<VisualResult> Visuals,
    IReadOnlyList<string> Warnings);

public sealed record AdHocQuery(
    IReadOnlyList<DatasetSpec> Datasets,
    string Sql,
    IReadOnlyDictionary<string, JsonNode?>? Parameters = null,
    IReadOnlyList<DerivedTable>? Views = null);

/// <summary>
/// 執行報表（無 LLM）：
///   1. 平行向各 MCP 資料來源取資料（有快取）
///   2. 交給融合引擎：載入 → 套用篩選 → 每個視覺效果跑 SQL
/// 同樣的規格 + 參數 + 篩選 + 資料 → 同樣的結果。
/// </summary>
public sealed class ReportExecutionService(DatasetLoader loader, IFusionEngine engine, ISettingsStore settingsStore, IModelStore modelStore, TimeProvider clock)
{
    public async Task<RunResult> RunAsync(ReportSpec spec, RunOptions options, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var parameters = ParameterResolver.Resolve(spec.Parameters, options.Parameters, today);
        var filters = spec.Filters.Concat(options.Filters ?? []).ToList();

        var widgets = (options.PageId is null
            ? spec.AllWidgets
            : spec.Pages.FirstOrDefault(p => p.Id == options.PageId)?.Widgets ?? []).ToList();

        // 只載入這一頁用得到的 dataset（找不到引用時保守地全載）
        var needed = DatasetsUsedBy(spec, widgets, filters);
        var datasetSpecs = spec.Datasets.Where(d => needed is null || needed.Contains(d.Name)).ToList();

        var loads = await LoadAsync(datasetSpecs, parameters, options.Refresh, ct);
        var settings = await settingsStore.GetAsync(ct);

        var queries = new List<FusionQuery>();
        var preErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var w in widgets)
        {
            // 文字區塊、沒有 SQL 的 HTML 區塊（純文字說明）不必查詢
            if (w.Type == WidgetType.Text || (w.Type == WidgetType.Html && string.IsNullOrWhiteSpace(w.Sql))) continue;
            var sql = w.Type == WidgetType.Slicer && string.IsNullOrWhiteSpace(w.Sql) ? SlicerSql(w) : w.Sql;
            if (sql is null) { preErrors[w.Id] = "slicer 需要 field（dataset.field）。"; continue; }
            var sqlParams = ParameterResolver.SqlParameters(sql, parameters, out var missing);
            if (missing.Count > 0) { preErrors[w.Id] = "SQL 引用了不存在的參數：" + string.Join(", ", missing.Select(m => "$" + m)); continue; }
            queries.Add(new FusionQuery(w.Id, sql, sqlParams));
        }

        var fusion = await engine.ExecuteAsync(new FusionRequest(
            loads.Where(l => l.Error is null).Select(l => new LoadedDataset(l.Name, l.Rows)).ToList(),
            filters, queries, settings.General.MaxRowsPerVisual,
            await RelationshipsAsync(spec, datasetSpecs, ct),
            ViewsFor(spec.Views, spec.Datasets, datasetSpecs).Select(v => new FusionView(v.Name, v.Sql)).ToList()), ct);

        var byId = fusion.Results.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var visuals = widgets.Select(w =>
            preErrors.TryGetValue(w.Id, out var err) ? new VisualResult(w.Id, [], [], false, err)
            : byId.TryGetValue(w.Id, out var r) ? WithHtml(w, new VisualResult(w.Id, r.Columns, r.Rows, r.Truncated, FailedDatasetError(r.Error, loads) ?? r.Error ?? RoleError(w, r.Columns)), spec.Theme)
            : w.Type == WidgetType.Html && string.IsNullOrWhiteSpace(w.Sql) ? WithHtml(w, new VisualResult(w.Id, [], [], false, null), spec.Theme)
            : w.Type == WidgetType.Text ? new VisualResult(w.Id, [], [], false, null)
            : new VisualResult(w.Id, [], [], false, "未執行")).ToList();

        return new RunResult(
            clock.GetLocalNow(), parameters, filters,
            loads.Select(l => new DatasetRunInfo(l.Name, l.Source, l.Tool, l.Rows.Count, l.FromCache, l.ElapsedMs, l.Error)).ToList(),
            visuals, fusion.Warnings);
    }

    /// <summary>單次查詢（Q&A、SQL 預覽用）。</summary>
    public async Task<(QueryResult Result, IReadOnlyList<DatasetRunInfo> Datasets)> QueryAsync(AdHocQuery query, int maxRows, CancellationToken ct)
    {
        var parameters = query.Parameters?.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, JsonNode?>();
        // 只載入 SQL（含它用到的衍生表）真正引用的資料集，例如查某張表的欄位時不必把整份報表的資料都撈一次
        var (usedDatasets, usedViews) = Referenced(query.Datasets, query.Sql, query.Views);
        var loads = await LoadAsync(usedDatasets, parameters, false, ct);
        var infos = loads.Select(l => new DatasetRunInfo(l.Name, l.Source, l.Tool, l.Rows.Count, l.FromCache, l.ElapsedMs, l.Error)).ToList();

        var failed = loads.Where(l => l.Error is not null).ToList();
        if (failed.Count > 0)
            return (new QueryResult("q", [], [], false, string.Join("；", failed.Select(f => $"{f.Name}：{f.Error}"))), infos);

        var sqlParams = ParameterResolver.SqlParameters(query.Sql, parameters, out var missing);
        if (missing.Count > 0)
            return (new QueryResult("q", [], [], false, "SQL 引用了不存在的參數：" + string.Join(", ", missing)), infos);

        var fusion = await engine.ExecuteAsync(new FusionRequest(
            loads.Select(l => new LoadedDataset(l.Name, l.Rows)).ToList(), [],
            [new FusionQuery("q", query.Sql, sqlParams)], maxRows, null,
            usedViews.Select(v => new FusionView(v.Name, v.Sql)).ToList()), ct);
        return (fusion.Results[0], infos);
    }

    /// <summary>內建組件：roles 指到的欄位必須在查詢結果裡（AI 產生時會把這個錯誤回饋給它修正）。</summary>
    /// <summary>
    /// 資料集沒載入（例如沒有權限、來源連不上）時，DuckDB 只會說「資料表不存在」；改成顯示那個資料集真正的原因。
    /// </summary>
    private static string? FailedDatasetError(string? error, IReadOnlyList<DatasetLoadResult> loads)
    {
        if (error is null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(error, "Table with name (\\S+) does not exist");
        if (!m.Success) return null;
        var name = m.Groups[1].Value.Trim('"', '`');
        var failed = loads.FirstOrDefault(l => l.Error is not null && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        return failed is null ? null : $"資料集「{failed.Name}」沒有載入：{failed.Error}";
    }

    private static string? RoleError(WidgetSpec w, IReadOnlyList<ColumnInfo> columns) =>
        VisualComponents.Find(w.Type) is { } c && columns.Count > 0 ? VisualComponents.MissingColumns(c, w, columns.Select(x => x.Name)) : null;

    /// <summary>HTML 區塊：把範本套上查詢結果。</summary>
    private static VisualResult WithHtml(WidgetSpec w, VisualResult r, ReportTheme? theme) =>
        w.Type != WidgetType.Html || r.Error is not null ? r
            : r with { Html = HtmlTemplate.Document(HtmlTemplate.Render(w.Html ?? "", r.Rows).Html, theme) };

    /// <summary>
    /// 找出 SQL 引用到的資料集（會展開引用到的衍生表）。比對的是名稱是否以完整識別字出現，
    /// 多抓不會錯（只是多載入），所以找不到任何引用時保守地全部載入。
    /// </summary>
    internal static (IReadOnlyList<DatasetSpec> Datasets, IReadOnlyList<DerivedTable> Views) Referenced(
        IReadOnlyList<DatasetSpec> datasets, string sql, IReadOnlyList<DerivedTable>? views)
    {
        var allViews = views ?? [];
        var text = new StringBuilder(sql);
        var pendingViews = (views ?? []).ToList();
        bool added;
        do
        {
            added = false;
            var current = text.ToString();
            foreach (var v in pendingViews.Where(v => Mentions(current, v.Name)).ToList())
            {
                text.Append('\n').Append(v.Sql);
                pendingViews.Remove(v);
                added = true;
            }
        } while (added);

        var all = text.ToString();
        var usedViews = allViews.Where(v => !pendingViews.Contains(v)).ToList();
        var used = datasets.Where(d => Mentions(all, d.Name)).ToList();
        return used.Count > 0 ? (used, usedViews) : (datasets, allViews);
    }

    /// <summary>
    /// 這一頁要建立的衍生資料表：引用到沒有載入的資料集（這一頁用不到）的就不建，
    /// 否則建立時會因為找不到資料表而出現警告。引用到不建的衍生資料表的，也一起不建。
    /// </summary>
    internal static IReadOnlyList<DerivedTable> ViewsFor(IReadOnlyList<DerivedTable> views, IReadOnlyList<DatasetSpec> all, IReadOnlyList<DatasetSpec> loaded)
    {
        var skipped = all.Where(d => !loaded.Any(l => l.Name == d.Name)).Select(d => d.Name).ToList();
        if (skipped.Count == 0) return views;
        var keep = views.ToList();
        bool removed;
        do
        {
            removed = false;
            foreach (var v in keep.ToList())
            {
                if (!skipped.Any(n => Mentions(v.Sql, n))) continue;
                keep.Remove(v);
                skipped.Add(v.Name);
                removed = true;
            }
        } while (removed);
        return keep;
    }

    private static bool Mentions(string sql, string name) =>
        !string.IsNullOrEmpty(name) &&
        Regex.IsMatch(sql, $"(?<![A-Za-z0-9_]){Regex.Escape(name)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private async Task<DatasetLoadResult[]> LoadAsync(IEnumerable<DatasetSpec> datasets, IReadOnlyDictionary<string, JsonNode?> parameters, bool refresh, CancellationToken ct) =>
        await Task.WhenAll(datasets.Select(d =>
            loader.LoadAsync(d.Name, d.Source, d.Tool, ParameterResolver.ApplyTemplate(d.Args, parameters), refresh, ct, d.DataPath)));

    /// <summary>報表明確定義的關聯 + 依語意模型（來源 / 資料集 / 欄位）自動推導的關聯。</summary>
    private async Task<IReadOnlyList<FusionRelationship>> RelationshipsAsync(ReportSpec spec, IReadOnlyList<DatasetSpec> datasets, CancellationToken ct)
    {
        var result = new List<FusionRelationship>();
        foreach (var r in spec.Relationships)
            if (FieldRef.TryParse(r.From, out var from) && FieldRef.TryParse(r.To, out var to))
                result.Add(new FusionRelationship(from.Dataset, from.Column, to.Dataset, to.Column));

        var model = await modelStore.GetAsync(ct);
        foreach (var rel in model.Relationships)
        {
            var (many, one) = rel.Cardinality == Domain.Modeling.Cardinality.OneToMany ? (rel.To, rel.From) : (rel.From, rel.To);
            foreach (var m in datasets.Where(d => Matches(d, many.Source, many.Dataset)))
            foreach (var o in datasets.Where(d => Matches(d, one.Source, one.Dataset) && d.Name != m.Name))
                result.Add(new FusionRelationship(m.Name, many.Field, o.Name, one.Field));
        }
        return result.DistinctBy(r => (r.ManyDataset, r.ManyColumn, r.OneDataset, r.OneColumn)).ToList();
    }

    /// <summary>報表 dataset 是否對應到模型中的資料集（Toolbox 以 tool 名稱、Tableau 以 datasourceLuid 識別）。</summary>
    internal static bool Matches(DatasetSpec d, string source, string datasetKey) =>
        d.Source == source &&
        (d.Tool == datasetKey || d.Args["datasourceLuid"]?.ToString() == datasetKey);

    private static string? SlicerSql(WidgetSpec w)
    {
        if (!FieldRef.TryParse(w.Field, out var f)) return null;
        var col = FusionNaming.Quote(f.Column);
        // slicer 的選項來自未篩選的原始資料，這樣選了一個值之後其他選項不會消失
        return $"SELECT DISTINCT {col} AS value FROM {FusionNaming.Quote(FusionNaming.RawTable(f.Dataset))} WHERE {col} IS NOT NULL ORDER BY 1 LIMIT 1000";
    }

    private static HashSet<string>? DatasetsUsedBy(ReportSpec spec, List<WidgetSpec> widgets, List<FilterSpec> filters)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in filters)
            if (FieldRef.TryParse(f.Field, out var fr)) used.Add(fr.Dataset);
        // 衍生表引用的 dataset 也要載入（展開成完整 SQL 文字後再比對）
        var viewSql = spec.Views.ToDictionary(v => v.Name, v => v.Sql, StringComparer.OrdinalIgnoreCase);
        string Expand(string sql)
        {
            for (var i = 0; i < 5; i++)
                foreach (var (name, body) in viewSql)
                    if (sql.Contains(name, StringComparison.OrdinalIgnoreCase) && !sql.Contains(body, StringComparison.Ordinal))
                        sql += "\n" + body;
            return sql;
        }
        foreach (var w in widgets)
        {
            if (FieldRef.TryParse(w.Field, out var fr))
            {
                if (viewSql.TryGetValue(fr.Dataset, out var vs)) foreach (var d in spec.Datasets.Where(d => Expand(vs).Contains(d.Name, StringComparison.OrdinalIgnoreCase))) used.Add(d.Name);
                else used.Add(fr.Dataset);
            }
            var sqlText = Expand(w.Sql);
            foreach (var d in spec.Datasets)
                if (sqlText.Contains(d.Name, StringComparison.OrdinalIgnoreCase)) used.Add(d.Name);
        }
        return used.Count == 0 ? null : used;
    }
}
