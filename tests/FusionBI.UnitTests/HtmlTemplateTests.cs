using System.Text.Json.Nodes;
using FusionBI.Application.Reports;
using Xunit;

namespace FusionBI.UnitTests;

public class HtmlTemplateTests
{
    private static readonly List<JsonObject> Rows =
    [
        new() { ["region"] = "北區", ["revenue"] = 1200.4, ["rate"] = 0.253 },
        new() { ["region"] = "南區", ["revenue"] = 600, ["rate"] = -0.05 },
        new() { ["region"] = "<b>東區</b>", ["revenue"] = 300, ["rate"] = 0.1 },
    ];

    private static string R(string t) => HtmlTemplate.Render(t, Rows).Html;

    [Fact]
    public void FirstRowValuesAndFormats()
    {
        Assert.Equal("北區：$1,200 / 25.3% / 1,200.4", R("{{region}}：{{revenue | currency}} / {{rate | percent}} / {{revenue}}"));
    }

    [Fact]
    public void EscapesDataSoItCannotInjectHtml()
    {
        Assert.Contains("&lt;b&gt;東區&lt;/b&gt;", R("{{#each rows}}{{region}}{{/each}}"));
        Assert.DoesNotContain("<b>東區", R("{{#each rows}}{{region}}{{/each}}"));
    }

    [Fact]
    public void LoopsWithLimitIndexAndPercentOfMax()
    {
        Assert.Equal("1.北區=100 2.南區=50 ", R("{{#each rows limit=2}}{{@number}}.{{region}}={{pct revenue}} {{/each}}"));
    }

    [Fact]
    public void Aggregates()
    {
        Assert.Equal("3|$2,100|$700|$1,200|300", R("{{count}}|{{sum revenue | currency}}|{{avg revenue | currency}}|{{max revenue | currency}}|{{min revenue}}"));
    }

    [Fact]
    public void Conditions()
    {
        Assert.Equal("up down up ", R("{{#each rows}}{{#if rate > 0}}up{{else}}down{{/if}} {{/each}}"));
        Assert.Equal("yes", R("{{#if region == \"北區\"}}yes{{else}}no{{/if}}"));
        Assert.Equal("no", R("{{#if !region}}yes{{else}}no{{/if}}"));
    }

    [Fact]
    public void ReportsUnknownFieldsAndSyntaxErrors()
    {
        var r = HtmlTemplate.Render("{{nope}}", Rows);
        Assert.Contains("找不到欄位「nope」", r.Warnings);
        Assert.Contains("少了結尾", HtmlTemplate.Render("{{#each rows}}x", Rows).Html);
        Assert.Contains("fb-error", HtmlTemplate.Render("{{/if}}", Rows).Html);
    }

    [Fact]
    public void WorksWithoutRows()
    {
        Assert.Equal("<p>說明文字</p>", HtmlTemplate.Render("<p>說明文字</p>{{#each rows}}x{{/each}}", []).Html);
    }

    [Fact]
    public void DocumentBlocksScripts()
    {
        var doc = HtmlTemplate.Document("<p>x</p>");
        Assert.Contains("default-src 'none'", doc);
        Assert.DoesNotContain("script-src", doc);
    }
}
