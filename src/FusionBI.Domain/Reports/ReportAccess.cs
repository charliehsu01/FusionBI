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

    /// <summary>
    /// 從別人分享給自己的報表「另存副本」時，記下原本的擁有者。這種副本只能自己用，不能再分享給別人：
    /// 分享只有一層（A 分享給 B，B 不能再分享給 C），副本也一樣。
    /// </summary>
    public string? CopiedFromOwnerId { get; set; }
    public string? CopiedFromOwnerName { get; set; }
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

    /// <summary>
    /// 能不能分享這份報表（呼叫前已確認有管理權限）：從別人分享的報表另存的副本不能再分享；系統管理員不受限。
    /// </summary>
    public static bool CanShare(ReportSharing? access, bool isAdmin) =>
        isAdmin || string.IsNullOrEmpty(access?.CopiedFromOwnerId);

    /// <summary>
    /// 另存副本時，副本的「來源擁有者」：複製別人的報表（不是示範報表）就記下原本的擁有者；
    /// 複製的是自己的「不能分享」副本，就沿用原本的記號。系統管理員的副本不受限。
    /// </summary>
    public static (string? OwnerId, string? OwnerName) CopiedFrom(ReportSharing? source, string? userId, bool isAdmin, bool isSample)
    {
        if (isAdmin || isSample || source is null) return (null, null);
        if (!string.IsNullOrEmpty(source.CopiedFromOwnerId)) return (source.CopiedFromOwnerId, source.CopiedFromOwnerName);
        if (string.IsNullOrEmpty(source.OwnerId)) return ("(admin)", "系統管理員"); // 沒有擁有者的舊報表歸系統管理員
        return source.OwnerId == userId ? (null, null) : (source.OwnerId, source.OwnerName);
    }

    /// <summary>整理分享清單：去掉擁有者自己、重複的人、沒有權限的項目。</summary>
    public static List<ReportShare> Normalize(IEnumerable<ReportShare>? shares, string? ownerId) =>
        (shares ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.UserId) && s.UserId != ownerId && s.Permission != ReportPermission.None)
            .GroupBy(s => s.UserId.Trim())
            .Select(g => new ReportShare { UserId = g.Key, Permission = g.Max(x => x.Permission) })
            .ToList();
}
