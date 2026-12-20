using System.Text.Json.Nodes;
using FusionBI.Application.Ai;
using Xunit;

namespace FusionBI.UnitTests;

public class AskFocusTests
{
    [Fact]
    public void NoFocusAddsNothing()
    {
        Assert.Equal("", AskService.FocusContext(null));
        Assert.Equal("", AskService.FocusContext(new AskFocus(PageName: "總覽", Filters: ["region = 北區"])));
    }

    [Fact]
    public void DescribesVisualPointTextAndFilters()
    {
        var focus = new AskFocus(
            PageName: "總覽",
            Visuals: [new FocusVisual("v1", "各區營收", "bar", "SELECT region, SUM(amount) AS revenue FROM orders GROUP BY 1",
                X: "region", Y: ["revenue"], Columns: ["region", "revenue"],
                Rows: [new JsonObject { ["region"] = "北區", ["revenue"] = 120 }], TotalRows: 5)],
            Point: new FocusPoint("v1", "北區", null, JsonValue.Create(120)),
            SelectedText: "北區營收",
            Filters: ["channel = 線上"]);
        var text = AskService.FocusContext(focus);
        Assert.Contains("各區營收", text);
        Assert.Contains("SELECT region", text);
        Assert.Contains("共 5 列，以下是前 1 列", text);
        Assert.Contains("類別「北區」", text);
        Assert.Contains("反白的文字：「北區營收」", text);
        Assert.Contains("channel = 線上", text);
    }
}
