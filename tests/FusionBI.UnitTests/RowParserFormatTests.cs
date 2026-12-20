using System.Text.Json.Nodes;
using FusionBI.Infrastructure.Connectors;
using Xunit;

namespace FusionBI.UnitTests;

public class RowParserFormatTests
{
    [Theory]
    [InlineData("1,234", 1234d)]
    [InlineData("$1,234.50", 1234.5d)]
    [InlineData("NT$ 300", 300d)]
    [InlineData("(1,234)", -1234d)]
    [InlineData("-12.5%", -0.125d)]
    [InlineData("8.6%", 0.086d)]
    public void ParsesFormattedNumbers(string text, double expected) =>
        Assert.Equal(expected, RowParser.FormattedNumber(text)!.Value, 6);

    [Theory]
    [InlineData("1,2")]
    [InlineData("12,34")]
    [InlineData("北區")]
    [InlineData("2026-01-01")]
    public void LeavesTextAlone(string text) => Assert.Null(RowParser.FormattedNumber(text));

    [Fact]
    public void ParsesCsvWrappedInJsonString()
    {
        var rows = RowParser.ParseText(System.Text.Json.JsonSerializer.Serialize("Region,Sales\n北區,\"1,200\"\n南區,300")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("北區", rows[0]["Region"]!.GetValue<string>());
        Assert.Equal(1200d, rows[0]["Sales"]!.GetValue<double>());
    }

    [Fact]
    public void ParsesTableauSheetArray()
    {
        var json = """[{"sheetName":"各區","columns":["Region",{"name":"Sales"}],"rows":[["北區","1,200"],["南區",300]],"sheetStatus":"ok"}]""";
        var rows = RowParser.ToRows(JsonNode.Parse(json));
        Assert.Equal(2, rows.Count);
        Assert.Equal(1200d, rows[0]["Sales"]!.GetValue<double>());
        Assert.Equal(300, rows[1]["Sales"]!.GetValue<int>());
        Assert.False(rows[0].ContainsKey("sheet"));
    }
}
