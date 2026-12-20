using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Mcp;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// 把 MCP tool 的回傳轉成資料列。除了一般的 text 內容，也處理「資料不在回應裡」的情況：
///   - resource_link：回傳一個下載連結（例如 Tableau MCP 設定了 S3 時，get-view-data 回傳 view-data.csv 的預先簽署網址），
///     這裡會去下載再解析；
///   - resource（內嵌資源）：內容放在 resource.text 或 base64 的 resource.blob。
/// 另外會記錄 Tableau query-datasource 的截斷提示（mcp.resultInfo.truncated）。
/// </summary>
public sealed class McpResultReader(IHttpClientFactory httpFactory, ILogger<McpResultReader> logger)
{
    public const string HttpClientName = "mcp-resource";

    /// <summary>單一下載檔案的大小上限。</summary>
    private const long MaxDownloadBytes = 200L * 1024 * 1024;

    public async Task<List<JsonObject>> ReadRowsAsync(JsonObject result, string tool, CancellationToken ct, string? dataPath = null)
    {
        var resolved = await ResolveResourcesAsync(result, ct);
        WarnIfTruncated(resolved, tool);
        // 指定了資料位置：照使用者選的那一層取；否則自動找
        return string.IsNullOrWhiteSpace(dataPath) ? RowParser.FromToolResult(resolved) : RowParser.FromPath(RowParser.Payload(resolved), dataPath);
    }

    /// <summary>回傳內容的結構（下載連結會先下載），給「資料位置」選擇器用。</summary>
    public async Task<DataShape> ExploreAsync(JsonObject result, CancellationToken ct)
    {
        var resolved = await ResolveResourcesAsync(result, ct);
        var payload = RowParser.Payload(resolved);
        return new DataShape(RowParser.Shape(payload), RowParser.AutoPath(payload), RowParser.Raw(resolved));
    }

    /// <summary>把 resource_link / resource 內容換成 text 內容（其餘原封不動）。</summary>
    public async Task<JsonObject> ResolveResourcesAsync(JsonObject result, CancellationToken ct)
    {
        if (result["content"] is not JsonArray content || !content.OfType<JsonObject>().Any(IsResource)) return result;

        var copy = (JsonObject)result.DeepClone();
        var blocks = (JsonArray)copy["content"]!;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not JsonObject block || !IsResource(block)) continue;
            var text = block["type"]?.GetValue<string>() == "resource_link"
                ? await DownloadAsync(block, ct)
                : Embedded(block["resource"] as JsonObject);
            if (text is not null) blocks[i] = new JsonObject { ["type"] = "text", ["text"] = text };
        }
        return copy;
    }

    private static bool IsResource(JsonObject block) => block["type"]?.GetValue<string>() is "resource_link" or "resource";

    private static string? Embedded(JsonObject? resource)
    {
        if (resource is null) return null;
        if (resource["text"]?.GetValue<string>() is { } text) return text;
        if (resource["blob"]?.GetValue<string>() is { } blob && IsTextual(resource["mimeType"]?.GetValue<string>(), resource["uri"]?.GetValue<string>()))
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(blob)); }
            catch (FormatException) { return null; }
        }
        return null;
    }

    private async Task<string?> DownloadAsync(JsonObject link, CancellationToken ct)
    {
        var uriText = link["uri"]?.GetValue<string>();
        var mime = link["mimeType"]?.GetValue<string>();
        var name = link["name"]?.GetValue<string>();
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri)) return null;
        // 只下載資料檔（CSV / JSON / 純文字）；圖片等其他連結略過
        if (!IsTextual(mime, name ?? uri.AbsolutePath)) return null;
        if (!IsAllowed(uri))
            throw new McpException($"Tool 回傳的資料下載網址不安全（只接受 https）：{uri.GetLeftPart(UriPartial.Authority)}");

        logger.LogInformation("下載 MCP 回傳的資料檔 {Host}{Path}", uri.Host, uri.AbsolutePath);
        var http = httpFactory.CreateClient(HttpClientName);
        // 預先簽署網址本身就是授權，不要附加任何認證資訊
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? "（下載連結可能已過期，請重新整理）" : "";
            throw new McpException($"無法下載 tool 回傳的資料檔：HTTP {(int)response.StatusCode}{hint}");
        }
        if (response.Content.Headers.ContentLength > MaxDownloadBytes)
            throw new McpException($"tool 回傳的資料檔太大（{response.Content.Headers.ContentLength / 1024 / 1024} MB），請加上篩選縮小範圍。");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxDownloadBytes)
                throw new McpException("tool 回傳的資料檔太大（超過 200 MB），請加上篩選縮小範圍。");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        // 去掉 UTF-8 BOM（Tableau 匯出的 CSV 常帶 BOM）
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>https 一律允許；http 只允許本機（開發與測試用的 MCP server）。</summary>
    internal static bool IsAllowed(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    internal static bool IsTextual(string? mimeType, string? nameOrPath)
    {
        var mime = mimeType?.Split(';')[0].Trim().ToLowerInvariant();
        if (mime is "text/csv" or "application/csv" or "application/json" or "text/plain" or "text/tab-separated-values") return true;
        if (mime is not null && mime.StartsWith("text/", StringComparison.Ordinal)) return true;
        var ext = Path.GetExtension(nameOrPath ?? "").ToLowerInvariant();
        return mime is null or "application/octet-stream" && ext is ".csv" or ".json" or ".txt" or ".tsv";
    }

    private void WarnIfTruncated(JsonObject result, string tool)
    {
        foreach (var text in McpClient.TextContents(result))
        {
            var t = text.TrimStart();
            if (!t.StartsWith('{') || !t.Contains("\"resultInfo\"", StringComparison.Ordinal)) continue;
            try
            {
                if (JsonNode.Parse(t)?["mcp"]?["resultInfo"] is JsonObject info && info["truncated"]?.GetValue<bool>() == true)
                    logger.LogWarning("Tool {Tool} 的結果被截斷：只回傳 {Count} 列（原因：{Reason}）。請加上篩選或彙總，或調高 Tableau MCP 的 MAX_RESULT_LIMIT。",
                        tool, info["returnedCount"]?.ToString(), info["truncationReason"]?.ToString() ?? "limit");
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
            {
                // 不是預期的格式就略過
            }
        }
    }
}
