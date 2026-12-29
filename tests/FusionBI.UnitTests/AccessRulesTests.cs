using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.UnitTests;

public sealed class AccessRulesTests
{
    private static DataSourceConnection Src(string id) => new() { Id = id, Name = id };

    private static AccessSettings Settings() => new()
    {
        Roles =
        [
            new AccessRole { Id = "sales", Name = "業務", Members = ["amy", "bob"], Tools = [new("erp", "get_orders")] },
            new AccessRole { Id = "fin", Name = "財務", Members = ["bob"], Tools = [new("finance")] },
        ],
    };

    [Fact]
    public void User_without_roles_sees_no_tools()
    {
        var scope = AccessRules.ScopeFor(Settings(), "zoe");
        Assert.False(scope.Unrestricted);
        Assert.False(scope.Allows(Src("erp"), "get_orders"));
        Assert.False(scope.Allows(Src("finance"), "ledger"));
    }

    [Fact]
    public void Roles_grant_single_tools_or_whole_sources_and_combine()
    {
        var amy = AccessRules.ScopeFor(Settings(), "amy");
        Assert.True(amy.Allows(Src("erp"), "get_orders"));
        Assert.False(amy.Allows(Src("erp"), "get_salaries"));
        Assert.False(amy.Allows(Src("finance"), "ledger"));

        var bob = AccessRules.ScopeFor(Settings(), "bob");
        Assert.True(bob.Allows(Src("erp"), "get_orders"));
        Assert.True(bob.Allows(Src("finance"), "ledger"));
        Assert.True(bob.Allows(Src("finance"), "new_tool_added_later"));
    }

    [Fact]
    public void Built_in_samples_are_always_allowed_and_null_settings_deny()
    {
        var sample = new DataSourceConnection { Id = BuiltInSources.Ids.First(), Name = "範例" };
        Assert.True(AccessRules.ScopeFor(null, "zoe").Allows(sample, "orders"));
        Assert.False(AccessRules.ScopeFor(null, "zoe").Allows(Src("erp"), "get_orders"));
        Assert.True(ToolScope.All.Allows(Src("erp"), "anything"));
    }

    [Fact]
    public void Validate_trims_dedupes_and_rejects_bad_names()
    {
        var a = new AccessSettings
        {
            Roles =
            [
                new AccessRole { Name = "  業務 ", Members = ["amy", "amy", " "], Tools = [new("erp"), new("erp", "get_orders"), new("crm", " t1 "), new("crm", "t1")] },
                new AccessRole { Name = "業務" },
                new AccessRole { Name = "" },
            ],
        };
        var errors = AccessRules.Validate(a);
        Assert.Equal("業務", a.Roles[0].Name);
        Assert.Equal("amy", Assert.Single(a.Roles[0].Members));
        Assert.Equal(2, a.Roles[0].Tools.Count); // erp 整個來源 + crm/t1
        Assert.Contains(errors, e => e.Contains("重複"));
        Assert.Contains(errors, e => e.Contains("空白"));
    }
}
