using System.Text.Json.Nodes;
using FusionBI.Domain.Reports;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class VisualComponentTests
{
    private static ReportSpec Spec(WidgetSpec w) => new()
    {
        Id = "t", Title = "t",
        Datasets = [new DatasetSpec { Name = "d", Source = "s", Tool = "x" }],
        Pages = [new ReportPage { Id = "p1", Name = "p", Widgets = [w] }],
    };

    private static WidgetSpec Heatmap(JsonObject? options = null, Dictionary<string, string>? roles = null) => new()
    {
        Id = "h1", Type = WidgetType.Heatmap, Title = "熱力圖",
        Sql = "SELECT region, month, SUM(amount) AS sales FROM d GROUP BY 1, 2",
        Roles = roles ?? new() { ["row"] = "region", ["column"] = "month", ["value"] = "sales" },
        Options = options,
    };

    [Fact]
    public void RegistryHasHeatmapAndGantt()
    {
        Assert.NotNull(VisualComponents.Find(WidgetType.Heatmap));
        Assert.NotNull(VisualComponents.Find(WidgetType.Gantt));
        Assert.Null(VisualComponents.Find(WidgetType.Bar));
        Assert.Equal("gantt", VisualComponents.Gantt.Key);
        // 每個設定的預設值都要符合自己的規則
        foreach (var c in VisualComponents.All)
            foreach (var o in c.Options.Where(o => o.Default is not null))
            {
                var errors = new List<string>();
                VisualComponents.Validate(c, new WidgetSpec { Type = c.Type, Options = new JsonObject { [o.Name] = o.Default!.DeepClone() } }, "x", errors, forExecution: true);
                Assert.Empty(errors);
            }
    }

    [Fact]
    public void ValidHeatmapPasses() =>
        Assert.Empty(SpecValidator.Validate(Spec(Heatmap(new JsonObject { ["scale"] = "diverging", ["midpoint"] = 0, ["highColor"] = "#1AAB40", ["showValues"] = false }))));

    [Fact]
    public void HeatmapNeedsNoXOrY() => Assert.Null(Heatmap().X);

    [Fact]
    public void RejectsMissingRequiredRole()
    {
        var errors = SpecValidator.Validate(Spec(Heatmap(roles: new() { ["row"] = "region", ["value"] = "sales" })));
        Assert.Contains(errors, e => e.Contains("roles.column"));
        // 草稿執行時先不擋（前端會自動挑欄位）
        Assert.Empty(SpecValidator.Validate(Spec(Heatmap(roles: new() { ["row"] = "region" })), forExecution: true));
    }

    [Fact]
    public void RejectsUnknownRoleAndBadOptions()
    {
        var w = Heatmap(new JsonObject { ["scale"] = "rainbow", ["cellGap"] = 99, ["lowColor"] = "red", ["showValues"] = "yes", ["bogus"] = 1 });
        w.Roles!["size"] = "x";
        var errors = SpecValidator.Validate(Spec(w));
        Assert.Contains(errors, e => e.Contains("「size」"));
        Assert.Contains(errors, e => e.Contains("scale") && e.Contains("sequential"));
        Assert.Contains(errors, e => e.Contains("cellGap"));
        Assert.Contains(errors, e => e.Contains("lowColor"));
        Assert.Contains(errors, e => e.Contains("showValues"));
        Assert.Contains(errors, e => e.Contains("「bogus」"));
    }

    [Fact]
    public void GanttNeedsTaskAndStartOnly()
    {
        var w = new WidgetSpec
        {
            Id = "g1", Type = WidgetType.Gantt, Title = "時程", Sql = "SELECT * FROM d",
            Roles = new() { ["task"] = "name", ["start"] = "start_date" },
            Options = new JsonObject { ["timeUnit"] = "week", ["colorBy"] = "status" },
        };
        Assert.Empty(SpecValidator.Validate(Spec(w)));
        w.Roles.Remove("start");
        Assert.Contains(SpecValidator.Validate(Spec(w)), e => e.Contains("roles.start"));
    }

    [Fact]
    public void MissingColumnsAreReported()
    {
        var w = Heatmap();
        Assert.Null(VisualComponents.MissingColumns(VisualComponents.Heatmap, w, ["region", "month", "sales"]));
        var msg = VisualComponents.MissingColumns(VisualComponents.Heatmap, w, ["region", "月份", "sales"]);
        Assert.NotNull(msg);
        Assert.Contains("column → month", msg);
        Assert.Contains("月份", msg);
    }

    [Fact]
    public void RolesAndOptionsRoundTripThroughJson()
    {
        var spec = Spec(Heatmap(new JsonObject { ["scale"] = "diverging" }));
        var json = FusionBI.Application.Common.FusionJson.Serialize(spec);
        Assert.Contains("\"type\":\"heatmap\"", json);
        Assert.Contains("\"roles\":{\"row\":\"region\"", json);
        var w = FusionBI.Application.Common.FusionJson.Deserialize<ReportSpec>(json)!.Pages[0].Widgets[0];
        Assert.Equal(WidgetType.Heatmap, w.Type);
        Assert.Equal("month", w.Roles!["column"]);
        Assert.Equal("diverging", w.Options!["scale"]!.GetValue<string>());
    }

    [Fact]
    public void AiSchemaDescribesComponents()
    {
        var help = FusionBI.Application.Ai.SpecSchema.ComponentHelp();
        Assert.Contains("type = heatmap", help);
        Assert.Contains("type = gantt", help);
        Assert.Contains("scale (sequential|diverging", help);
        Assert.Contains("start（必填）", help);
        var widget = FusionBI.Application.Ai.SpecSchema.Widget();
        Assert.NotNull(widget["properties"]!["roles"]);
        Assert.Contains("heatmap", FusionBI.Application.Ai.SpecSchema.VisualTypes);
    }

    [Fact]
    public void SampleReportIsValid()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "samples", "reports", "components-demo.json");
        if (!File.Exists(file)) return;
        var spec = FusionBI.Application.Common.FusionJson.Deserialize<ReportSpec>(File.ReadAllText(file))!;
        Assert.Empty(SpecValidator.Validate(spec));
        Assert.Contains(spec.AllWidgets, w => w.Type == WidgetType.Gantt);
    }
}

