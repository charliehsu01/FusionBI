using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Mcp;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// Tableau MCP（github.com/tableau/tableau-mcp）：
///   - 已發佈資料來源：list-datasources → get-datasource-metadata 取欄位；取資料用 query-datasource（VizQL Data Service），
///     同一個資料來源可以用不同的欄位 / 彙總 / 篩選拆成多個資料集（前端的「Tableau 查詢建構器」）。
///   - 工作簿檢視：list-views（+ list-workbooks 取名稱）→ 每張工作表是一個資料集，用 get-view-data 取它背後的資料（CSV）。
///     需要 Tableau MCP 開放這兩個 tool（INCLUDE_TOOLS）。
/// </summary>
public sealed class TableauConnector(McpClientPool pool, McpResultReader reader, ILogger<TableauConnector> logger) : IDataSourceConnector
{
    public const string QueryTool = "query-datasource";
    public const string ListTool = "list-datasources";
    public const string MetadataTool = "get-datasource-metadata";
    public const string ViewDataTool = "get-view-data";
    public const string ListViewsTool = "list-views";
    public const string ListWorkbooksTool = "list-workbooks";
    public const string DatasourceGroup = "已發佈資料來源";
    public const string ViewGroup = "工作簿檢視";

    /// <summary>每次描述目錄最多讀取幾個工作表的資料（推斷欄位）。</summary>
    private const int MaxViews = 40;

    /// <summary>每次描述目錄最多讀取幾個資料來源的欄位（避免大型站台一次打太多 API）。</summary>
    private const int MaxDatasources = 40;

