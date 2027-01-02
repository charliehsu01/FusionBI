using System.Diagnostics;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Domain.Sources;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Sources;

public sealed record DatasetLoadResult(string Name, string Source, string Tool, IReadOnlyList<JsonObject> Rows, bool FromCache, long ElapsedMs, string? Error);

/// <summary>透過對應的 connector 取資料，並以（來源設定 + tool + 參數）為 key 快取。</summary>
public sealed class DatasetLoader(
    IConnectorRegistry connectors,
    ISettingsStore settingsStore,
    IMemoryCache cache,
    Uploads.UploadService uploads,
    Access.ToolAccessService access,
    Platform.PlatformDataService platform,
    ILogger<DatasetLoader> logger)
{
    public async Task<DatasetLoadResult> LoadAsync(string name, string sourceId, string tool, JsonObject args, bool refresh, CancellationToken ct, string? dataPath = null)
    {
        dataPath = string.IsNullOrWhiteSpace(dataPath) ? null : dataPath.Trim();
        if (sourceId == Domain.Uploads.UploadSource.Id) return await LoadUploadAsync(name, tool, refresh, ct);
        if (sourceId == Domain.Sources.PlatformSource.Id) return await LoadPlatformAsync(name, tool, ct);

        var settings = await settingsStore.GetAsync(ct);
        var connection = settings.Sources.FirstOrDefault(s => s.Id == sourceId);
        if (connection is null)
            return new(name, sourceId, tool, [], false, 0, $"找不到資料來源「{sourceId}」，請到設定頁確認。");
        if (!connection.Enabled)
            return new(name, sourceId, tool, [], false, 0, $"資料來源「{connection.Name}」已停用。");
        // 角色權限：沒有開放這個工具就不取資料（快取裡有也不給）
        if (!(await access.ScopeAsync(ct)).Allows(connection, tool))
            return new(name, sourceId, tool, [], false, 0, Access.ToolAccessService.DeniedMessage(connection, tool));

        var key = $"data|{sourceId}|{connection.Fingerprint().GetHashCode(StringComparison.Ordinal)}|{tool}|{FusionJson.Canonical(args)}|{dataPath}";
        if (!refresh && cache.TryGetValue(key, out IReadOnlyList<JsonObject>? cached) && cached is not null)
            return new(name, sourceId, tool, cached, true, 0, null);

        var sw = Stopwatch.StartNew();
        try
        {
            var rows = await connectors.Get(connection.Kind).FetchAsync(connection, tool, args, ct, dataPath);
            if (rows.Count > settings.General.MaxRowsPerDataset)
                throw new InvalidOperationException(
                    $"回傳 {rows.Count:N0} 列，超過上限 {settings.General.MaxRowsPerDataset:N0}。請在 tool 參數加上篩選或彙總。");

            cache.Set(key, rows, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(Math.Max(1, settings.General.DataCacheSeconds)),
                Size = rows.Count + 1,
            });
            logger.LogInformation("已載入 {Dataset}（{Source}/{Tool}）{Rows} 列，耗時 {Ms} ms", name, connection.Name, tool, rows.Count, sw.ElapsedMilliseconds);
            return new(name, sourceId, tool, rows, false, sw.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "載入 {Dataset}（{Source}/{Tool}）失敗", name, connection.Name, tool);
            return new(name, sourceId, tool, [], false, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    /// <summary>平台資料：只有系統管理員；每次都重新統計，不快取。</summary>
    private async Task<DatasetLoadResult> LoadPlatformAsync(string name, string tool, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var rows = await platform.LoadAsync(tool, ct);
            return new(name, Domain.Sources.PlatformSource.Id, tool, rows, false, sw.ElapsedMilliseconds, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new(name, Domain.Sources.PlatformSource.Id, tool, [], false, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    /// <summary>自訂資料集：每次都檢查目前使用者有沒有權限，資料依「最後更新時間」快取。</summary>
    private async Task<DatasetLoadResult> LoadUploadAsync(string name, string id, bool refresh, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var meta = await uploads.GetAsync(id, ct);
            if (meta is null) await uploads.LoadRowsAsync(id, ct); // 丟出「找不到」或「沒有權限」的說明
            var key = $"upload|{id}|{meta!.UpdatedAt.UtcTicks}";
            // 重新整理時，資料庫連線要重查（上傳的檔案沒有變，直接用快取）
            if (!(refresh && meta.Database is not null) && cache.TryGetValue(key, out IReadOnlyList<JsonObject>? cached) && cached is not null)
                return new(name, Domain.Uploads.UploadSource.Id, id, cached, true, 0, null);
            var rows = await uploads.LoadRowsAsync(id, ct);
            // 上傳的檔案：內容只在更新時改變，放久一點；資料庫連線：即時查詢，跟公司資料來源一樣只快取幾秒
            var options = meta.Database is null
                ? new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(30), Size = rows.Count + 1 }
                : new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(Math.Max(1, (await settingsStore.GetAsync(ct)).General.DataCacheSeconds)), Size = rows.Count + 1 };
            cache.Set(key, rows, options);
            logger.LogInformation("已載入自訂資料集 {Dataset}（{Name}）{Rows} 列，耗時 {Ms} ms", name, meta.Name, rows.Count, sw.ElapsedMilliseconds);
            return new(name, Domain.Uploads.UploadSource.Id, id, rows, false, sw.ElapsedMilliseconds, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new(name, Domain.Uploads.UploadSource.Id, id, [], false, sw.ElapsedMilliseconds, ex.Message);
        }
    }
}

/// <summary>資料來源的 CRUD 與連線測試。</summary>
public sealed class DataSourceService(ISettingsStore settingsStore, IConnectorRegistry connectors, Access.ToolAccessService access)
{
    /// <summary>呼叫 tool 一次，回傳內容的結構（「資料位置」選擇器用）。一般使用者也可以：只用管理員設定好的連線。</summary>
    public async Task<DataShape> ExploreAsync(string sourceId, string tool, JsonObject args, CancellationToken ct)
    {
        var connection = (await settingsStore.GetAsync(ct)).Sources.FirstOrDefault(s => s.Id == sourceId)
                         ?? throw new KeyNotFoundException($"找不到資料來源「{sourceId}」。");
        if (!connection.Enabled) throw new ArgumentException($"資料來源「{connection.Name}」已停用。");
        await access.EnsureAsync(connection, tool, ct);
        return await connectors.Get(connection.Kind).ExploreAsync(connection, tool, args, ct);
    }

    public async Task<IReadOnlyList<DataSourceConnection>> ListAsync(CancellationToken ct) =>
        (await settingsStore.GetAsync(ct)).Sources;

    public async Task<ConnectionTestResult> TestAsync(DataSourceConnection connection, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var tools = await connectors.Get(connection.Kind).ListToolsAsync(connection, ct);
            return new(true, tools.Count, tools.Select(t => t.Name).ToList(), null, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new(false, 0, [], ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(string sourceId, CancellationToken ct)
    {
        var connection = (await settingsStore.GetAsync(ct)).Sources.FirstOrDefault(s => s.Id == sourceId)
                         ?? throw new KeyNotFoundException($"找不到資料來源「{sourceId}」");
        return await connectors.Get(connection.Kind).ListToolsAsync(connection, ct);
    }
}
