using FusionBI.Domain.Settings;
using Xunit;

namespace FusionBI.UnitTests;

public class LlmModelsTests
{
    private static LlmSettings Settings() => new()
    {
        Provider = LlmProvider.Anthropic,
        Anthropic = new AnthropicSettings { ApiKey = "k", Model = "claude-sonnet-5-5", ExtraModels = ["claude-opus-5-5", "claude-haiku-5-5"] },
        OpenAi = new OpenAiSettings { ApiKey = "k2", Model = "gpt-6.2-sol" },
        // 沒設定好的連線不會出現在清單
        AzureOpenAi = new AzureOpenAiSettings { Endpoint = "https://x", Deployment = "gpt" },
    };

    [Fact]
    public void Available_lists_configured_connections_with_their_extra_models()
    {
        var all = LlmModels.Available(Settings());
        Assert.Equal(["anthropic:claude-sonnet-5-5", "anthropic:claude-opus-5-5", "anthropic:claude-haiku-5-5", "openai:gpt-6.2-sol"], all.Select(c => c.Id));
        Assert.Empty(LlmModels.Available(new LlmSettings { Provider = LlmProvider.None, Anthropic = new AnthropicSettings { ApiKey = "k" } }));
    }

    [Fact]
    public void Members_always_get_the_default_model()
    {
        var s = Settings();
        s.DefaultModel = "anthropic:claude-haiku-5-5";
        Assert.Equal("anthropic:claude-haiku-5-5", LlmModels.Pick(s, null, isAdmin: false, isReportAdmin: false)!.Id);
        // 一般使用者送了別的模型也不採用
        Assert.Equal("anthropic:claude-haiku-5-5", LlmModels.Pick(s, "anthropic:claude-opus-5-5", isAdmin: false, isReportAdmin: false)!.Id);
        // 指定的預設模型已經不存在：改用使用中的供應商的主要模型
        s.DefaultModel = "anthropic:gone";
        Assert.Equal("anthropic:claude-sonnet-5-5", LlmModels.Pick(s, null, false, false)!.Id);
    }

    [Fact]
    public void Report_admins_pick_from_the_allowed_list_and_admins_from_everything()
    {
        var s = Settings();
        s.ReportAdminModels = ["anthropic:claude-opus-5-5"];
        var all = LlmModels.Available(s);
        Assert.Equal(["anthropic:claude-sonnet-5-5", "anthropic:claude-opus-5-5"], LlmModels.Pickable(s, all, isAdmin: false, isReportAdmin: true).Select(c => c.Id));
        Assert.Equal("anthropic:claude-opus-5-5", LlmModels.Pick(s, "anthropic:claude-opus-5-5", false, true)!.Id);
        // 不在允許清單：改用預設模型
        Assert.Equal("anthropic:claude-sonnet-5-5", LlmModels.Pick(s, "openai:gpt-6.2-sol", false, true)!.Id);
        // 系統管理員：所有已設定的模型
        Assert.Equal("openai:gpt-6.2-sol", LlmModels.Pick(s, "openai:gpt-6.2-sol", isAdmin: true, isReportAdmin: false)!.Id);
    }

    [Fact]
    public void For_switches_provider_and_model_only()
    {
        var s = Settings();
        var opus = LlmModels.Available(s).Single(c => c.Model == "claude-opus-5-5");
        var x = LlmModels.For(s, opus);
        Assert.Equal(LlmProvider.Anthropic, x.Provider);
        Assert.Equal("claude-opus-5-5", x.Anthropic.Model);
        Assert.Equal("k", x.Anthropic.ApiKey);
        Assert.Equal("claude-sonnet-5-5", s.Anthropic.Model); // 原本的設定不變
        var gpt = LlmModels.For(s, LlmModels.Available(s).Single(c => c.Provider == LlmProvider.OpenAi));
        Assert.Equal(LlmProvider.OpenAi, gpt.Provider);
    }

    [Fact]
    public void Clean_drops_blank_duplicate_and_main_names()
    {
        Assert.Equal("b,c", string.Join(",", LlmModels.Clean([" b ", "", "a", "b", "c", "x\ny"], "a")));
    }
}
