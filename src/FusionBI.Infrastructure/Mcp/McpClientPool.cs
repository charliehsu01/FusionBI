using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FusionBI.Application.Common;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Mcp;

/// <summary>
/// 每個資料來源連線保持一個長駐 MCP client（stdio 子程序 / HTTP session），
/// 設定變更或連線中斷時自動重建。
/// </summary>
public sealed class McpClientPool(IHttpClientFactory httpFactory, ILoggerFactory loggerFactory, IOptions<StorageOptions> storage) : IAsyncDisposable
{
    private sealed record Entry(string Fingerprint, McpClient Client);

    private readonly ConcurrentDictionary<string, Entry> _clients = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ILogger _logger = loggerFactory.CreateLogger<McpClientPool>();

    /// <summary>取得已初始化的 client 執行動作；連線失效時自動重建並重試一次。</summary>
    public async Task<T> UseAsync<T>(DataSourceConnection connection, Func<McpClient, Task<T>> action, CancellationToken ct)
    {
        var client = await GetAsync(connection, ct);
        try
        {
            return await action(client);
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or IOException && !ct.IsCancellationRequested)
        {
            if (client.IsAlive && ex is McpException { Code: not null }) throw; // 伺服器明確回報的錯誤，不重試
            _logger.LogInformation("MCP [{Name}] 連線異常（{Message}），重建後重試", connection.Name, ex.Message);
            await EvictAsync(connection.Id);
            return await action(await GetAsync(connection, ct));
        }
    }

    public async Task EvictAsync(string connectionId)
    {
        if (_clients.TryRemove(connectionId, out var entry)) await entry.Client.DisposeAsync();
    }

    private async Task<McpClient> GetAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var fingerprint = connection.Fingerprint();
        if (_clients.TryGetValue(connection.Id, out var existing) && existing.Fingerprint == fingerprint && existing.Client.IsAlive)
            return existing.Client;

        var gate = _locks.GetOrAdd(connection.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_clients.TryGetValue(connection.Id, out existing))
            {
                if (existing.Fingerprint == fingerprint && existing.Client.IsAlive) return existing.Client;
                _clients.TryRemove(connection.Id, out _);
                await existing.Client.DisposeAsync();
            }

            var client = new McpClient(CreateTransport(connection), connection.Name, _logger);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, connection.TimeoutSeconds)));
                await client.EnsureInitializedAsync(timeout.Token);
            }
            catch
            {
                await client.DisposeAsync();
                throw;
            }
            _clients[connection.Id] = new Entry(fingerprint, client);
            return client;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>展開 ${ENV} 佔位符與 {dataDir}（資料目錄的絕對路徑）。</summary>
    private string? Expand(string? value) =>
        EnvExpander.Expand(value)?.Replace("{dataDir}", storage.Value.DataDirectory, StringComparison.Ordinal);

    private IMcpTransport CreateTransport(DataSourceConnection c)
    {
        switch (c.Transport)
        {
            case McpTransportKind.Http:
                if (!Uri.TryCreate(Expand(c.Endpoint), UriKind.Absolute, out var uri))
                    throw new McpException($"資料來源「{c.Name}」的 Endpoint 不是有效網址。");
                var http = httpFactory.CreateClient("mcp");
                http.Timeout = TimeSpan.FromSeconds(Math.Max(5, c.TimeoutSeconds));
                return new StreamableHttpTransport(http, uri,
                    c.Headers.Where(h => !string.IsNullOrWhiteSpace(h.Name) && h.Value is not null)
                        .ToDictionary(h => h.Name, h => Expand(h.Value)!));

            case McpTransportKind.Stdio:
                if (string.IsNullOrWhiteSpace(c.Command))
                    throw new McpException($"資料來源「{c.Name}」沒有設定啟動指令。");
                var command = Expand(c.Command)!.Trim();
                // Windows 上 npx/npm 是 .cmd 批次檔
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && command is "npx" or "npm")
                    command += ".cmd";
                return new StdioTransport(command, c.Args.Select(a => Expand(a)!),
                    c.Env.Where(e => !string.IsNullOrWhiteSpace(e.Name) && e.Value is not null)
                        .ToDictionary(e => e.Name, e => Expand(e.Value)!),
                    storage.Value.DataDirectory,
                    _logger);

            default:
                throw new McpException($"不支援的傳輸方式：{c.Transport}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in _clients.Values) await entry.Client.DisposeAsync();
        _clients.Clear();
        foreach (var l in _locks.Values) l.Dispose();
    }
}
