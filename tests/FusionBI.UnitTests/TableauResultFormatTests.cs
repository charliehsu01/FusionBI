using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Infrastructure.Connectors;
using FusionBI.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FusionBI.UnitTests;

/// <summary>
/// Tableau MCP（github.com/tableau/tableau-mcp）各種官方回傳格式，形狀取自官方的測試：
///   query-datasource → {"data":[...], "mcp":{"resultInfo":...}}
///   get-view-data    → JSON 字串包的 CSV、多工作表陣列（REST 3.30+ allData）、或 resource_link（設定 S3 時）
/// </summary>
public class TableauResultFormatTests
{
    private static JsonObject TextResult(string text) =>
        new() { ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } } };

    private static McpResultReader Reader(HttpMessageHandler? handler = null) =>
        new(new FakeHttpFactory(handler ?? new CsvHandler("")), NullLogger<McpResultReader>.Instance);

    [Fact]
    public async Task QueryDatasourceObjectWithMcpInfo()
    {
        var text = """
            {"data":[{"Category":"Technology","SUM(Profit)":146543.37559999965},{"Category":"Furniture","SUM(Profit)":19729.995600000024}],
             "mcp":{"resultInfo":{"returnedCount":2,"truncated":true,"truncationReason":"admin-cap"}}}
            """;
        var rows = await Reader().ReadRowsAsync(TextResult(text), "query-datasource", default);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Technology", rows[0]["Category"]!.GetValue<string>());
        Assert.Equal(146543.37559999965, rows[0]["SUM(Profit)"]!.GetValue<double>(), 6);
        Assert.False(rows[0].ContainsKey("mcp"));
    }

    [Fact]
    public async Task ViewDataInlineCsvAsJsonString()
    {
        // dataToolResultToCallToolResult：text = JSON.stringify(csv)
        var text = JsonSerializer.Serialize("Region,Sales\r\nWest,\"1,200\"\r\nEast,200");
        var rows = await Reader().ReadRowsAsync(TextResult(text), "get-view-data", default);
        Assert.Equal(2, rows.Count);
        Assert.Equal("West", rows[0]["Region"]!.GetValue<string>());
        Assert.Equal(1200d, rows[0]["Sales"]!.GetValue<double>());
    }

    [Fact]
    public async Task ViewAllDataSheetsSkipsBrokenSheet()
    {
        var text = """
            [{"sheetName":"Sales","columns":["Region","Sales"],"rows":[["West","100"],["East","200"]],"sheetStatus":"OK"},
             {"sheetName":"Broken","columns":[],"rows":[],"sheetStatus":"ERROR","errorDetail":"Sheet could not be rendered"}]
            """;
        var rows = await Reader().ReadRowsAsync(TextResult(text), "get-view-data", default);
        Assert.Equal(2, rows.Count);
        Assert.Equal(100L, rows[0]["Sales"]!.GetValue<long>());
        // 只剩一張正常的工作表時不加 sheet 欄位
        Assert.False(rows[0].ContainsKey("sheet"));
    }

    [Fact]
    public async Task ViewAllDataMultipleSheetsAddSheetColumn()
    {
        var text = """
            [{"sheetName":"Sales","columns":["Region"],"rows":[["West"]],"sheetStatus":"OK"},
             {"sheetName":"Profit","columns":["Region"],"rows":[["East"]],"sheetStatus":"OK"}]
            """;
        var rows = await Reader().ReadRowsAsync(TextResult(text), "get-view-data", default);
        Assert.Equal("Sales,Profit", string.Join(",", rows.Select(r => r["sheet"]!.GetValue<string>())));
    }

    [Fact]
    public async Task ViewAllDataAllSheetsFailedReportsError()
    {
        var text = """[{"sheetName":"Broken","columns":[],"rows":[],"sheetStatus":"ERROR","errorDetail":"Sheet could not be rendered"}]""";
        var ex = await Assert.ThrowsAnyAsync<McpException>(() => Reader().ReadRowsAsync(TextResult(text), "get-view-data", default));
        Assert.Contains("Sheet could not be rendered", ex.Message);
    }

    [Fact]
    public async Task ViewDataResourceLinkIsDownloaded()
    {
        var result = new JsonObject
        {
            ["isError"] = false,
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "resource_link",
                    ["uri"] = "https://s3.example.com/signed-url",
                    ["name"] = "view-data.csv",
                    ["mimeType"] = "text/csv",
                    ["description"] = "View data (CSV) stored in S3. This is a short-lived presigned URL.",
                },
            },
        };
        var handler = new CsvHandler("\uFEFFRegion,Sales\r\nWest,100\r\n");
        var rows = await Reader(handler).ReadRowsAsync(result, "get-view-data", default);
        Assert.Equal("https://s3.example.com/signed-url", handler.LastUri);
        Assert.Null(handler.LastAuthorization);
        var row = Assert.Single(rows);
        Assert.Equal("West", row["Region"]!.GetValue<string>()); // BOM 已去掉，欄名正確
        Assert.Equal(100L, row["Sales"]!.GetValue<long>());
    }

    [Fact]
    public async Task ExpiredLinkGivesClearError()
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray { new JsonObject { ["type"] = "resource_link", ["uri"] = "https://s3.example.com/x", ["mimeType"] = "text/csv" } },
        };
        var ex = await Assert.ThrowsAnyAsync<McpException>(() =>
            Reader(new CsvHandler("", HttpStatusCode.Forbidden)).ReadRowsAsync(result, "get-view-data", default));
        Assert.Contains("過期", ex.Message);
    }

    [Fact]
    public async Task EmbeddedResourceText()
    {
        var result = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "resource", ["resource"] = new JsonObject { ["uri"] = "file:///x.csv", ["mimeType"] = "text/csv", ["text"] = "a,b\n1,2" } },
                new JsonObject
                {
                    ["type"] = "resource",
                    ["resource"] = new JsonObject { ["uri"] = "file:///y.csv", ["mimeType"] = "text/csv", ["blob"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("a,b\n3,4")) },
                },
            },
        };
        var rows = await Reader().ReadRowsAsync(result, "x", default);
        Assert.Equal("1,3", string.Join(",", rows.Select(r => r["a"]!.ToString())));
    }

    [Theory]
    [InlineData("https://s3.amazonaws.com/a.csv", true)]
    [InlineData("http://127.0.0.1:9000/a.csv", true)]
    [InlineData("http://s3.example.com/a.csv", false)]
    [InlineData("file:///etc/passwd", false)]
    public void OnlyHttpsOrLocalhostDownloads(string url, bool allowed) =>
        Assert.Equal(allowed, McpResultReader.IsAllowed(new Uri(url)));

    [Fact]
    public async Task ImageLinksAreIgnored()
    {
        // 例如 get-view-image 的圖片連結：不是資料，不下載
        var result = new JsonObject
        {
            ["content"] = new JsonArray { new JsonObject { ["type"] = "resource_link", ["uri"] = "https://s3.example.com/v.png", ["mimeType"] = "image/png" } },
        };
        var handler = new CsvHandler("x");
        await Reader(handler).ReadRowsAsync(result, "get-view-image", default);
        Assert.Null(handler.LastUri);
    }

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CsvHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? LastUri { get; private set; }
        public string? LastAuthorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUri = request.RequestUri!.ToString();
            LastAuthorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) { Headers = { { "Content-Type", "text/csv" } } },
            });
        }
    }
}
