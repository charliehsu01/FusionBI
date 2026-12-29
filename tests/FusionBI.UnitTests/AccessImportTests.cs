using FusionBI.Application.Access;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Users;

namespace FusionBI.UnitTests;

public sealed class AccessImportTests
{
    private static RawTable Table(params string?[][] rows) => new(rows, [], null, null, ",");

    private static readonly List<AppUser> Users =
    [
        new() { Id = "u1", Username = "E1001", DisplayName = "王小明" },
        new() { Id = "u2", Username = "E1002", DisplayName = "林美華" },
        new() { Id = "u3", Username = "amy", DisplayName = "Amy", Email = "amy@acme.com" },
    ];

    [Fact]
    public void Parse_finds_header_aliases_and_skips_blank_or_incomplete_rows()
    {
        var (rows, warnings) = AccessImport.Parse(Table(
            ["公司組織表", null],
            ["部門", "員編", "姓名", "角色說明"],
            ["業務", "E1001", "王小明", "會被忽略"],
            [null, null, null],
            ["業務", "", "沒帳號"],
            ["業務", "e1001", "重複"],
            ["財務", "amy@acme.com", null]));
        Assert.Equal(2, rows.Count);
        Assert.Equal("業務", rows[0].Role);
        Assert.Equal("amy@acme.com", rows[1].Username);
        Assert.Single(warnings);
    }

    [Fact]
    public void Parse_without_header_explains_what_is_needed()
    {
        var ex = Assert.Throws<UploadRuleException>(() => AccessImport.Parse(Table(["a", "b"], ["c", "d"])));
        Assert.Contains("角色", ex.Message);
    }

    [Fact]
    public void Plan_merge_adds_members_matches_email_and_lists_new_accounts()
    {
        var access = new AccessSettings { Roles = [new AccessRole { Id = "r1", Name = "業務", Members = ["u2"] }] };
        List<AccessImportRow> rows = [new("業務", "E1001"), new("業務", "E9999", "新同事"), new("財務", "amy@acme.com")];
        var p = AccessImport.Plan(rows, access, Users);
        var sales = Assert.Single(p.Roles, r => r.Name == "業務");
        Assert.False(sales.IsNew);
        Assert.Equal("E1001", Assert.Single(sales.Add).Username);
        Assert.Equal("E9999", Assert.Single(p.NewAccounts).Username);
        Assert.True(Assert.Single(p.Roles, r => r.Name == "財務").IsNew);
    }

    [Fact]
    public void Apply_only_adds_members_creates_missing_roles_and_keeps_tools()
    {
        var access = new AccessSettings
        {
            Roles = [new AccessRole { Id = "r1", Name = "業務", Members = ["u2"], Tools = [new("erp")] }],
        };
        List<AccessImportRow> rows = [new("業務", "E1001"), new("主管", "E1002")];
        var next = AccessImport.Apply(rows, access, Users);

        var sales = Assert.Single(next.Roles, r => r.Name == "業務");
        Assert.Equal(2, sales.Members.Count); // 原本的 u2 保留，加入 u1
        Assert.Single(sales.Tools);
        var boss = Assert.Single(next.Roles, r => r.Name == "主管"); // 不存在的角色自動建立
        Assert.Equal("u2", Assert.Single(boss.Members));
        Assert.Null(boss.Description); // 匯入不處理角色說明，在權限頁填
        Assert.Empty(boss.Tools);
        Assert.Equal("u2", Assert.Single(access.Roles[0].Members)); // 原本的設定沒被改到
    }

    [Fact]
    public void Conflicts_flag_different_names_and_case_only_differences()
    {
        List<AccessImportRow> rows =
        [
            new("業務", "E1001", "王小明"), new("主管", "E1001", "王曉明"),   // 名單內不一致
            new("業務", "E1002", "林小華"),                                   // 跟系統姓名不同
            new("業務", "E9999", "新人"), new("財務", "e9999", "新人"),        // 只差大小寫
            new("業務", "amy", "Amy"),                                         // 一致，不提醒
        ];
        var c = AccessImport.Conflicts(rows, Users);
        Assert.Equal(3, c.Count);
        Assert.Contains(c, x => x.Contains("E1001") && x.Contains("王曉明"));
        Assert.Contains(c, x => x.Contains("E1002") && x.Contains("林美華"));
        Assert.Contains(c, x => x.Contains("大小寫"));
    }
}
