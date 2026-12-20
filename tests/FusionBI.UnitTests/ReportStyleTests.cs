using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Settings;
using FusionBI.Infrastructure.Llm;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FusionBI.UnitTests;

/// <summary>參考圖片（送給 AI 的圖片）與報表主題。</summary>
public class ReportStyleTests
{
    // 1x1 透明 PNG
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    [Fact]
    public void ParsesDataUrls()
    {
        var images = LlmImage.Parse(["data:image/png;base64," + Png, "data:IMAGE/JPEG;base64," + Png]);
        Assert.Equal(2, images.Count);
        Assert.Equal("image/png", images[0].MediaType);
        Assert.Equal("image/jpeg", images[1].MediaType);
        Assert.Equal("data:image/png;base64," + Png, images[0].DataUrl);
        Assert.Empty(LlmImage.Parse(null));
    }

    [Theory]
    [InlineData("https://example.com/a.png")]
    [InlineData("data:text/html;base64,PGgxPg==")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz4=")]
    [InlineData("data:image/png,notbase64")]
    [InlineData("data:image/png;base64,***")]
    public void RejectsBadImages(string url) =>
        Assert.ThrowsAny<ArgumentException>(() => LlmImage.Parse([url]));

    [Fact]
    public void RejectsTooManyImages() =>
        Assert.ThrowsAny<ArgumentException>(() => LlmImage.Parse(Enumerable.Repeat("data:image/png;base64," + Png, 5).ToList()));

    [Fact]
    public void AnthropicPutsImagesBeforeText()
    {
        var img = new LlmImage("image/png", Png);
        var json = AnthropicClient.BuildMessages([LlmMessage.User("照這張圖", [img])]);
        var content = json[0]!["content"]!.AsArray();
        Assert.Equal("image", content[0]!["type"]!.GetValue<string>());
        Assert.Equal("base64", content[0]!["source"]!["type"]!.GetValue<string>());
        Assert.Equal("image/png", content[0]!["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(Png, content[0]!["source"]!["data"]!.GetValue<string>());
        Assert.Equal("照這張圖", content[1]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenAiSendsImageParts()
    {
        var handler = new CaptureHandler();
        var client = new OpenAiChatClient(new HttpClient(handler), new LlmSettings(), "https://x/openai/v1/chat/completions", "gpt-test",
            (_, _) => Task.CompletedTask, "test", "test", NullLogger<OpenAiChatClient>.Instance);
        await client.CompleteAsync(new LlmRequest("sys",
            [LlmMessage.User("沒有圖"), LlmMessage.Assistant("好"), LlmMessage.User("照這張圖", [new LlmImage("image/jpeg", Png)])], []), default);

        var messages = JsonNode.Parse(handler.Body!)!["messages"]!.AsArray();
        Assert.Equal("沒有圖", messages[1]!["content"]!.GetValue<string>()); // 沒附圖時維持純文字
        var parts = messages[3]!["content"]!.AsArray();
        Assert.Equal("text", parts[0]!["type"]!.GetValue<string>());
        Assert.Equal("image_url", parts[1]!["type"]!.GetValue<string>());
        Assert.Equal("data:image/jpeg;base64," + Png, parts[1]!["image_url"]!["url"]!.GetValue<string>());
    }

    [Fact]
    public void ValidatesThemeColors()
    {
        var spec = new ReportSpec
        {
            Id = "t", Title = "t",
            Datasets = [new DatasetSpec { Name = "d", Source = "s", Tool = "x" }],
            Pages = [new ReportPage { Id = "p1", Name = "p" }],
            Theme = new ReportTheme { Background = "#112233", Palette = ["#fff", "#11223344"], Radius = 8 },
        };
        Assert.False(SpecValidator.Validate(spec).Any(e => e.Contains("主題")));

        spec.Theme = new ReportTheme { Background = "red", Text = "#12345", Card = "#fff;}body{x:1", Palette = ["url(x)"], Radius = 40 };
        var errors = SpecValidator.Validate(spec).Where(e => e.Contains("主題")).ToList();
        Assert.Equal(5, errors.Count);
    }

    [Fact]
    public void HtmlBlockGetsThemeVariablesButNoInjection()
    {
        Assert.Equal("", HtmlTemplate.ThemeCss(null));
        Assert.Equal("", HtmlTemplate.ThemeCss(new ReportTheme()));

        var css = HtmlTemplate.ThemeCss(new ReportTheme { Accent = "#E8590C", Text = "#3D2B1F", Palette = ["#111111", "#222222"], Radius = 12 });
        Assert.Contains("--fb-accent:#E8590C", css);
        Assert.Contains("--fb-c2:#222222", css);
        Assert.Contains("--fb-radius:12px", css);
        Assert.Contains("body{color:var(--fb-text)}", css);

        // 沒通過驗證的值不會出現在 CSS（直接執行未存檔的規格時也安全）
        var evil = HtmlTemplate.ThemeCss(new ReportTheme { Accent = "red}</style><script>x</script>", Card = "#fff", Palette = ["expression(x)"] });
        Assert.DoesNotContain("script", evil);
        Assert.DoesNotContain("expression", evil);
        Assert.Contains("--fb-card:#fff", evil);

        var doc = HtmlTemplate.Document("<p>hi</p>", new ReportTheme { Accent = "#123456" });
        Assert.Contains("--fb-accent:#123456", doc);
        Assert.Contains("default-src 'none'", doc);
    }

    [Fact]
    public void ThemeRoundTripsThroughJson()
    {
        var spec = new ReportSpec { Id = "t", Title = "t", Theme = new ReportTheme { Palette = ["#111111"], Accent = "#222222", Radius = 4 } };
        var back = FusionBI.Application.Common.FusionJson.Deserialize<ReportSpec>(FusionBI.Application.Common.FusionJson.Serialize(spec))!;
        Assert.Equal("#222222", back.Theme!.Accent);
        Assert.Equal(4, back.Theme.Radius);
        Assert.Equal("#111111", Assert.Single(back.Theme.Palette!));
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}]}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}

/// <summary>使用者要求 HTML 時的檢查，以及新增的 HTML 範本功能。</summary>
public class HtmlRequestTests
{
    private static ReportSpec Spec(params WidgetSpec[] widgets) => new()
    {
        Id = "t", Title = "t",
        Pages = [new ReportPage { Id = "p1", Name = "p", Widgets = [.. widgets] }],
    };

    [Theory]
    [InlineData("用 html 幫我做各區排行", true)]
    [InlineData("請用HTML區塊呈現", true)]
    [InlineData("做成網頁版面", true)]
    [InlineData("幫我做各區銷售長條圖", false)]
    public void DetectsHtmlIntent(string prompt, bool expected) =>
        Assert.Equal(expected, FusionBI.Application.Ai.ReportAuthoringService.WantsHtml(prompt));

    [Fact]
    public void FlagsSpecWithoutHtml()
    {
        var bar = new WidgetSpec { Id = "b", Type = WidgetType.Bar, Sql = "SELECT 1" };
        var html = new WidgetSpec { Id = "h", Type = WidgetType.Html, Html = "<b>{{x}}</b>" };
        Assert.NotNull(FusionBI.Application.Ai.ReportAuthoringService.HtmlProblem(Spec(bar), null));
        Assert.Null(FusionBI.Application.Ai.ReportAuthoringService.HtmlProblem(Spec(bar, html), null));

        // 修改報表：HTML 區塊和原本一模一樣 → 要求修改
        var base1 = Spec(html);
        Assert.NotNull(FusionBI.Application.Ai.ReportAuthoringService.HtmlProblem(Spec(new WidgetSpec { Id = "h", Type = WidgetType.Html, Html = "<b>{{x}}</b>" }), base1));
        Assert.Null(FusionBI.Application.Ai.ReportAuthoringService.HtmlProblem(Spec(new WidgetSpec { Id = "h", Type = WidgetType.Html, Html = "<i>{{x}}</i>" }), base1));
    }

    [Fact]
    public void RatioFormatClampsForWidths()
    {
        var rows = new List<JsonObject> { new() { ["r"] = 0.734 }, new() { ["r"] = 1.4 }, new() { ["r"] = -0.2 } };
        var html = HtmlTemplate.Render("{{#each rows}}[{{r | ratio}}]{{/each}}", rows).Html;
        Assert.Equal("[73.4][100][0]", html);
    }

    [Fact]
    public void ColumnChartAndFieldComparison()
    {
        var rows = new List<JsonObject>
        {
            new() { ["name"] = "北區", ["now"] = 200, ["prev"] = 150 },
            new() { ["name"] = "南區", ["now"] = 100, ["prev"] = 120 },
        };
        var tpl = "<div class=\"cols\">{{#each rows}}<div class=\"col\"><div class=\"track\"><span style=\"height:{{pct now}}%\"></span></div><div class=\"l\">{{name}}</div>" +
                  "{{#if now >= prev}}▲{{else}}▼{{/if}}</div>{{/each}}</div>";
        var r = HtmlTemplate.Render(tpl, rows);
        Assert.Empty(r.Warnings);
        Assert.Contains("height:100%", r.Html);
        Assert.Contains("height:50%", r.Html);
        Assert.Contains("北區</div>▲", r.Html);
        Assert.Contains("南區</div>▼", r.Html);
        Assert.Contains(".cols .track>span", HtmlTemplate.BaseCss);
    }
}

/// <summary>文字區塊（type = text）。</summary>
public class TextWidgetTests
{
    private static ReportSpec Spec(WidgetSpec w) => new()
    {
        Id = "t", Title = "t",
        Datasets = [new DatasetSpec { Name = "d", Source = "s", Tool = "x" }],
        Pages = [new ReportPage { Id = "p1", Name = "p", Widgets = [w] }],
    };

    [Fact]
    public void TextNeedsNoSql()
    {
        var w = new WidgetSpec { Id = "t1", Type = WidgetType.Text, Title = "標題", Text = "第一季業績\n期間：{{start_date}}", TextStyle = new TextStyle { Size = 24, Bold = true, Align = "center", Background = "accent" } };
        Assert.Empty(SpecValidator.Validate(Spec(w)));
    }

    [Fact]
    public void RejectsBadTextStyle()
    {
        var w = new WidgetSpec { Id = "t1", Type = WidgetType.Text, Text = "x", TextStyle = new TextStyle { Size = 200, Align = "justify", VAlign = "baseline", Color = "red", Background = "url(x)" } };
        Assert.Equal(5, SpecValidator.Validate(Spec(w)).Count);
    }

    [Fact]
    public void TextRoundTripsThroughJson()
    {
        var spec = Spec(new WidgetSpec { Id = "t1", Type = WidgetType.Text, Text = "嗨", TextStyle = new TextStyle { Size = 18, Italic = true, VAlign = "top" } });
        var json = FusionBI.Application.Common.FusionJson.Serialize(spec);
        Assert.Contains("\"type\":\"text\"", json);
        var back = FusionBI.Application.Common.FusionJson.Deserialize<ReportSpec>(json)!;
        var w = back.Pages[0].Widgets[0];
        Assert.Equal(WidgetType.Text, w.Type);
        Assert.Equal("嗨", w.Text);
        Assert.Equal(18, w.TextStyle!.Size);
        Assert.Equal("top", w.TextStyle.VAlign);
    }
}
