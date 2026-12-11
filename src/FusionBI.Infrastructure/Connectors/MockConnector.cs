using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>開發 / 展示用：資料夾中的 {tool}.json 就是 tool 的回傳結果。</summary>
public sealed class MockConnector(IOptions<StorageOptions> storage) : IDataSourceConnector
{
    public DataSourceKind Kind => DataSourceKind.Mock;

    public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var dir = Folder(connection);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"找不到範例資料夾：{dir}");
        IReadOnlyList<McpToolInfo> tools = Directory.GetFiles(dir, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(f => new McpToolInfo(Path.GetFileNameWithoutExtension(f), "範例資料：" + Path.GetFileName(f),
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }))
            .ToList();
        return Task.FromResult(tools);
    }

    public async Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct)
    {
        var datasets = new List<CatalogDataset>();
        foreach (var tool in await ListToolsAsync(connection, ct))
        {
            var annotation = model.Find(connection.Id, tool.Name);
            var rows = await FetchAsync(connection, tool.Name, new JsonObject(), ct);
            var fields = RowParser.InferFields(rows)
                .Select(f => annotation?.FieldDescriptions.TryGetValue(f.Name, out var d) == true ? f with { Description = d } : f)
                .ToList();
            datasets.Add(new CatalogDataset(connection.Id, tool.Name, tool.Name, annotation?.Description ?? tool.Description,
                tool.Name, new JsonObject(), tool.InputSchema, fields, rows.Take(3).ToList(),
                "範例資料支援 start_date / end_date 參數，會套用在日期欄位上。"));
        }
        return new SourceCatalog(connection.Id, connection.Name, Kind, datasets);
    }

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var path = Path.Combine(Folder(connection), tool + ".json");
        if (!File.Exists(path)) throw new FileNotFoundException($"範例資料來源沒有「{tool}」。");
        var rows = RowParser.ToRows(JsonNode.Parse(await File.ReadAllTextAsync(path, ct)));

        var start = args["start_date"]?.ToString();
        var end = args["end_date"]?.ToString();
        if (start is null && end is null) return rows;

        return rows.Where(r =>
        {
            var key = r.Select(kv => kv.Key).FirstOrDefault(k => k == "date" || k.EndsWith("_date", StringComparison.Ordinal));
            if (key is null) return true;
            var v = r[key]?.ToString() ?? "";
            return (start is null || string.CompareOrdinal(v, start) >= 0) && (end is null || string.CompareOrdinal(v, end) <= 0);
        }).ToList();
    }

    private string Folder(DataSourceConnection c) =>
        Path.GetFullPath(Path.Combine(storage.Value.DataDirectory, c.SampleDataPath ?? "samples"));
}

public sealed class ConnectorRegistry(IEnumerable<IDataSourceConnector> connectors) : IConnectorRegistry
{
    private readonly Dictionary<DataSourceKind, IDataSourceConnector> _map = connectors.ToDictionary(c => c.Kind);

    public IDataSourceConnector Get(DataSourceKind kind) =>
        _map.TryGetValue(kind, out var c) ? c : throw new NotSupportedException($"不支援的資料來源類型：{kind}");
}
