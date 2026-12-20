using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Mcp;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// Google MCP Toolbox for Databases（以及一般 MCP server）：每個 tool = 一個資料集。
/// tools.yaml 中定義的參數化 SQL tool 就是受控的資料存取點。
/// </summary>
public class McpToolConnector(McpClientPool pool, McpResultReader reader, ILogger<McpToolConnector> logger) : IDataSourceConnector
{
    private static readonly SemaphoreSlim SampleGate = new(4, 4);

    public virtual DataSourceKind Kind => DataSourceKind.GoogleToolbox;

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
        return await reader.ReadRowsAsync(result, tool, ct, dataPath);
    }

    public async Task<SourceCatalog> DescribeAsync(DataSourceConnection connection, SemanticModel model, CancellationToken ct)
    {
        var tools = await ListToolsAsync(connection, ct);
        var datasets = await Task.WhenAll(tools.Select(t => DescribeToolAsync(connection, model, t, ct)));
        return new SourceCatalog(connection.Id, connection.Name, Kind, datasets);
    }

    private async Task<CatalogDataset> DescribeToolAsync(DataSourceConnection connection, SemanticModel model, McpToolInfo tool, CancellationToken ct)
    {
        var annotation = model.Find(connection.Id, tool.Name);
        var sampleArgs = annotation?.SampleArgs?.DeepClone() as JsonObject ?? new JsonObject();
        var description = annotation?.Description ?? tool.Description;

        // 必填參數都有範例值時，呼叫一次 tool 推斷欄位
        var missing = RequiredParameters(tool.InputSchema).Where(p => !sampleArgs.ContainsKey(p)).ToList();
        if (missing.Count > 0)
        {
            return new CatalogDataset(connection.Id, tool.Name, tool.Name, description, tool.Name, sampleArgs, tool.InputSchema,
                [], [], "必填參數：" + string.Join(", ", RequiredParameters(tool.InputSchema)),
                $"需要先填參數（{string.Join(", ", missing)}）才能取得欄位；管理員可到「資料模型」頁設定範例參數，之後就會自動顯示欄位。");
        }

        await SampleGate.WaitAsync(ct);
        try
        {
            var rows = await FetchAsync(connection, tool.Name, sampleArgs, ct);
            var fields = RowParser.InferFields(rows)
                .Select(f => annotation?.FieldDescriptions.TryGetValue(f.Name, out var d) == true ? f with { Description = d } : f)
                .ToList();
            return new CatalogDataset(connection.Id, tool.Name, tool.Name, description, tool.Name, sampleArgs, tool.InputSchema,
                fields, rows.Take(3).ToList(), RequiredParameters(tool.InputSchema).Count > 0 ? "參數依 inputSchema 傳入" : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "推斷 {Tool} 欄位失敗", tool.Name);
            return new CatalogDataset(connection.Id, tool.Name, tool.Name, description, tool.Name, sampleArgs, tool.InputSchema,
                [], [], null, "推斷欄位失敗：" + ex.Message);
        }
        finally
        {
            SampleGate.Release();
        }
    }

    internal static IReadOnlyList<string> RequiredParameters(JsonNode? schema) =>
        (schema?["required"] as JsonArray ?? [])
            .Select(n => n?.GetValue<string>())
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();
}

/// <summary>任何回傳表格資料的 MCP server（行為與 Toolbox 相同）。</summary>
public sealed class GenericMcpConnector(McpClientPool pool, McpResultReader reader, ILogger<McpToolConnector> logger) : McpToolConnector(pool, reader, logger)
{
    public override DataSourceKind Kind => DataSourceKind.GenericMcp;
}
