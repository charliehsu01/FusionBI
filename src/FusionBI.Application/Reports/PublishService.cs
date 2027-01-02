using FusionBI.Application.Abstractions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

/// <summary>
/// 發佈後的報表快照：規格 + 每一頁當下的執行結果（JSON）。
/// 可用於常駐顯示（不必每次重新查詢），或交給其他系統讀取。
/// </summary>
/// <param name="ExpiresAt">到期時間；過期後不能再看，要報表擁有者重新發佈。
/// 最長保存 <see cref="SnapshotRetention.MaxDays"/> 天：舊版沒有到期時間、或當初選了更長期限的快照，一律從發佈時間算起最多 7 天。</param>
public sealed record ReportSnapshot(ReportSpec Spec, DateTimeOffset PublishedAt, IReadOnlyDictionary<string, RunResult> Pages, DateTimeOffset? ExpiresAt = null)
{
    public DateTimeOffset? ExpiresAt { get; init; } = SnapshotRetention.Cap(PublishedAt, ExpiresAt);
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && now >= e;
}

public sealed record SnapshotInfo(string Id, DateTimeOffset PublishedAt, DateTimeOffset? ExpiresAt = null)
{
    public DateTimeOffset? ExpiresAt { get; init; } = SnapshotRetention.Cap(PublishedAt, ExpiresAt);
}

/// <summary>快照保存期限：1、3、7 天（預設 7 天）。快照是固定的資料副本，不提供長期保存，過期要重新發佈。</summary>
public static class SnapshotRetention
{
    public const int DefaultDays = 7;
    public const int MaxDays = 7;
    public static readonly int[] AllowedDays = [1, 3, 7];

    public static bool IsAllowed(int days) => AllowedDays.Contains(days);

    public static DateTimeOffset? ExpiresAt(DateTimeOffset publishedAt, int days) => publishedAt.AddDays(days);

    /// <summary>到期時間最晚是發佈後 <see cref="MaxDays"/> 天。</summary>
    public static DateTimeOffset Cap(DateTimeOffset publishedAt, DateTimeOffset? expiresAt)
    {
        var max = publishedAt.AddDays(MaxDays);
        return expiresAt is { } e && e < max ? e : max;
    }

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
        if (!SnapshotRetention.IsAllowed(keepDays)) throw new ArgumentException("保存期限只能選 1、3、7 天");
        var spec = await reports.GetAsync(id, ct) ?? throw new KeyNotFoundException($"找不到報表「{id}」");
        // 平台資料只有系統管理員能看：快照會把資料凍結給所有能看這份報表的人，所以不能發佈
        if (spec.Datasets.Any(d => d.Source == Domain.Sources.PlatformSource.Id))
            throw new ArgumentException("這份報表用到「平台資料」（只有系統管理員能看），不能發佈快照。");
        var pages = new Dictionary<string, RunResult>(StringComparer.Ordinal);
        foreach (var page in spec.Pages)
            pages[page.Id] = await executor.RunAsync(spec, new RunOptions(PageId: page.Id), ct);

        var now = clock.GetLocalNow();
        var snapshot = new ReportSnapshot(spec, now, pages, SnapshotRetention.ExpiresAt(now, keepDays));
        await snapshots.SaveAsync(snapshot, ct);
        return snapshot;
    }
}
