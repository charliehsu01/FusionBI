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
///   - 目錄：list-datasources → 每個已發佈資料來源用 get-datasource-metadata 取欄位
///   - 取資料：query-datasource（VizQL Data Service），結果 { data: [...] }
/// 也可以在報表中直接呼叫其他回傳表格的 tool（例如 get-view-data 回傳 CSV）。
/// </summary>
public sealed class TableauConnector(McpClientPool pool, ILogger<TableauConnector> logger) : IDataSourceConnector
{
    public const string QueryTool = "query-datasource";
    public const string ListTool = "list-datasources";
    public const string MetadataTool = "get-datasource-metadata";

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

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var result = await pool.UseAsync(connection, c => c.CallToolAsync(tool, args, ct), ct);
        return RowParser.FromToolResult(result);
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

        return new SourceCatalog(connection.Id, connection.Name, Kind, datasets);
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
                fields.Select(f => f.Field).ToList(), [], Hint);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "讀取 Tableau 資料來源 {Name} 的欄位失敗", name);
            return new CatalogDataset(connection.Id, luid, displayName, description, QueryTool,
                new JsonObject { ["datasourceLuid"] = luid, ["query"] = new JsonObject { ["fields"] = new JsonArray() } },
                null, [], [], Hint, "讀取欄位失敗：" + ex.Message);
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
