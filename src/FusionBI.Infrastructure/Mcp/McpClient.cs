using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Mcp;

/// <summary>MCP 傳輸層：送出 JSON-RPC 請求並取回對應回應。</summary>
public interface IMcpTransport : IAsyncDisposable
{
    /// <summary>送出 request，回傳 id 相同的 response 訊息。</summary>
    Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct);

    /// <summary>送出 notification（不期待回應）。</summary>
    Task NotifyAsync(JsonObject message, CancellationToken ct);

    /// <summary>初始化完成後由 client 通知協商出的協定版本（HTTP 需要放在標頭）。</summary>
    void SetProtocolVersion(string version);

    /// <summary>連線是否仍可用（例如 stdio 子程序是否還活著）。</summary>
    bool IsAlive { get; }
}

public sealed class McpException(string message, int? code = null, int? httpStatus = null) : Exception(message)
{
    /// <summary>JSON-RPC 錯誤碼（伺服器明確回報的錯誤）。</summary>
    public int? Code { get; } = code;

    /// <summary>HTTP 狀態碼（傳輸層錯誤），用來判斷是否改用舊版 SSE 重試。</summary>
    public int? HttpStatus { get; } = httpStatus;
}

/// <summary>
/// 與傳輸無關的 MCP client：initialize → tools/list → tools/call。
/// 只實作資料查詢需要的最小子集合，避免依賴尚在變動的 SDK。
/// </summary>
public sealed class McpClient(IMcpTransport transport, string name, ILogger logger) : IAsyncDisposable
{
    public const string ClientProtocolVersion = "2025-06-18";

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private long _nextId;
    private bool _initialized;

    public string Name { get; } = name;
    public string? ServerName { get; private set; }
    public string? ServerVersion { get; private set; }
    public bool IsAlive => transport.IsAlive;

    public async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            var result = await CallAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = ClientProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "FusionBI", ["version"] = "2.0.0" },
            }, ct, skipInit: true);

            var version = result["protocolVersion"]?.GetValue<string>() ?? ClientProtocolVersion;
            transport.SetProtocolVersion(version);
            ServerName = result["serverInfo"]?["name"]?.GetValue<string>();
            ServerVersion = result["serverInfo"]?["version"]?.GetValue<string>();

            await transport.NotifyAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, ct);
            _initialized = true;
            logger.LogInformation("MCP [{Name}] 已連線：{Server} {Version}（protocol {Protocol}）", Name, ServerName, ServerVersion, version);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct)
    {
        var tools = new List<McpToolInfo>();
        string? cursor = null;
        do
        {
            var p = new JsonObject();
            if (cursor is not null) p["cursor"] = cursor;
            var result = await CallAsync("tools/list", p, ct);
            foreach (var t in (result["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                tools.Add(new McpToolInfo(
                    t["name"]?.GetValue<string>() ?? "",
                    t["description"]?.GetValue<string>(),
                    t["inputSchema"]?.DeepClone()));
            }
            cursor = result["nextCursor"]?.GetValue<string>();
        } while (!string.IsNullOrEmpty(cursor));
        return tools;
    }

    /// <summary>呼叫 tool，回傳原始 result（content / structuredContent / isError）。</summary>
    public async Task<JsonObject> CallToolAsync(string tool, JsonObject args, CancellationToken ct)
    {
        var result = await CallAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = args.DeepClone(),
        }, ct);

        if (result["isError"]?.GetValue<bool>() == true)
            throw new McpException($"Tool「{tool}」回傳錯誤：{string.Join("\n", TextContents(result))}");
        return result;
    }

    public static IEnumerable<string> TextContents(JsonObject result) =>
        (result["content"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(c => c["type"]?.GetValue<string>() == "text")
            .Select(c => c["text"]?.GetValue<string>() ?? "");

    private async Task<JsonObject> CallAsync(string method, JsonObject @params, CancellationToken ct, bool skipInit = false)
    {
        if (!skipInit) await EnsureInitializedAsync(ct);

        var id = Interlocked.Increment(ref _nextId);
        var response = await transport.RequestAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = @params,
        }, ct);

        if (response["error"] is JsonObject error)
        {
            var code = error["code"]?.GetValue<int>();
            throw new McpException($"MCP {method} 錯誤：{error["message"]?.GetValue<string>() ?? error.ToJsonString()}", code);
        }
        return response["result"] as JsonObject ?? new JsonObject();
    }

    public async ValueTask DisposeAsync()
    {
        await transport.DisposeAsync();
        _initLock.Dispose();
    }
}
