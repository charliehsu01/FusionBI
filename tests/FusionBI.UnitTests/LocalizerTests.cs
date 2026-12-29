using System.Text.Json.Nodes;
using FusionBI.Application.Common;
using FusionBI.Application.Common;
using Xunit;

namespace FusionBI.UnitTests;

public class LocalizerTests
{
    [Fact]
    public void Traditional_chinese_is_unchanged()
    {
        Assert.Equal("找不到報表「sales」。", Localizer.Translate("找不到報表「sales」。", UiLanguage.TraditionalChinese));
    }

    [Fact]
    public void Exact_message_is_translated()
    {
        Assert.Equal("Incorrect username or password.", Localizer.Translate("帳號或密碼不正確。", UiLanguage.English));
        Assert.Equal("账号或密码不正确。", Localizer.Translate("帳號或密碼不正確。", UiLanguage.SimplifiedChinese));
    }

    [Fact]
    public void Template_keeps_values()
    {
        Assert.Equal("Report \"sales-overview\" not found.", Localizer.Translate("找不到報表「sales-overview」。", UiLanguage.English));
        Assert.Equal("Passwords need at least 8 characters.", Localizer.Translate("密碼至少需要 8 個字元。", UiLanguage.English));
    }

    [Fact]
    public void Nested_messages_are_translated_too()
    {
        var text = "資料集「orders」沒有載入：資料來源「crm」已停用。";
        Assert.Equal("Dataset \"orders\" wasn't loaded: Data source \"crm\" is disabled.", Localizer.Translate(text, UiLanguage.English));
    }

    [Fact]
    public void Prefix_plus_raw_error()
    {
        Assert.Equal("Loading fields failed: timeout", Localizer.Translate("讀取欄位失敗：timeout", UiLanguage.English));
    }

    [Fact]
    public void Unknown_text_is_returned_as_is()
    {
        Assert.Equal("營收", Localizer.Translate("營收", UiLanguage.English));
        Assert.Equal("plain english", Localizer.Translate("plain english", UiLanguage.English));
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-cn", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("", "zh-TW")]
    [InlineData("fr", "zh-TW")]
    public void Normalize_language(string input, string expected) => Assert.Equal(expected, UiLanguage.Normalize(input));

    [Fact]
    public void Json_translator_only_touches_message_fields()
    {
        var node = JsonNode.Parse("""
            {"title":"找不到報表","detail":"找不到報表「x」。",
             "visuals":[{"id":"a","error":"帳號或密碼不正確。","rows":[{"error":"帳號或密碼不正確。"}]}],
             "warnings":["帳號或密碼不正確。"],"name":"帳號或密碼不正確。"}
            """)!;
        Assert.True(JsonTranslator.Translate(node, UiLanguage.English, problem: true));
        Assert.Equal("Report not found", (string?)node["title"]);
        Assert.Equal("Report \"x\" not found.", (string?)node["detail"]);
        Assert.Equal("Incorrect username or password.", (string?)node["visuals"]![0]!["error"]);
        Assert.Equal("帳號或密碼不正確。", (string?)node["visuals"]![0]!["rows"]![0]!["error"]);
        Assert.Equal("Incorrect username or password.", (string?)node["warnings"]![0]);
        Assert.Equal("帳號或密碼不正確。", (string?)node["name"]);
    }

    [Fact]
    public void Ai_instruction_only_for_other_languages()
    {
        Assert.Null(UiLanguage.AiInstruction(UiLanguage.TraditionalChinese));
        Assert.Contains("English", UiLanguage.AiInstruction(UiLanguage.English));
        Assert.Contains("简体中文", UiLanguage.AiInstruction(UiLanguage.SimplifiedChinese));
    }
}
