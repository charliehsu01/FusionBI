using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Infrastructure.Connectors;
using Xunit;

namespace FusionBI.UnitTests;

/// <summary>各種自訂 MCP 伺服器的包裝方式（例如公司自己寫的 Tableau 查詢工具）。</summary>
public class RowParserWrapperTests
{
    private const string Payload = """{"data":{"data":[{"Y Q":"2024Q3","SUM(Yom Pur Amt)":1},{"Y Q":"2026Q3","SUM(Yom Pur Amt)":2},{"Y Q":"2025Q1","SUM(Yom Pur Amt)":3}]},"isError":false}""";

    private static JsonObject TextResult(string text) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
    };

    private static void AssertQuarterRows(List<JsonObject> rows)
    {
        Assert.Equal(3, rows.Count);
        Assert.Equal("2024Q3", rows[0]["Y Q"]!.GetValue<string>());
        Assert.Equal(2, rows[1]["SUM(Yom Pur Amt)"]!.GetValue<int>());
        Assert.False(rows[0].ContainsKey("isError"));
    }

    [Fact]
    public void NestedDataInText() => AssertQuarterRows(RowParser.FromToolResult(TextResult(Payload)));

    [Fact]
    public void NestedDataInStructuredContent()
    {
        var r = TextResult("ok");
        r["structuredContent"] = JsonNode.Parse(Payload);
        AssertQuarterRows(RowParser.FromToolResult(r));
    }

    [Fact]
    public void FastMcpWrapsStringResult()
    {
        // FastMCP：工具回傳字串時 structuredContent = {"result": "<JSON 字串>"}，文字內容是同一段字串
        var r = TextResult(Payload);
        r["structuredContent"] = new JsonObject { ["result"] = Payload };
        AssertQuarterRows(RowParser.FromToolResult(r));
    }

    [Fact]
    public void DataFieldHoldsJsonString()
    {
        var inner = """{"data":[{"Y Q":"2024Q3","SUM(Yom Pur Amt)":1},{"Y Q":"2026Q3","SUM(Yom Pur Amt)":2},{"Y Q":"2025Q1","SUM(Yom Pur Amt)":3}]}""";
        var text = new JsonObject { ["data"] = inner, ["isError"] = false }.ToJsonString();
        AssertQuarterRows(RowParser.FromToolResult(TextResult(text)));
        // 整段再被轉成一次字串
        AssertQuarterRows(RowParser.FromToolResult(TextResult(JsonSerializer.Serialize(Payload))));
    }

    [Fact]
    public void PayloadErrorIsReported()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            RowParser.FromToolResult(TextResult("""{"isError":true,"error":"datasource_id 不存在"}""")));
        Assert.Contains("datasource_id 不存在", ex.Message);
    }

    [Fact]
    public void PlainObjectsStayAsOneRow()
    {
        var rows = RowParser.FromToolResult(TextResult("""{"total":5,"region":"北區"}"""));
        Assert.Single(rows);
        Assert.Equal(5, rows[0]["total"]!.GetValue<int>());
        var single = RowParser.FromToolResult(TextResult("""{"count":5}"""));
        Assert.Equal(5, single[0]["count"]!.GetValue<int>());
    }

    // ── 資料位置 ──

    private const string Multi = """{"summary":[{"total":30}],"detail":[{"id":1,"amt":10},{"id":2,"amt":20}],"meta":{"page":1}}""";

    [Fact]
    public void AutoPathMatchesAutomaticUnwrap()
    {
        Assert.Equal("/data/data", RowParser.AutoPath(JsonNode.Parse(Payload)));
        Assert.Equal("", RowParser.AutoPath(JsonNode.Parse("[1,2]")));
        Assert.Null(RowParser.AutoPath(JsonNode.Parse("""{"total":5,"region":"北"}""")));
        // 包成文字的也找得到
        Assert.Equal("/result/data/data", RowParser.AutoPath(new JsonObject { ["result"] = Payload }));
    }

    [Fact]
    public void ChosenPathPicksTheRightArray()
    {
        var payload = JsonNode.Parse(Multi);
        // 自動只會拿第一個找到的（這裡沒有常見名稱，整份當一列）；指定 /detail 才拿到明細
        var rows = RowParser.FromPath(payload, "/detail");
        Assert.Equal(2, rows.Count);
        Assert.Equal(20, rows[1]["amt"]!.GetValue<int>());
        Assert.Single(RowParser.FromPath(payload, "/summary"));
        Assert.Single(RowParser.FromPath(payload, "/meta"));
    }

    [Fact]
    public void PathGoesThroughJsonStrings()
    {
        var payload = new JsonObject { ["result"] = Payload };
        AssertQuarterRows(RowParser.FromPath(payload, "/result/data/data"));
        AssertQuarterRows(RowParser.FromPath(payload, "/result")); // 選到上層物件：從那裡自動往下拆
    }

    [Fact]
    public void MissingPathExplainsWhatExists()
    {
        var ex = Assert.Throws<KeyNotFoundException>(() => RowParser.FromPath(JsonNode.Parse(Multi), "/details"));
        Assert.Contains("summary", ex.Message);
        Assert.Contains("detail", ex.Message);
    }

    [Fact]
    public void KeysWithSlashesAreEscaped()
    {
        var payload = JsonNode.Parse("""{"a/b":[{"x":1}],"c~d":[{"x":2},{"x":3}]}""");
        Assert.Single(RowParser.FromPath(payload, "/a~1b"));
        Assert.Equal(2, RowParser.FromPath(payload, "/c~0d").Count);
    }

    [Fact]
    public void ShapeLooksLikeFolders()
    {
        var root = RowParser.Shape(new JsonObject { ["result"] = Payload, ["ok"] = true });
        Assert.Equal("object", root.Kind);
        var result = root.Children.Single(c => c.Name == "result");
        Assert.True(result.FromString);
        Assert.Equal("object", result.Kind);
        var data = result.Children.Single(c => c.Name == "data").Children.Single(c => c.Name == "data");
        Assert.Equal("array", data.Kind);
        Assert.Equal(3, data.Count);
        Assert.Equal("/result/data/data", data.Path);
        Assert.Equal("第 1 筆", data.Children[0].Name);
        Assert.Contains(data.Children[0].Children, c => c.Name == "Y Q" && c.Kind == "value" && c.Preview == "2024Q3");
        Assert.Equal("value", root.Children.Single(c => c.Name == "ok").Kind);
    }

    [Fact]
    public void PayloadPrefersStructuredContent()
    {
        var r = TextResult("ignored");
        r["structuredContent"] = JsonNode.Parse(Multi);
        Assert.Equal(2, RowParser.FromPath(RowParser.Payload(r), "/detail").Count);
        var t = TextResult(Multi);
        Assert.Equal(2, RowParser.FromPath(RowParser.Payload(t), "/detail").Count);
    }

    // ── 各種包法的文字內容（資料位置選擇器要能展開） ──

    [Fact]
    public void DoubleEncodedTextCanBeBrowsedAndPicked()
    {
        // tool 回傳字串、框架又 JSON 編碼一次："{\"data\":…}"
        var r = TextResult(System.Text.Json.JsonSerializer.Serialize(Payload));
        var payload = RowParser.Payload(r);
        Assert.Equal("/data/data", RowParser.AutoPath(payload));
        var root = RowParser.Shape(payload);
        Assert.Equal("object", root.Kind);
        Assert.Equal(3, root.Children.Single(c => c.Name == "data").Children.Single().Count);
        AssertQuarterRows(RowParser.FromPath(payload, "/data/data"));
        AssertQuarterRows(RowParser.FromToolResult(r));
    }

    [Fact]
    public void CodeFenceAndPrefixTextAreUnwrapped()
    {
        foreach (var text in new[] { "```json\n" + Payload + "\n```", "Result: " + Payload, Payload + "\n" })
        {
            var r = TextResult(text);
            Assert.Equal("/data/data", RowParser.AutoPath(RowParser.Payload(r)));
            AssertQuarterRows(RowParser.FromToolResult(r));
        }
    }

    [Fact]
    public void ShortBracketsInPlainTextAreNotData()
    {
        var payload = RowParser.Payload(TextResult("查詢完成，共 [3] 筆資料，請到報表頁查看詳細結果與說明文字。"));
        Assert.Equal("value", RowParser.Shape(payload).Kind);
    }

    [Fact]
    public void RawShowsWhatWasReceived()
    {
        var raw = RowParser.Raw(TextResult(Payload));
        Assert.Contains("SUM(Yom Pur Amt)", raw);
        Assert.Contains("…（共", RowParser.Raw(TextResult(new string('x', 9000))));
    }

    // ── 不標準的 JSON ──

    [Theory]
    [InlineData("{'data': {'data': [{'Y Q': '2024Q3', 'SUM(Yom Pur Amt)': 1}, {'Y Q': '2026Q3', 'SUM(Yom Pur Amt)': 2}, {'Y Q': '2025Q1', 'SUM(Yom Pur Amt)': 3}]}, 'isError': False}")]
    [InlineData("{\\\"data\\\": {\\\"data\\\": [{\\\"Y Q\\\": \\\"2024Q3\\\", \\\"SUM(Yom Pur Amt)\\\": 1}, {\\\"Y Q\\\": \\\"2026Q3\\\", \\\"SUM(Yom Pur Amt)\\\": 2}, {\\\"Y Q\\\": \\\"2025Q1\\\", \\\"SUM(Yom Pur Amt)\\\": 3}]}, \\\"isError\\\": false}")]
    [InlineData("{\"data\": {\"data\": [{\"Y Q\": \"2024Q3\", \"SUM(Yom Pur Amt)\": 1,}, {\"Y Q\": \"2026Q3\", \"SUM(Yom Pur Amt)\": 2}, {\"Y Q\": \"2025Q1\", \"SUM(Yom Pur Amt)\": 3},]}, \"isError\": false}")]
    public void NonStandardJsonIsConverted(string text)
    {
        var r = TextResult(text);
        Assert.Equal("/data/data", RowParser.AutoPath(RowParser.Payload(r)));
        AssertQuarterRows(RowParser.FromToolResult(r));
    }

    [Fact]
    public void PythonValuesBecomeJson()
    {
        var n = LenientJson.Python("{'a': None, 'b': True, 'c': Decimal('12.50'), 'd': (1, 2), 'e': 'it\\'s'}")!;
        Assert.Null(n["a"]);
        Assert.True(n["b"]!.GetValue<bool>());
        Assert.Equal(12.5m, n["c"]!.GetValue<decimal>());
        Assert.Equal(2, n["d"]!.AsArray().Count);
        Assert.Equal("it's", n["e"]!.GetValue<string>());
        Assert.Null(LenientJson.Python("{'when': datetime.date(2024, 1, 2)}")); // 不認得就放棄，不亂猜
    }

    [Fact]
    public void JsonLinesBecomeArray()
    {
        var rows = RowParser.FromToolResult(TextResult("{\"Y Q\": \"2024Q3\", \"SUM(Yom Pur Amt)\": 1}\n{\"Y Q\": \"2026Q3\", \"SUM(Yom Pur Amt)\": 2}\n{\"Y Q\": \"2025Q1\", \"SUM(Yom Pur Amt)\": 3}"));
        AssertQuarterRows(rows);
    }
}