public sealed class SampleReportSeedingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fb-seed-" + Guid.NewGuid().ToString("N"));

    public SampleReportSeedingTests() => Directory.CreateDirectory(Path.Combine(_dir, "samples", "reports"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public async Task SeedsEachSampleOnce()
    {
        File.WriteAllText(Path.Combine(_dir, "samples", "reports", "demo.json"), "{\"id\":\"demo\",\"title\":\"範例\"}");
        var db = new SqlDocumentStorage(DatabaseConfigLoader.Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "Data Source=t.db", "test"), _dir));
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.NotNull(await db.GetAsync(DocKinds.Report, "demo", default));

        // 使用者刪掉範例後，重新啟動不會再加回來
        await db.DeleteAsync(DocKinds.Report, "demo", default);
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.Null(await db.GetAsync(DocKinds.Report, "demo", default));

        // 新版本多了新的範例：只加新的
        File.WriteAllText(Path.Combine(_dir, "samples", "reports", "demo2.json"), "{\"id\":\"demo2\",\"title\":\"範例2\"}");
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.NotNull(await db.GetAsync(DocKinds.Report, "demo2", default));
        Assert.Null(await db.GetAsync(DocKinds.Report, "demo", default));
    }

    [Fact]
    public async Task DoesNotOverwriteExistingReport()
    {
        File.WriteAllText(Path.Combine(_dir, "samples", "reports", "mine.json"), "{\"id\":\"mine\",\"title\":\"範例\"}");
        var db = new SqlDocumentStorage(DatabaseConfigLoader.Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "Data Source=t.db", "test"), _dir));
        await db.EnsureSchemaAsync(default);
        await db.PutAsync(DocKinds.Report, "mine", "{\"id\":\"mine\",\"title\":\"我改過的\"}", default);
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.Contains("我改過的", (await db.GetAsync(DocKinds.Report, "mine", default))!.Content);
    }
}

