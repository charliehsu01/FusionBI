namespace FusionBI.Domain.Reports;

/// <summary>分享給別人的權限。</summary>
public enum ReportPermission
{
    None,
    /// <summary>只能看（閱讀模式、可以問 Copilot、可以另存副本）。</summary>
    View,
    /// <summary>可以編輯內容（不能刪除報表、不能改分享對象）。</summary>
    Edit,
}

/// <summary>目前使用者對一份報表的權限。</summary>
public enum ReportAccessLevel
{
    None,
    View,
    Edit,
    /// <summary>擁有者或系統管理員：可以編輯、刪除、改分享對象。</summary>
    Manage,
}

public sealed class ReportShare
{
    public string UserId { get; set; } = "";
    public ReportPermission Permission { get; set; } = ReportPermission.Edit;
}

/// <summary>
/// 報表的擁有者與分享設定（由伺服器管理：存報表時不採用前端送來的值，只能透過分享 API 修改）。
/// 沒有擁有者的報表（這個功能上線前就存在的）歸系統管理員。
/// </summary>
public sealed class ReportSharing
{
    public string? OwnerId { get; set; }
    public string? OwnerName { get; set; }
    /// <summary>分享給所有人（None = 不分享給所有人）。</summary>
    public ReportPermission Everyone { get; set; } = ReportPermission.None;
    public List<ReportShare> Users { get; set; } = [];
}

public static class ReportAccessRules
{
    public const int MaxShares = 500;

    /// <param name="isSample">內建示範報表：大家都能看，只有管理員能管理。</param>
    public static ReportAccessLevel Level(ReportSharing? access, string? userId, bool isAdmin, bool isSample = false)
    {
        if (isAdmin) return ReportAccessLevel.Manage;
        if (isSample) return ReportAccessLevel.View;
        if (string.IsNullOrEmpty(userId) || access is null || string.IsNullOrEmpty(access.OwnerId)) return ReportAccessLevel.None;
        if (access.OwnerId == userId) return ReportAccessLevel.Manage;
        var level = ToLevel(access.Everyone);
        foreach (var s in access.Users)
            if (s.UserId == userId && ToLevel(s.Permission) > level) level = ToLevel(s.Permission);
        return level;
    }

    private static ReportAccessLevel ToLevel(ReportPermission p) => p switch
    {
        ReportPermission.View => ReportAccessLevel.View,
        ReportPermission.Edit => ReportAccessLevel.Edit,
        _ => ReportAccessLevel.None,
    };

    /// <summary>整理分享清單：去掉擁有者自己、重複的人、沒有權限的項目。</summary>
    public static List<ReportShare> Normalize(IEnumerable<ReportShare>? shares, string? ownerId) =>
        (shares ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.UserId) && s.UserId != ownerId && s.Permission != ReportPermission.None)
            .GroupBy(s => s.UserId.Trim())
            .Select(g => new ReportShare { UserId = g.Key, Permission = g.Max(x => x.Permission) })
            .ToList();
}