    private static readonly HashSet<string> Aggregations = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUM", "AVG", "MEDIAN", "COUNT", "COUNTD", "MIN", "MAX", "STDEV", "VAR",
    };

    private const string Hint =
        "Tableau VizQL 查詢：args = { datasourceLuid, query: { fields: [...], filters: [...] }, limit }。" +
        "fields 每項 { fieldCaption, function?, fieldAlias? }；維度不加 function、量值加 SUM/AVG/COUNTD 等，結果會依所列維度彙總。" +
        "只取需要的欄位並在需要時用 fieldAlias 取英文別名，方便在 DuckDB JOIN。" +
        "日期區間篩選：{ field: { fieldCaption }, filterType: \"QUANTITATIVE_DATE\", quantitativeFilterType: \"RANGE\", minDate: \"{{start_date}}\", maxDate: \"{{end_date}}\" }；" +
        "類別篩選：{ field: { fieldCaption }, filterType: \"SET\", values: [...] }。";

    public DataSourceKind Kind => DataSourceKind.Tableau;

    public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct) =>
        pool.UseAsync(connection, c => c.ListToolsAsync(ct), ct);

    public async Task<DataShape> ExploreAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var result = await pool.UseAsync(connection, c => c.CallToolAsync(tool, args, ct), ct);
        return await reader.ExploreAsync(result, ct);
    }

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct, string? dataPath = null)
    {
        var result = await pool.UseAsync(connection, c => c.CallToolAsync(tool, args, ct), ct);
        // get-view-data 可能回傳 JSON 字串包的 CSV、多工作表陣列，或（Tableau MCP 設定了 S3 時）CSV 下載連結
        return await reader.ReadRowsAsync(result, tool, ct, dataPath);
    }

    public async Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct)
    {
        var listResult = await pool.UseAsync(connection, c => c.CallToolAsync(ListTool, new JsonObject(), ct), ct);
        var datasources = RowParser.FromToolResult(listResult)
            .Select(r => (Luid: Str(r, "id", "luid", "datasourceLuid"), Name: Str(r, "name", "contentUrl"), Project: r["project"]?["name"]?.ToString(), Description: Str(r, "description")))
            .Where(d => !string.IsNullOrEmpty(d.Luid))
            .Take(MaxDatasources)
            .ToList();

        using var gate = new SemaphoreSlim(4, 4);
        var datasets = await Task.WhenAll(datasources.Select(async ds =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await DescribeDatasourceAsync(connection, model, ds.Luid!, ds.Name ?? ds.Luid!, ds.Project, ds.Description, ct);
            }
            finally
            {
                gate.Release();
            }
        }));

        var tools = (await ListToolsAsync(connection, ct)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var views = tools.Contains(ListViewsTool) && tools.Contains(ViewDataTool)
            ? await DescribeViewsAsync(connection, model, tools.Contains(ListWorkbooksTool), ct)
            : [];

        return new SourceCatalog(connection.Id, connection.Name, Kind, [.. datasets, .. views]);
    }

    /// <summary>工作簿中的每張工作表（view）當成一個資料集，資料用 get-view-data 取得。</summary>
    private async Task<IReadOnlyList<CatalogDataset>> DescribeViewsAsync(
        DataSourceConnection connection, SemanticModel model, bool canListWorkbooks, CancellationToken ct)
    {
        List<JsonObject> viewRows;
        try
        {
            var r = await pool.UseAsync(connection, c => c.CallToolAsync(ListViewsTool, new JsonObject { ["limit"] = 500 }, ct), ct);
            viewRows = RowParser.FromToolResult(r);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "讀取 Tableau 工作簿檢視清單失敗");
            return [];
        }

        var workbookNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (canListWorkbooks)
        {
            try
            {
                var r = await pool.UseAsync(connection, c => c.CallToolAsync(ListWorkbooksTool, new JsonObject(), ct), ct);
                foreach (var w in RowParser.FromToolResult(r))
                    if (Str(w, "id", "luid") is { } id && Str(w, "name") is { } name) workbookNames[id] = name;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "讀取 Tableau 工作簿名稱失敗，改用識別碼顯示");
            }
        }

        var views = viewRows
            .Select(v => (Id: Str(v, "id", "luid", "viewId"), Name: Str(v, "name"),
                          Workbook: v["workbook"] is JsonObject wb ? Str(wb, "name") ?? (Str(wb, "id") is { } wid && workbookNames.TryGetValue(wid, out var n) ? n : Str(wb, "id")) : null))
            .Where(v => !string.IsNullOrEmpty(v.Id))
            .Take(MaxViews)
            .ToList();

        using var gate = new SemaphoreSlim(4, 4);
        return await Task.WhenAll(views.Select(async v =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var key = "view:" + v.Id;
                var annotation = model.Find(connection.Id, key);
                var display = $"{v.Workbook ?? "工作簿"} / {v.Name ?? v.Id}";
                var description = annotation?.Description ?? $"Tableau 工作表「{v.Name}」背後的資料（和畫面上的圖表相同的彙總結果）";
                var args = annotation?.SampleArgs?.DeepClone() as JsonObject ?? new JsonObject { ["viewId"] = v.Id };
                var schema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["viewFilters"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["description"] = "選填：工作表篩選，例如 {\"Region\": \"East\"}（欄位名稱用 Tableau 上的名稱）",
                        },
                    },
                };
                try
                {
                    var rows = await FetchAsync(connection, ViewDataTool, args, ct);
                    var fields = RowParser.InferFields(rows)
                        .Select(f => annotation?.FieldDescriptions.TryGetValue(f.Name, out var d) == true ? f with { Description = d } : f)
                        .ToList();
                    return new CatalogDataset(connection.Id, key, display, description, ViewDataTool, args, schema,
                        fields, rows.Take(3).ToList(), null, null, ViewGroup);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    return new CatalogDataset(connection.Id, key, display, description, ViewDataTool, args, schema,
                        [], [], null, "讀取工作表資料失敗：" + ex.Message, ViewGroup);
                }
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    private async Task<CatalogDataset> DescribeDatasourceAsync(
        DataSourceConnection connection, SemanticModel model, string luid, string name, string? project, string? description, CancellationToken ct)
    {
        var annotation = model.Find(connection.Id, luid);
        var displayName = project is null ? name : $"{project} / {name}";
        description = annotation?.Description ?? description;

        try
        {
            var meta = await pool.UseAsync(connection, c => c.CallToolAsync(MetadataTool, new JsonObject { ["datasourceLuid"] = luid }, ct), ct);
            var fields = ParseMetadataFields(meta)
                .Select(f => annotation?.FieldDescriptions.TryGetValue(f.Field.Name, out var d) == true ? f with { Field = f.Field with { Description = d } } : f)
                .ToList();

            var defaultArgs = annotation?.SampleArgs?.DeepClone() as JsonObject ?? BuildDefaultQuery(luid, fields);
            return new CatalogDataset(connection.Id, luid, displayName, description, QueryTool, defaultArgs, null,
                fields.Select(f => f.Field).ToList(), [], Hint, null, DatasourceGroup);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "讀取 Tableau 資料來源 {Name} 的欄位失敗", name);
            return new CatalogDataset(connection.Id, luid, displayName, description, QueryTool,
                new JsonObject { ["datasourceLuid"] = luid, ["query"] = new JsonObject { ["fields"] = new JsonArray() } },
                null, [], [], Hint, "讀取欄位失敗：" + ex.Message, DatasourceGroup);
        }
    }

    internal sealed record TableauField(CatalogField Field, string? DefaultAggregation);

    internal static List<TableauField> ParseMetadataFields(JsonObject toolResult)
    {
        var fields = new List<TableauField>();
        foreach (var text in McpClient.TextContents(toolResult))
        {
            JsonNode? root;
            try { root = JsonNode.Parse(text); }
            catch (JsonException) { continue; }

            IEnumerable<JsonObject> raw =
                root?["fieldGroups"] is JsonArray groups
                    ? groups.OfType<JsonObject>().SelectMany(g => (g["fields"] as JsonArray ?? []).OfType<JsonObject>())
                    : (root?["fields"] as JsonArray ?? root?["data"] as JsonArray ?? []).OfType<JsonObject>();

            foreach (var f in raw)
            {
                var caption = Str(f, "name", "fieldCaption", "fieldName");
                if (string.IsNullOrEmpty(caption)) continue;
                var role = Str(f, "role", "columnClass")?.ToUpperInvariant() switch
                {
                    "MEASURE" => "measure",
                    "DIMENSION" => "dimension",
                    _ => IsNumeric(Str(f, "dataType")) && Str(f, "defaultAggregation") is { } agg && Aggregations.Contains(agg) ? "measure" : "dimension",
                };
                fields.Add(new TableauField(
                    new CatalogField(caption, Str(f, "dataType")?.ToLowerInvariant(), Str(f, "description"), role),
                    Str(f, "defaultAggregation")));
            }
        }
        return fields;
    }

    /// <summary>預設查詢：所有維度 + 量值（以預設彙總），用於資料預覽與 AI 的起點。</summary>
    internal static JsonObject BuildDefaultQuery(string luid, IReadOnlyList<TableauField> fields)
    {
        var items = new JsonArray();
        foreach (var f in fields.Take(40))
        {
            var item = new JsonObject { ["fieldCaption"] = f.Field.Name };
            if (f.Field.Role == "measure")
                item["function"] = f.DefaultAggregation is { } a && Aggregations.Contains(a) ? a.ToUpperInvariant() : "SUM";
            items.Add(item);
        }
        return new JsonObject
        {
            ["datasourceLuid"] = luid,
            ["query"] = new JsonObject { ["fields"] = items },
            ["limit"] = 100_000,
        };
    }

    private static bool IsNumeric(string? dataType) =>
        dataType?.ToUpperInvariant() is "INTEGER" or "REAL" or "NUMBER" or "FLOAT" or "DOUBLE";

    private static string? Str(JsonObject o, params string[] keys)
    {
        foreach (var k in keys)
            if (o[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)) return s;
        return null;
    }
}