public class HtmlAssistTests
{
    [Fact]
    public void CheckFindsUnknownFieldsAndScripts()
    {
        var rows = new List<System.Text.Json.Nodes.JsonObject> { new() { ["region"] = "北區", ["sales"] = 100 } };
        Assert.Empty(FusionBI.Application.Ai.HtmlAssistService.Check("<div class=\"card\">{{region}} {{sales | int}}</div>", rows));
        Assert.Contains(FusionBI.Application.Ai.HtmlAssistService.Check("<div>{{營收}}</div>", rows), p => p.Contains("營收"));
        Assert.Contains(FusionBI.Application.Ai.HtmlAssistService.Check("<div onclick=\"x()\">a</div><script>1</script>", rows), p => p.Contains("script"));
        Assert.NotEmpty(FusionBI.Application.Ai.HtmlAssistService.Check("  ", rows));
    }
}

public class AuthoringHtmlCheckTests
{
    [Fact]
    public void FindsBadHtmlTemplatesInGeneratedSpec()
    {
        var spec = new ReportSpec
        {
            Id = "t", Title = "t",
            Pages = [new ReportPage { Id = "p", Name = "p", Widgets =
            [
                new WidgetSpec { Id = "ok", Type = WidgetType.Html, Sql = "SELECT 1", Html = "<b>{{region}}</b>" },
                new WidgetSpec { Id = "bad", Type = WidgetType.Html, Sql = "SELECT 1", Html = "<b>{{營收}}</b>" },
                new WidgetSpec { Id = "broken", Type = WidgetType.Html, Sql = "SELECT x", Html = "<b>{{營收}}</b>" },
            ] }],
        };
        var rows = new List<System.Text.Json.Nodes.JsonObject> { new() { ["region"] = "北區" } };
        var visuals = new List<FusionBI.Application.Reports.VisualResult>
        {
            new("ok", [new("region", "string")], rows, false, null),
            new("bad", [new("region", "string")], rows, false, null),
            new("broken", [], [], false, "SQL 錯誤"),
        };
        var problems = FusionBI.Application.Ai.ReportAuthoringService.HtmlTemplateProblems(spec, visuals).ToList();
        Assert.Single(problems);
        Assert.Contains("「bad」", problems[0]);
        Assert.Contains("營收", problems[0]);
        Assert.Contains("{{欄位}}", problems[0]);
    }
}

public class SlicerStyleTests
{
    private static ReportSpec Spec(SlicerStyle style) => new()
    {
        Id = "t", Title = "t",
        Datasets = [new DatasetSpec { Name = "d", Source = "s", Tool = "x" }],
        Pages = [new ReportPage { Id = "p", Name = "p", Widgets = [new WidgetSpec { Id = "s1", Type = WidgetType.Slicer, Field = "d.region", SlicerStyle = style }] }],
    };

    [Fact]
    public void AcceptsKnownLayoutsAndSorts()
    {
        Assert.Empty(SpecValidator.Validate(Spec(new SlicerStyle { Layout = "horizontal", Sort = "desc", Single = true })));
        Assert.Empty(SpecValidator.Validate(Spec(new SlicerStyle { Layout = "dropdown" })));
    }

    [Fact]
    public void RejectsUnknownValues()
    {
        var errors = SpecValidator.Validate(Spec(new SlicerStyle { Layout = "grid", Sort = "random" }));
        Assert.Contains(errors, e => e.Contains("排列方式"));
        Assert.Contains(errors, e => e.Contains("排序"));
    }
}
