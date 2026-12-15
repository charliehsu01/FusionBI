using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace FusionBI.Infrastructure.Mcp;

/// <summary>MCP Streamable HTTP 傳輸（Google MCP Toolbox、Tableau MCP 的 TRANSPORT=http 都用這個）。</summary>
public sealed class StreamableHttpTransport(HttpClient http, Uri endpoint, IReadOnlyDictionary<string, string> headers) : IMcpTransport
{
    private string? _sessionId;
    private string? _protocolVersion;
    private volatile bool _sessionExpired;

    public bool IsAlive => !_sessionExpired;

    public void SetProtocolVersion(string version) => _protocolVersion = version;

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        var id = message["id"]?.ToJsonString();
        using var req = Build(message);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sids))
            _sessionId ??= sids.FirstOrDefault();

        if (resp.StatusCode == HttpStatusCode.NotFound && _sessionId is not null)
        {
            // 規格：session 失效時伺服器回 404，client 需重新 initialize
            _sessionExpired = true;
            throw new McpException("MCP session 已失效，將重新連線。");
        }

        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new McpException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}：{Shorten(body)}", httpStatus: (int)resp.StatusCode);
        }

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "application/json";
        if (mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
            return await ReadSseAsync(resp, id, ct) ?? throw new McpException("SSE 串流結束但沒有收到回應。");

        var text = await resp.Content.ReadAsStringAsync(ct);
        var node = JsonNode.Parse(text);
        // 有些伺服器會回 batch 陣列
        if (node is JsonArray batch)
            node = batch.OfType<JsonObject>().FirstOrDefault(m => m["id"]?.ToJsonString() == id);
        return node as JsonObject ?? throw new McpException("無法解析 MCP 回應：" + Shorten(text));
    }

    public async Task NotifyAsync(JsonObject message, CancellationToken ct)
    {
        using var req = Build(message);
        using var resp = await http.SendAsync(req, ct);
        // 規格預期 202 Accepted；其他狀態不中斷流程
    }

    private HttpRequestMessage Build(JsonObject message)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_sessionId is not null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        if (_protocolVersion is not null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        return req;
    }

    private static async Task<JsonObject?> ReadSseAsync(HttpResponseMessage resp, string? id, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null || line.Length == 0)
            {
                if (data.Length > 0)
                {
                    if (JsonNode.Parse(data.ToString()) is JsonObject msg && msg["id"]?.ToJsonString() == id)
                        return msg;
                    data.Clear();
                }
                if (line is null) return null;
                continue;
            }
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart());
            }
        }
    }

    private static string Shorten(string s) => s.Length > 500 ? s[..500] + "…" : s;

    public async ValueTask DisposeAsync()
    {
        if (_sessionId is null) return;
        try
        {
            // 規格：client 可用 DELETE 結束 session
            using var req = new HttpRequestMessage(HttpMethod.Delete, endpoint);
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var _ = await http.SendAsync(req, cts.Token);
        }
        catch
        {
            // 盡力而為
        }
    }
}
