using FusionBI.Application.Abstractions;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using FusionBI.Infrastructure.Persistence;

namespace FusionBI.UnitTests;

public sealed class SnapshotRetentionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fb-snap-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Published = new(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* 暫存資料夾 */ }
    }

    [Fact]
    public void Only_listed_days_are_allowed_and_zero_never_expires()
    {
        foreach (var d in new[] { 1, 7, 30, 90, 0 }) Assert.True(SnapshotRetention.IsAllowed(d));
        foreach (var d in new[] { -1, 2, 365 }) Assert.False(SnapshotRetention.IsAllowed(d));
        Assert.Equal(7, SnapshotRetention.DefaultDays);
        Assert.Null(SnapshotRetention.ExpiresAt(Published, 0));
        Assert.Equal(Published.AddDays(7), SnapshotRetention.ExpiresAt(Published, 7));
    }

    [Fact]
    public void Snapshot_expires_at_its_expiry_time()
    {
        var spec = new ReportSpec { Id = "sales", Title = "銷售" };
        var snap = new ReportSnapshot(spec, Published, new Dictionary<string, RunResult>(), Published.AddDays(1));
        Assert.False(snap.IsExpired(Published.AddHours(23)));
        Assert.True(snap.IsExpired(Published.AddDays(1)));
        // 舊版快照沒有到期時間：不過期
        Assert.False(new ReportSnapshot(spec, Published, new Dictionary<string, RunResult>()).IsExpired(Published.AddYears(5)));
        Assert.Contains("重新發佈", SnapshotRetention.ExpiredMessage(Published.AddDays(1)));
    }

    [Fact]
    public async Task Store_keeps_expiry_and_lists_it_without_the_results()
    {
        var store = new SnapshotStore(new FileDocumentStorage(_dir));
        var spec = new ReportSpec { Id = "sales", Title = "銷售" };
        await store.SaveAsync(new ReportSnapshot(spec, Published, new Dictionary<string, RunResult>(), Published.AddDays(7)), CancellationToken.None);
        await store.SaveAsync(new ReportSnapshot(new ReportSpec { Id = "old", Title = "舊" }, Published, new Dictionary<string, RunResult>()), CancellationToken.None);

        var back = await store.GetAsync("sales", CancellationToken.None);
        Assert.NotNull(back);
        Assert.Equal(Published.AddDays(7), back!.ExpiresAt);

        var list = await store.ListAsync(CancellationToken.None);
        var sales = Assert.Single(list, s => s.Id == "sales");
        Assert.Equal(Published.AddDays(7), sales.ExpiresAt);
        Assert.Equal(Published, sales.PublishedAt);
        Assert.Null(Assert.Single(list, s => s.Id == "old").ExpiresAt);
    }
}
