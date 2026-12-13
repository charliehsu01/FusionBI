using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Mcp;

/// <summary>
/// MCP stdio 傳輸：啟動子程序（例如 npx -y @tableau/mcp-server），用換行分隔的 JSON-RPC 溝通。
/// </summary>
public sealed class StdioTransport : IMcpTransport
{
    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly StringBuilder _stderrTail = new();
    private readonly Task _readLoop;
    private readonly Task _errLoop;

    public StdioTransport(string command, IEnumerable<string> args, IReadOnlyDictionary<string, string> env, string? workingDirectory, ILogger logger)
    {
        _logger = logger;
        var psi = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;

        if (OperatingSystem.IsWindows() && command is "npx.cmd" or "npm.cmd")
        {
            var path = psi.Environment["PATH"] ?? "";
            psi.FileName = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => Path.GetFullPath(Path.Combine(directory.Trim().Trim('"'), command)))
                .FirstOrDefault(File.Exists)
                ?? throw new McpException($"無法啟動「{command}」：在 PATH 中找不到該檔案。請確認已安裝 Node.js 並設定 PATH。");
        }

        try
        {
            _process = Process.Start(psi) ?? throw new McpException($"無法啟動「{command}」。");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new McpException($"無法啟動「{command}」：{ex.Message}。請確認已安裝（例如 Node.js 的 npx）且在 PATH 中。");
        }

        _process.StandardInput.AutoFlush = true;
        _readLoop = Task.Run(ReadLoopAsync);
        _errLoop = Task.Run(ErrLoopAsync);
    }

    public bool IsAlive => !_process.HasExited;

    public void SetProtocolVersion(string version) { }

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        var id = message["id"]!.ToJsonString();
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await WriteAsync(message, ct);
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public Task NotifyAsync(JsonObject message, CancellationToken ct) => WriteAsync(message, ct);

    private async Task WriteAsync(JsonObject message, CancellationToken ct)
    {
        if (_process.HasExited) throw new McpException($"MCP 子程序已結束（exit {_process.ExitCode}）。{StderrTail()}");
        await _writeLock.WaitAsync(ct);
        try
        {
            await _process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(_cts.Token);
                if (line is null) break;
                if (line.Length == 0 || line[0] != '{') continue; // 忽略非 JSON 的雜訊輸出

                JsonObject? msg;
                try { msg = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException) { continue; }
                if (msg is null) continue;

                // 伺服器主動發出的 request（例如 ping）：回空結果，避免伺服器等待
                if (msg["method"] is not null && msg["id"] is not null)
                {
                    _ = WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"]!.DeepClone(), ["result"] = new JsonObject() }, CancellationToken.None);
                    continue;
                }

                var id = msg["id"]?.ToJsonString();
                if (id is not null && _pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(msg);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MCP stdio 讀取失敗");
        }
        finally
        {
            var error = new McpException($"MCP 子程序已關閉輸出。{StderrTail()}");
            foreach (var p in _pending.Values) p.TrySetException(error);
        }
    }

    private async Task ErrLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var line = await _process.StandardError.ReadLineAsync(_cts.Token);
                if (line is null) break;
                lock (_stderrTail)
                {
                    _stderrTail.AppendLine(line);
                    if (_stderrTail.Length > 4000) _stderrTail.Remove(0, _stderrTail.Length - 4000);
                }
                _logger.LogDebug("MCP stderr: {Line}", line);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* 子程序結束 */ }
    }

    private string StderrTail()
    {
        lock (_stderrTail)
        {
            var s = _stderrTail.ToString().Trim();
            return s.Length == 0 ? "" : "stderr：" + (s.Length > 800 ? s[^800..] : s);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(2000)) _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        try { await Task.WhenAll(_readLoop, _errLoop).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch { /* ignore */ }
        _process.Dispose();
        _writeLock.Dispose();
        _cts.Dispose();
    }
}
