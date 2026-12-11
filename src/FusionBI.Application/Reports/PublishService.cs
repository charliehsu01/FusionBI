using FusionBI.Application.Abstractions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

/// <summary>
/// 發佈後的報表快照：規格 + 每一頁當下的執行結果（JSON）。
/// 可用於常駐顯示（不必每次重新查詢）、匯出成獨立 HTML、或交給其他系統讀取。
/// </summary>
public sealed record ReportSnapshot(ReportSpec Spec, DateTimeOffset PublishedAt, IReadOnlyDictionary<string, RunResult> Pages);

public sealed record SnapshotInfo(string Id, DateTimeOffset PublishedAt);

public interface ISnapshotStore
{
    Task SaveAsync(ReportSnapshot snapshot, CancellationToken ct);
    Task<ReportSnapshot?> GetAsync(string id, CancellationToken ct);
    Task<IReadOnlyList<SnapshotInfo>> ListAsync(CancellationToken ct);
}

public sealed class PublishService(IReportRepository reports, ReportExecutionService executor, ISnapshotStore snapshots, TimeProvider clock)
{
    public async Task<ReportSnapshot> PublishAsync(string id, CancellationToken ct)
    {
        var spec = await reports.GetAsync(id, ct) ?? throw new KeyNotFoundException($"找不到報表「{id}」");
        var pages = new Dictionary<string, RunResult>(StringComparer.Ordinal);
        foreach (var page in spec.Pages)
            pages[page.Id] = await executor.RunAsync(spec, new RunOptions(PageId: page.Id), ct);

        var snapshot = new ReportSnapshot(spec, clock.GetLocalNow(), pages);
        await snapshots.SaveAsync(snapshot, ct);
        return snapshot;
    }
}
