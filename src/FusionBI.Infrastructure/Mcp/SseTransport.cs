using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Mcp;

/// <summary>
/// MCP 舊版 HTTP+SSE 傳輸（規格 2024-11-05）：
/// 先以 GET 開啟一條長駐 SSE 串流，伺服器在 <c>endpoint</c> 事件告知訊息網址；
/// 之後每個 JSON-RPC 訊息用 POST 送到該網址，回應則從 SSE 串流的 <c>message</c> 事件回來。
/// 許多早期的 MCP server（網址通常是 /sse）只支援這種方式。
/// </summary>
public sealed class SseTransport : IMcpTransport
{
    private readonly HttpClient _stream;
    private readonly HttpClient _post;
    private readonly Uri _sseUri;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly TaskCompletionSource<Uri> _endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private HttpResponseMessage? _response;
    private Task? _readLoop;
    private volatile bool _closed;

    /// <param name="stream">用於長駐 GET 串流，Timeout 應設為無限。</param>
    /// <param name="post">用於送出 POST 訊息。</param>
    public SseTransport(HttpClient stream, HttpClient post, Uri sseUri, IReadOnlyDictionary<string, string> headers, ILogger logger)
    {
        _stream = stream;
        _post = post;
        _sseUri = sseUri;
        _headers = headers;
        _logger = logger;
    }

    public bool IsAlive => !_closed;

    public void SetProtocolVersion(string version) { }

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        var endpoint = await EnsureStartedAsync(ct);
        var id = message["id"]!.ToJsonString();
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            // 少數伺服器會直接在 POST 回應本文回傳結果，而不是走 SSE 串流
            var direct = await PostAsync(endpoint, message, ct);
            if (direct is not null && direct["id"]?.ToJsonString() == id) return direct;
            return await tcs.Task.WaitAsync(ct);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task NotifyAsync(JsonObject message, CancellationToken ct)
    {
        var endpoint = await EnsureStartedAsync(ct);
        await PostAsync(endpoint, message, ct);
    }

    private async Task<Uri> EnsureStartedAsync(CancellationToken ct)
    {
        if (_readLoop is null)
        {
            await _startLock.WaitAsync(ct);
            try
            {
                if (_readLoop is null) await StartAsync(ct);
            }
            finally
            {
                _startLock.Release();
            }
        }
        return await _endpoint.Task.WaitAsync(ct);
    }

    private async Task StartAsync(CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, _sseUri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        foreach (var (k, v) in _headers) req.Headers.TryAddWithoutValidation(k, v);

        // 串流本身只受 _cts 控制（dispose 時關閉）；ct 只限制「等待連線建立」的時間
        HttpResponseMessage resp;
        try
        {
            resp = await _stream.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, _cts.Token).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _cts.CancelAsync();
            throw;
        }

        if (!resp.IsSuccessStatusCode)
        {
            var body = await SafeReadAsync(resp);
            resp.Dispose();
            throw new McpException($"SSE 連線失敗：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}：{body}", httpStatus: (int)resp.StatusCode);
        }

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (!mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
        {
            resp.Dispose();
            throw new McpException($"這個網址回傳的不是 SSE 串流（Content-Type: {(mediaType.Length == 0 ? "未提供" : mediaType)}）。請確認網址是 MCP server 的 SSE 端點（通常結尾是 /sse）。");
        }

        _response = resp;
        _readLoop = Task.Run(() => ReadLoopAsync(resp), CancellationToken.None);
    }

    private async Task ReadLoopAsync(HttpResponseMessage resp)
    {
        try
        {
            await using var stream = await resp.Content.ReadAsStreamAsync(_cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? eventName = null;
            var data = new StringBuilder();
            while (!_cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(_cts.Token);
                if (line is null) break;
                if (line.Length == 0)
                {
                    if (data.Length > 0) Dispatch(eventName, data.ToString());
                    eventName = null;
                    data.Clear();
                    continue;
                }
                if (line[0] == ':') continue; // SSE 註解（keep-alive）
                var colon = line.IndexOf(':');
                var field = colon < 0 ? line : line[..colon];
                var value = colon < 0 ? "" : line[(colon + 1)..];
                if (value.StartsWith(' ')) value = value[1..];
                switch (field)
                {
                    case "event": eventName = value; break;
                    case "data":
                        if (data.Length > 0) data.Append('\n');
                        data.Append(value);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MCP SSE 串流讀取失敗");
        }
        finally
        {
            _closed = true;
            var error = new McpException("MCP SSE 串流已中斷。");
            _endpoint.TrySetException(error);
            foreach (var p in _pending.Values) p.TrySetException(error);
        }
    }

    private void Dispatch(string? eventName, string data)
    {
        if (eventName == "endpoint")
        {
            if (Uri.TryCreate(_sseUri, data.Trim(), out var uri)) _endpoint.TrySetResult(uri);
            else _endpoint.TrySetException(new McpException($"伺服器提供的訊息網址無效：{data}"));
            return;
        }
        if (eventName is not null && eventName != "message") return;

        JsonNode? node;
        try { node = JsonNode.Parse(data); }
        catch (System.Text.Json.JsonException) { return; }

        IEnumerable<JsonObject> messages = node switch
        {
            JsonObject o => [o],
            JsonArray a => a.OfType<JsonObject>(),
            _ => [],
        };
        foreach (var msg in messages)
        {
            // 伺服器主動發出的 request（例如 ping）：回空結果，避免伺服器等待
            if (msg["method"] is not null && msg["id"] is not null)
            {
                if (_endpoint.Task.IsCompletedSuccessfully)
                {
                    var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"]!.DeepClone(), ["result"] = new JsonObject() };
                    _ = PostQuietlyAsync(_endpoint.Task.Result, reply);
                }
                continue;
            }
            var id = msg["id"]?.ToJsonString();
            if (id is not null && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(msg);
        }
    }

    private async Task<JsonObject?> PostAsync(Uri endpoint, JsonObject message, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (k, v) in _headers) req.Headers.TryAddWithoutValidation(k, v);

        using var resp = await _post.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await SafeReadAsync(resp);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) _closed = true; // session 已失效
            throw new McpException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}：{body}");
        }

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (!mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)) return null;
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private async Task PostQuietlyAsync(Uri endpoint, JsonObject message)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await PostAsync(endpoint, message, cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "MCP SSE 回應伺服器 request 失敗");
        }
    }

    private static async Task<string> SafeReadAsync(HttpResponseMessage resp)
    {
        try
        {
            var s = await resp.Content.ReadAsStringAsync();
            return s.Length > 500 ? s[..500] + "…" : s;
        }
        catch
        {
            return "";
        }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        await _cts.CancelAsync();
        _response?.Dispose();
        if (_readLoop is not null)
        {
            try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { /* 盡力而為 */ }
        }
        _cts.Dispose();
        _startLock.Dispose();
    }
}
