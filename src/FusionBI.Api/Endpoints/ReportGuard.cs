using FusionBI.Application.Abstractions;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Reports;
using FusionBI.Infrastructure.Persistence;

namespace FusionBI.Api.Endpoints;

/// <summary>
/// 報表權限：每個人只看得到自己的報表、別人分享給自己的報表、分享給所有人的報表，以及內建示範報表；
/// 系統管理員看得到全部。所有 /api/reports/{id} 端點都先經過這裡。
/// </summary>
public sealed class ReportGuard(IReportRepository repo, SampleReports samples, IUserContext user)
{
    public string? UserId => user.UserId;
    public bool IsAdmin => user.IsAdmin;

    public ReportAccessLevel LevelOf(string id, ReportSharing? access) =>
        ReportAccessRules.Level(access, user.UserId, user.IsAdmin, samples.IsSample(id));

    /// <summary>讀報表並檢查權限：不夠時回傳對應的錯誤（看不到的報表一律當作不存在，不透露有這份報表）。</summary>
    public async Task<(ReportSpec? Spec, ReportAccessLevel Level, IResult? Error)> LoadAsync(string id, ReportAccessLevel need, CancellationToken ct)
    {
        var spec = await repo.GetAsync(id, ct);
        if (spec is null) return (null, ReportAccessLevel.None, Results.NotFound());
        var level = LevelOf(id, spec.Access);
        if (level == ReportAccessLevel.None) return (null, level, Results.NotFound());
        if (level < need) return (null, level, Denied(need, spec));
        spec.MyAccess = level;
        return (spec, level, null);
    }

    public IReadOnlyList<ReportSummary> Filter(IEnumerable<ReportSummary> all, IReadOnlyDictionary<string, FusionBI.Application.Reports.SnapshotInfo>? snapshots = null) =>
        all.Select(r => (r, level: LevelOf(r.Id, r.Access)))
           .Where(x => x.level > ReportAccessLevel.None)
           .Select(x =>
           {
               var a = x.r.Access;
               var mine = !samples.IsSample(x.r.Id) && (a?.OwnerId is { Length: > 0 } o ? o == user.UserId : user.IsAdmin);
               var manage = x.level == ReportAccessLevel.Manage;
               // 別人的報表是怎麼分享給我的（指定給我優先；系統管理員看到沒分享給他的報表 = null）
               string? via = null;
               if (!mine && a is not null && user.UserId is { } me)
                   via = a.Users.Any(s => s.UserId == me && s.Permission != ReportPermission.None) ? "user"
                       : a.Everyone != ReportPermission.None ? "everyone" : null;
               var snap = snapshots is not null && snapshots.TryGetValue(x.r.Id, out var si) ? si : null;
               return x.r with
               {
                   MyAccess = x.level,
                   OwnerName = Owner(a),
                   Shared = a is not null && (a.Everyone != ReportPermission.None || a.Users.Count > 0),
                   Access = manage ? a : null,
                   Mine = mine,
                   SharedVia = via,
                   ShareCount = manage ? a?.Users.Count ?? 0 : 0,
                   SharedEveryone = manage && a is not null && a.Everyone != ReportPermission.None,
                   // 發佈狀態只給能管理的人看（別人不需要知道擁有者發佈過什麼）
                   SnapshotPublishedAt = manage ? snap?.PublishedAt : null,
                   SnapshotExpiresAt = manage ? snap?.ExpiresAt : null,
               };
           })
           .ToList();

    /// <summary>新報表：擁有者是目前的人。</summary>
    public ReportSharing NewOwner() => new() { OwnerId = user.UserId, OwnerName = user.DisplayName };

    public static string Owner(ReportSharing? a) =>
        a is null || string.IsNullOrEmpty(a.OwnerId) ? "系統管理員" : string.IsNullOrWhiteSpace(a.OwnerName) ? "（未知）" : a.OwnerName!;

    private static IResult Denied(ReportAccessLevel need, ReportSpec spec) => need switch
    {
        ReportAccessLevel.Edit => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "只能檢視",
            detail: $"「{spec.Title}」分享給你的權限是「只能看」，不能修改。可以按「另存副本」複製一份自己的來改。"),
        _ => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "沒有權限",
            detail: $"只有「{spec.Title}」的擁有者（{Owner(spec.Access)}）或系統管理員可以刪除報表、修改分享對象與發佈快照。"),
    };
}
