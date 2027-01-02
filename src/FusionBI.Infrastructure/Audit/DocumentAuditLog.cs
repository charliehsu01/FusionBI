using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FusionBI.Application.Audit;
using FusionBI.Application.Common;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Audit;

/// <summary>
/// 事件紀錄：每天一份文件（id = d20270102，依伺服器本地日期），背景每幾秒批次寫入一次，不拖慢請求。
/// 超過 <see cref="AuditRetention.Days"/> 天的每天刪除。
/// </summary>
public sealed class DocumentAuditLog(IDocumentStorage docs, TimeProvider clock, ILogger<DocumentAuditLog> logger) : IAuditLog
{
    private readonly ConcurrentQueue<AuditEvent> queue = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>一天最多保留的筆數，避免異常大量的請求把文件撐爆。</summary>
    public const int MaxPerDay = 200_000;

    public void Record(AuditEvent e)
    {
        // 防止異常情況（例如重複呼叫的腳本）佔滿記憶體
        if (queue.Count < 50_000) queue.Enqueue(e);
    }

    internal static string DayId(DateOnly d) => "d" + d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).DateTime);

    public async Task<IReadOnlyList<AuditEvent>> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        await FlushAsync(ct);
        var all = new List<AuditEvent>();
        for (var d = from; d <= to; d = d.AddDays(1))
            all.AddRange(await ReadDayAsync(d, ct));
        return all;
    }

    private async Task<List<AuditEvent>> ReadDayAsync(DateOnly day, CancellationToken ct)
    {
        var doc = await docs.GetAsync(DocKinds.Audit, DayId(day), ct);
        if (doc is null) return [];
        try
        {
            return JsonSerializer.Deserialize<List<AuditEvent>>(doc.Content, FusionJson.Options) ?? [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "事件紀錄 {Day} 格式錯誤，略過", DayId(day));
            return [];
        }
    }

    /// <summary>把佇列裡的事件寫進每天的文件。</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        if (queue.IsEmpty) return;
        await gate.WaitAsync(ct);
        try
        {
            var batch = new List<AuditEvent>();
            while (queue.TryDequeue(out var e)) batch.Add(e);
            foreach (var group in batch.GroupBy(e => LocalDate(e.At)))
            {
                var list = await ReadDayAsync(group.Key, ct);
                list.AddRange(group);
                if (list.Count > MaxPerDay) list = list[^MaxPerDay..];
                await docs.PutAsync(DocKinds.Audit, DayId(group.Key), JsonSerializer.Serialize(list, FusionJson.Options), ct);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>刪除超過保留天數的紀錄（往前多找一年，之前停機沒刪到的也會刪）。</summary>
    public async Task CleanupAsync(CancellationToken ct)
    {
        var today = LocalDate(clock.GetUtcNow());
        for (var i = AuditRetention.Days + 1; i <= AuditRetention.Days + 366; i++)
            await docs.DeleteAsync(DocKinds.Audit, DayId(today.AddDays(-i)), ct);
    }
}

/// <summary>背景工作：每 3 秒寫入一次，每天清一次過期紀錄；關機前把剩下的寫完。</summary>
public sealed class AuditFlushService(DocumentAuditLog log, ILogger<AuditFlushService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastCleanup = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await log.FlushAsync(stoppingToken);
                if (DateTimeOffset.UtcNow - lastCleanup > TimeSpan.FromHours(24))
                {
                    await log.CleanupAsync(stoppingToken);
                    lastCleanup = DateTimeOffset.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "寫入事件紀錄失敗，稍後重試");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try { await log.FlushAsync(CancellationToken.None); }
        catch (Exception ex) { logger.LogWarning(ex, "關機前寫入事件紀錄失敗"); }
    }
}
