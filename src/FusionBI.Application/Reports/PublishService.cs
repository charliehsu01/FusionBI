using FusionBI.Application.Abstractions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

/// <summary>
/// 發佈後的報表快照：規格 + 每一頁當下的執行結果（JSON）。
/// 可用於常駐顯示（不必每次重新查詢），或交給其他系統讀取。
/// </summary>
/// <param name="ExpiresAt">到期時間；過期後不能再看，要報表擁有者重新發佈。null = 不過期（含舊版快照）</param>
public sealed record ReportSnapshot(ReportSpec Spec, DateTimeOffset PublishedAt, IReadOnlyDictionary<string, RunResult> Pages, DateTimeOffset? ExpiresAt = null)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && now >= e;
}

public sealed record SnapshotInfo(string Id, DateTimeOffset PublishedAt, DateTimeOffset? ExpiresAt = null);

/// <summary>快照保存期限：可選的天數（0 = 不過期），預設 7 天。</summary>
public static class SnapshotRetention
{
    public const int DefaultDays = 7;
    public static readonly int[] AllowedDays = [1, 7, 30, 90, 0];

    public static bool IsAllowed(int days) => AllowedDays.Contains(days);

    public static DateTimeOffset? ExpiresAt(DateTimeOffset publishedAt, int days) => days == 0 ? null : publishedAt.AddDays(days);

    public static string ExpiredMessage(DateTimeOffset expiresAt) =>
        $"這份快照已在 {expiresAt.ToLocalTime():yyyy/MM/dd HH:mm} 到期，請報表擁有者到報表的「發佈」重新發佈快照。";
}

public interface ISnapshotStore
{
    Task SaveAsync(ReportSnapshot snapshot, CancellationToken ct);
    Task<ReportSnapshot?> GetAsync(string id, CancellationToken ct);
    Task<IReadOnlyList<SnapshotInfo>> ListAsync(CancellationToken ct);
}

public sealed class PublishService(IReportRepository reports, ReportExecutionService executor, ISnapshotStore snapshots, TimeProvider clock)
{
    public async Task<ReportSnapshot> PublishAsync(string id, CancellationToken ct, int keepDays = SnapshotRetention.DefaultDays)
    {
        if (!SnapshotRetention.IsAllowed(keepDays)) throw new ArgumentException("保存期限只能選 1、7、30、90 天或不過期");
        var spec = await reports.GetAsync(id, ct) ?? throw new KeyNotFoundException($"找不到報表「{id}」");
        var pages = new Dictionary<string, RunResult>(StringComparer.Ordinal);
        foreach (var page in spec.Pages)
            pages[page.Id] = await executor.RunAsync(spec, new RunOptions(PageId: page.Id), ct);

        var now = clock.GetLocalNow();
        var snapshot = new ReportSnapshot(spec, now, pages, SnapshotRetention.ExpiresAt(now, keepDays));
        await snapshots.SaveAsync(snapshot, ct);
        return snapshot;
    }
}
