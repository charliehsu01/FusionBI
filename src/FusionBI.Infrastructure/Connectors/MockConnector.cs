using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// 本機檔案資料來源：資料夾中的每個 .json / .csv 檔就是一個資料集（tool 名稱 = 檔名）。
/// 適合放政府開放資料平臺下載的 CSV、或展示用的範例資料。
/// </summary>
public sealed class MockConnector(IOptions<StorageOptions> storage) : IDataSourceConnector
{
    public DataSourceKind Kind => DataSourceKind.Mock;

    public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var dir = Folder(connection);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"找不到範例資料夾：{dir}");
        IReadOnlyList<McpToolInfo> tools = Directory.GetFiles(dir)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .Select(f => new McpToolInfo(Path.GetFileNameWithoutExtension(f), "本機檔案：" + Path.GetFileName(f),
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

    public async Task<DataShape> ExploreAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct)
    {
        var json = Path.Combine(Folder(connection), tool + ".json");
        var text = File.Exists(json) ? await File.ReadAllTextAsync(json, ct) : null;
        JsonNode? payload = text is not null
            ? JsonNode.Parse(text)
            : new JsonArray((await FetchAsync(connection, tool, args, ct)).Select(r => (JsonNode)r.DeepClone()).ToArray());
        return new DataShape(RowParser.Shape(payload), RowParser.AutoPath(payload), text is null ? null : FusionBI.Application.Common.FusionJson.Truncate(text, 8000));
    }

    public async Task<IReadOnlyList<JsonObject>> FetchAsync(DataSourceConnection connection, string tool, JsonObject args, CancellationToken ct, string? dataPath = null)
    {
        var folder = Folder(connection);
        var json = Path.Combine(folder, tool + ".json");
        var csv = Path.Combine(folder, tool + ".csv");
        List<JsonObject> rows;
        if (File.Exists(json))
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(json, ct));
            rows = !string.IsNullOrWhiteSpace(dataPath) ? RowParser.FromPath(node, dataPath)
                : node is JsonValue v && v.TryGetValue<string>(out var text) ? RowParser.ParseText(text).ToList() // 整份是 JSON 文字（模擬再編碼一次的回傳）
                : RowParser.ToRows(node);
        }
        else if (File.Exists(csv))
            rows = RowParser.TryParseCsv((await File.ReadAllTextAsync(csv, ct)).TrimStart('\uFEFF'))
                   ?? throw new InvalidDataException($"無法解析 CSV「{tool}.csv」：請確認第一列是欄位名稱、每列欄位數一致。");
        else
            throw new FileNotFoundException($"資料夾中沒有「{tool}.json」或「{tool}.csv」。");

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
