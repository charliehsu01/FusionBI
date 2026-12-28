using FusionBI.Domain.Reports;

namespace FusionBI.UnitTests;

public class ReportAccessTests
{
    private static ReportSharing Owned(string owner) => new() { OwnerId = owner, OwnerName = "Owner" };

    [Fact]
    public void Owner_admin_and_legacy_reports()
    {
        Assert.Equal(ReportAccessLevel.Manage, ReportAccessRules.Level(Owned("amy"), "amy", false));
        Assert.Equal(ReportAccessLevel.None, ReportAccessRules.Level(Owned("amy"), "bob", false));
        Assert.Equal(ReportAccessLevel.Manage, ReportAccessRules.Level(Owned("amy"), "bob", true));
        // 上線前就存在、沒有擁有者的報表：歸系統管理員
        Assert.Equal(ReportAccessLevel.None, ReportAccessRules.Level(null, "bob", false));
        Assert.Equal(ReportAccessLevel.Manage, ReportAccessRules.Level(null, "admin", true));
        // 示範報表：大家都能看，只有管理員能管理
        Assert.Equal(ReportAccessLevel.View, ReportAccessRules.Level(null, "bob", false, isSample: true));
        Assert.Equal(ReportAccessLevel.None, ReportAccessRules.Level(Owned("amy"), null, false));
    }

    [Fact]
    public void Shares_and_everyone_take_the_highest_permission()
    {
        var a = Owned("amy");
        a.Users = [new() { UserId = "bob", Permission = ReportPermission.View }, new() { UserId = "cat", Permission = ReportPermission.Edit }];
        Assert.Equal(ReportAccessLevel.View, ReportAccessRules.Level(a, "bob", false));
        Assert.Equal(ReportAccessLevel.Edit, ReportAccessRules.Level(a, "cat", false));
        Assert.Equal(ReportAccessLevel.None, ReportAccessRules.Level(a, "dan", false));

        a.Everyone = ReportPermission.View;
        Assert.Equal(ReportAccessLevel.View, ReportAccessRules.Level(a, "dan", false));
        Assert.Equal(ReportAccessLevel.Edit, ReportAccessRules.Level(a, "cat", false)); // 個人權限比較高
        a.Everyone = ReportPermission.Edit;
        Assert.Equal(ReportAccessLevel.Edit, ReportAccessRules.Level(a, "bob", false)); // 所有人比較高
        // 分享再多，也不會變成能刪除 / 改分享
        Assert.Equal(ReportAccessLevel.Manage, ReportAccessRules.Level(a, "amy", false));
    }

    [Fact]
    public void Share_list_is_normalized()
    {
        var list = ReportAccessRules.Normalize(
        [
            new() { UserId = "bob", Permission = ReportPermission.View },
            new() { UserId = "bob", Permission = ReportPermission.Edit },
            new() { UserId = "amy", Permission = ReportPermission.Edit },
            new() { UserId = "  ", Permission = ReportPermission.Edit },
            new() { UserId = "cat", Permission = ReportPermission.None },
        ], ownerId: "amy");
        Assert.Equal("bob:Edit", string.Join(",", list.Select(s => $"{s.UserId}:{s.Permission}")));
    }
}
