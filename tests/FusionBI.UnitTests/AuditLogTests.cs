using FusionBI.Application.Audit;
using FusionBI.Infrastructure.Audit;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FusionBI.UnitTests;

public class AuditLogTests
{
    /// <summary>記憶體裡的文件儲存。</summary>
    private sealed class MemoryDocs : IDocumentStorage
    {
        public readonly Dictionary<(string, string), string> Docs = [];
        public string Name => "memory";
        public Task<StoredDocument?> GetAsync(string kind, string id, CancellationToken ct) =>
            Task.FromResult(Docs.TryGetValue((kind, id), out var c) ? new StoredDocument(kind, id, c, DateTimeOffset.UtcNow) : null);
        public Task<IReadOnlyList<StoredDocument>> ListAsync(string kind, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredDocument>>(Docs.Where(d => d.Key.Item1 == kind).Select(d => new StoredDocument(kind, d.Key.Item2, d.Value, DateTimeOffset.UtcNow)).ToList());
        public Task PutAsync(string kind, string id, string content, CancellationToken ct) { Docs[(kind, id)] = content; return Task.CompletedTask; }
        public Task<bool> DeleteAsync(string kind, string id, CancellationToken ct) => Task.FromResult(Docs.Remove((kind, id)));
        public Task<DateTimeOffset?> StampAsync(string kind, string id, CancellationToken ct) => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task Events_are_written_per_day_and_read_back()
    {
        var docs = new MemoryDocs();
        var now = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var log = new DocumentAuditLog(docs, new FixedClock(now), NullLogger<DocumentAuditLog>.Instance);
        log.Record(new AuditEvent(now.AddDays(-1), "登入", "帳號密碼登入", UserId: "u1"));
        log.Record(new AuditEvent(now, "報表", "開啟報表", "report", "r1", "u1"));
        log.Record(new AuditEvent(now, "報表", "開啟報表", "report", "r1", "u2"));

        // 讀取前會先寫入佇列裡的事件
        var events = await log.ReadAsync(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 2), CancellationToken.None);
        Assert.Equal(3, events.Count);
        Assert.True(docs.Docs.ContainsKey((DocKinds.Audit, "d20270101")));
        Assert.True(docs.Docs.ContainsKey((DocKinds.Audit, "d20270102")));

        // 再記一筆：加在同一天的文件後面
        log.Record(new AuditEvent(now, "發佈", "發佈快照", "report", "r1", "u1"));
        await log.FlushAsync(CancellationToken.None);
        Assert.Equal(3, (await log.ReadAsync(new DateOnly(2027, 1, 2), new DateOnly(2027, 1, 2), CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Cleanup_removes_days_past_retention()
    {
        var docs = new MemoryDocs();
        var now = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);
        var log = new DocumentAuditLog(docs, new FixedClock(now), NullLogger<DocumentAuditLog>.Instance);
        var today = new DateOnly(2027, 1, 2);
        docs.Docs[(DocKinds.Audit, DocumentAuditLog.DayId(today.AddDays(-AuditRetention.Days)))] = "[]";
        docs.Docs[(DocKinds.Audit, DocumentAuditLog.DayId(today.AddDays(-AuditRetention.Days - 1)))] = "[]";
        docs.Docs[(DocKinds.Audit, DocumentAuditLog.DayId(today.AddDays(-300)))] = "[]";
        await log.CleanupAsync(CancellationToken.None);
        // 剛好 180 天前的保留，更早的刪除
        Assert.Single(docs.Docs);
        Assert.True(docs.Docs.ContainsKey((DocKinds.Audit, DocumentAuditLog.DayId(today.AddDays(-AuditRetention.Days)))));
    }
}
