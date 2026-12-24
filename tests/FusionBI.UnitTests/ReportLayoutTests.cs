using FusionBI.Application.Ai;
using FusionBI.Domain.Reports;
using Xunit;

namespace FusionBI.UnitTests;

public class ReportLayoutTests
{
    private static WidgetSpec W(string id, WidgetType type, int width, int height) => new() { Id = id, Type = type, Title = id, Sql = "SELECT 1", Width = width, Height = height };

    [Fact]
    public void EveryBuiltInLayoutIsTidy()
    {
        Assert.True(ReportLayouts.All.Count >= 5);
        Assert.Equal(ReportLayouts.All.Count, ReportLayouts.All.Select(l => l.Id).Distinct().Count());
        foreach (var layout in ReportLayouts.All)
        {
            var page = new ReportPage { Id = "p", Name = "p", Widgets = layout.Slots.Select((s, i) => W("v" + i, s.Type, s.Width, s.Height)).ToList() };
            Assert.True(LayoutTidy.IsTidy(page)); // 每一列要排滿 12 欄、同列等高
            Assert.NotNull(layout.Theme);
            var errors = SpecValidator.Validate(new ReportSpec { Id = "x", Title = "x", Theme = layout.Theme, Pages = [new ReportPage { Id = "p", Name = "p" }] }, new HashSet<string>());
            Assert.Empty(errors.Where(e => e.Contains("主題") || e.Contains("顏色") || e.Contains("色")));
        }
    }

    [Fact]
    public void TidyFillsRowsAndEqualizesHeights()
    {
        var page = new ReportPage
        {
            Id = "p", Name = "p",
            Widgets = [W("a", WidgetType.Kpi, 3, 2), W("b", WidgetType.Kpi, 3, 2), W("c", WidgetType.Kpi, 3, 2), // 9 欄
                       W("d", WidgetType.Line, 8, 4), W("e", WidgetType.Pie, 4, 5),                              // 高度不一
                       W("f", WidgetType.Table, 6, 5)],                                                         // 半列
        };
        LayoutTidy.Apply(page);
        Assert.Equal([4, 4, 4], page.Widgets.Take(3).Select(w => w.Width).ToArray());
        Assert.Equal([5, 5], page.Widgets.Skip(3).Take(2).Select(w => w.Height).ToArray());
        Assert.Equal(12, page.Widgets[5].Width);
        Assert.True(LayoutTidy.IsTidy(page));
    }

    [Fact]
    public void ApplyLayoutSetsSizesOrExplainsMismatch()
    {
        var layout = ReportLayouts.Find("brief")!;
        var ok = new ReportPage
        {
            Id = "p", Name = "摘要",
            Widgets = layout.Slots.Select((s, i) => W("v" + i, s.Type == WidgetType.Area ? WidgetType.Line : s.Type, 6, 3)).ToList(), // area → line 可互換
        };
        Assert.Null(ReportLayouts.Apply(layout, ok));
        Assert.Equal(layout.Slots.Select(s => s.Width).ToArray(), ok.Widgets.Select(w => w.Width).ToArray());

        var wrongCount = new ReportPage { Id = "p", Name = "摘要", Widgets = [W("a", WidgetType.Kpi, 3, 2)] };
        Assert.Contains("10 個", ReportLayouts.Apply(layout, wrongCount));

        var wrongType = new ReportPage { Id = "p", Name = "摘要", Widgets = layout.Slots.Select((s, i) => W("v" + i, i == 1 ? WidgetType.Table : s.Type, 6, 3)).ToList() };
        Assert.Contains("第 2 個位置應該是 kpi", ReportLayouts.Apply(layout, wrongType));
    }

    [Fact]
    public void TargetPageKeepsOtherPagesUntouched()
    {
        var baseSpec = new ReportSpec
        {
            Id = "r", Title = "r",
            Pages =
            [
                new ReportPage { Id = "p1", Name = "總覽", Widgets = [W("a", WidgetType.Kpi, 5, 2)] }, // 使用者手動排的（沒排滿）
                new ReportPage { Id = "p2", Name = "第 2 頁" },
            ],
        };
        // AI 也動了第一頁、還把新頁的 id 改掉了
        var spec = new ReportSpec
        {
            Id = "r", Title = "r",
            Pages =
            [
                new ReportPage { Id = "p1", Name = "被改掉", Widgets = [W("x", WidgetType.Bar, 12, 4)] },
                new ReportPage { Id = "region", Name = "區域分析", Widgets = [W("b", WidgetType.Bar, 6, 4), W("c", WidgetType.Hbar, 4, 3)] },
            ],
        };
        var problems = ReportAuthoringService.Arrange(spec, baseSpec, null, baseSpec.Pages[1]);
        Assert.Empty(problems);
        Assert.Equal(["p1", "p2"], spec.Pages.Select(p => p.Id).ToArray());
        Assert.Equal("總覽", spec.Pages[0].Name);
        Assert.Equal(5, spec.Pages[0].Widgets[0].Width);       // 其他頁不重排
        Assert.Equal("區域分析", spec.Pages[1].Name);
        Assert.Equal([7, 5], spec.Pages[1].Widgets.Select(w => w.Width).ToArray()); // 新頁整理過（6:4 依比例放寬成 7:5）
    }

    [Fact]
    public void NewReportWithLayoutGetsThemeAndSizes()
    {
        var layout = ReportLayouts.Find("ranking")!;
        var spec = new ReportSpec
        {
            Id = "r", Title = "r",
            Pages = [new ReportPage { Id = "p1", Name = "排行", Widgets = layout.Slots.Select((s, i) => W("v" + i, s.Type, 3, 3)).ToList() }],
        };
        Assert.Empty(ReportAuthoringService.Arrange(spec, null, layout, null));
        Assert.Equal(layout.Theme!.Accent, spec.Theme!.Accent);
        Assert.True(LayoutTidy.IsTidy(spec.Pages[0]));
        Assert.Equal(7, spec.Pages[0].Widgets[4].Width);
    }

    [Fact]
    public void LayoutMismatchIsReportedButPageStillTidied()
    {
        var layout = ReportLayouts.Find("executive")!;
        var spec = new ReportSpec { Id = "r", Title = "r", Pages = [new ReportPage { Id = "p1", Name = "總覽", Widgets = [W("a", WidgetType.Kpi, 3, 2), W("b", WidgetType.Bar, 4, 4)] }] };
        var problems = ReportAuthoringService.Arrange(spec, null, layout, null);
        Assert.Single(problems);
        Assert.True(LayoutTidy.IsTidy(spec.Pages[0]));
    }

    [Fact]
    public void EditsOnlyTidyChangedPages()
    {
        var baseSpec = new ReportSpec { Id = "r", Title = "r", Pages = [new ReportPage { Id = "p1", Name = "a", Widgets = [W("a", WidgetType.Kpi, 5, 2)] }, new ReportPage { Id = "p2", Name = "b", Widgets = [W("b", WidgetType.Bar, 6, 4)] }] };
        var spec = FusionBI.Application.Common.FusionJson.Clone(baseSpec);
        spec.Pages[1].Widgets.Add(W("c", WidgetType.Line, 4, 3));
        ReportAuthoringService.Arrange(spec, baseSpec, null, null);
        Assert.Equal(5, spec.Pages[0].Widgets[0].Width);
        Assert.Equal([7, 5], spec.Pages[1].Widgets.Select(w => w.Width).ToArray());
        Assert.Equal([4, 4], spec.Pages[1].Widgets.Select(w => w.Height).ToArray());
    }

    [Fact]
    public void DesignGuideFallsBackToDefault()
    {
        Assert.Equal(DesignGuide.Default, DesignGuide.Resolve(null));
        Assert.Equal(DesignGuide.Default, DesignGuide.Resolve("  "));
        Assert.Equal("公司規範", DesignGuide.Resolve(" 公司規範 "));
    }

    [Fact]
    public void BriefIsValidated()
    {
        var spec = new ReportSpec { Id = "r", Title = "r", Pages = [new ReportPage { Id = "p", Name = "p" }], Brief = new ReportBrief { LayoutId = "nope" } };
        Assert.Contains(SpecValidator.Validate(spec, new HashSet<string>()), e => e.Contains("版面風格"));
        spec.Brief = new ReportBrief { Audience = "主管", LayoutId = "executive" };
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string>()).Where(e => e.Contains("版面風格") || e.Contains("需求")));
    }

    [Fact]
    public void PolishPromptDescribesTrialRun()
    {
        var spec = new ReportSpec
        {
            Id = "r", Title = "r",
            Pages = [new ReportPage { Id = "p1", Name = "總覽", Widgets = [new WidgetSpec { Id = "head", Type = WidgetType.Text, Text = "營運總覽" }, W("k1", WidgetType.Kpi, 3, 2)] }],
        };
        var rows = new List<System.Text.Json.Nodes.JsonObject> { new() { ["月份"] = "01月", ["營收"] = 10 }, new() { ["月份"] = "02月", ["營收"] = 12 } };
        var run = new FusionBI.Application.Reports.RunResult(DateTimeOffset.Now, new Dictionary<string, System.Text.Json.Nodes.JsonNode?>(), [], [],
            [new FusionBI.Application.Reports.VisualResult("k1", [new FusionBI.Application.Abstractions.ColumnInfo("月份", "string"), new FusionBI.Application.Abstractions.ColumnInfo("營收", "number")], rows, false, null)], []);
        var prompt = ReportAuthoringService.PolishPrompt(spec, run, fixedLayout: true);
        Assert.Contains("美化檢查", prompt);
        Assert.Contains("k1（kpi「k1」）：2 列", prompt);
        Assert.Contains("月份:string", prompt);
        Assert.Contains("「營運總覽」", prompt);
        Assert.Contains("theme 沿用", prompt);
        Assert.DoesNotContain("theme 沿用", ReportAuthoringService.PolishPrompt(spec, run, fixedLayout: false));
    }

    [Fact]
    public void ReferenceImagesKeepTheirColorsAndRespectChosenLayout()
    {
        var spec = new ReportSpec { Id = "r", Title = "r", Pages = [new ReportPage { Id = "p1", Name = "總覽", Widgets = [W("k1", WidgetType.Kpi, 3, 2)] }] };
        var plain = ReportAuthoringService.PolishPrompt(spec, null, fixedLayout: false);
        Assert.Contains("淺色柔和背景", plain);
        Assert.DoesNotContain("{{THEME}}", plain);
        var styled = ReportAuthoringService.PolishPrompt(spec, null, fixedLayout: false, fromImages: true);
        Assert.Contains("沿用參考圖片的配色", styled);
        Assert.DoesNotContain("淺色柔和背景", styled);

        var img = new[] { new FusionBI.Application.Abstractions.LlmImage("image/png", "AAAA") };
        Assert.Contains("版面依指定的版面風格", ReportAuthoringService.ImageNote(img, hasLayout: true));
        Assert.Contains("依圖片的版面", ReportAuthoringService.ImageNote(img, hasLayout: false));
        Assert.Equal("", ReportAuthoringService.ImageNote([], hasLayout: false));

        Assert.Contains("不要改變版面", BriefService.ImageNote(2, hasLayout: true));
        Assert.Contains("由上到下每一列放什麼", BriefService.ImageNote(2, hasLayout: false));
        Assert.Contains("參考圖片樣式", BriefService.ImageNote(1, hasLayout: false));
    }

    [Fact]
    public void TargetPageRecoversWidgetsPutOnOtherPages()
    {
        var baseSpec = new ReportSpec
        {
            Id = "r", Title = "r",
            Pages =
            [
                new ReportPage { Id = "p1", Name = "總覽", Widgets = [W("v1", WidgetType.Kpi, 3, 2)] },
                new ReportPage { Id = "p2", Name = "區域", Widgets = [W("v2", WidgetType.Bar, 12, 4)] },
                new ReportPage { Id = "p3", Name = "第 3 頁" },
            ],
        };
        // AI 把新內容接在第 1 頁後面（還和第 2 頁的 id 撞名），第 3 頁留空
        var spec = FusionBI.Application.Common.FusionJson.Clone(baseSpec);
        spec.Pages[0].Widgets.AddRange([W("v2", WidgetType.Line, 8, 4), W("n2", WidgetType.Donut, 4, 4)]);
        var problems = ReportAuthoringService.Arrange(spec, baseSpec, null, baseSpec.Pages[2]);
        Assert.Empty(problems);
        Assert.Single(spec.Pages[0].Widgets);                     // 第 1 頁還原
        Assert.Equal(["v2_2", "n2"], spec.Pages[2].Widgets.Select(w => w.Id).ToArray());
        Assert.Equal("第 3 頁", spec.Pages[2].Name);

        // AI 什麼都沒做：要它重來
        var empty = FusionBI.Application.Common.FusionJson.Clone(baseSpec);
        Assert.Contains(ReportAuthoringService.Arrange(empty, baseSpec, null, baseSpec.Pages[2]), p => p.Contains("id = p3"));
    }

    [Fact]
    public void TableStyleIsValidatedAndCheckedAgainstQueryColumns()
    {
        TableStyle Style(params TableColumnStyle[] cols) => new() { Merge = ["BU"], Columns = [.. cols] };
        ReportSpec Spec(TableStyle ts) => new()
        {
            Id = "r", Title = "r",
            Datasets = [new DatasetSpec { Name = "inv", Source = "wh", Tool = "t" }],
            Pages = [new ReportPage { Id = "p1", Name = "p", Widgets = [new WidgetSpec { Id = "t1", Type = WidgetType.Table, Title = "t", Sql = "SELECT * FROM inv", TableStyle = ts }] }],
        };
        var ok = Style(new() { Name = "增減", Display = "diverging" }, new() { Name = "燈號", Display = "status", Target = "目標" }, new() { Name = "目標", Hidden = true });
        Assert.Empty(SpecValidator.Validate(Spec(ok)));

        var bad = SpecValidator.Validate(Spec(Style(new() { Name = "x", Display = "sparkle" }, new() { Name = "y", Target = "z" }, new() { Name = "" }))).ToList();
        Assert.Contains(bad, e => e.Contains("顯示方式只能是"));
        Assert.Contains(bad, e => e.Contains("只有 display = status 才能設定 target"));
        Assert.Contains(bad, e => e.Contains("沒有填欄位名稱"));

        // 樣式提到的欄位要在查詢結果裡
        var cols = new[] { "BU", "類別", "增減", "燈號" }.Select(n => new FusionBI.Application.Abstractions.ColumnInfo(n, "string")).ToList();
        var result = new FusionBI.Application.Reports.VisualResult("t1", cols, [], false, null);
        var problems = ReportAuthoringService.TableStyleProblems(Spec(ok), [result]).ToList();
        Assert.Single(problems);
        Assert.Contains("目標", problems[0]);

        var both = new TableStyle { Merge = ["BU"], Transpose = true };
        Assert.Contains(ReportAuthoringService.TableStyleProblems(Spec(both), [result]), e => e.Contains("不能同時合併"));
    }

    [Fact]
    public void OperationsLayoutUsesClassicLookAndExplainsTableStyles()
    {
        var layout = ReportLayouts.Find("operations");
        Assert.NotNull(layout);
        Assert.Equal("classic", layout!.Theme?.Look);
        Assert.Equal(0, layout.Theme?.Radius);
        Assert.Contains("tableStyle", layout.Notes);
        Assert.Equal(4, layout.Slots.Count(s => s.Type == WidgetType.Table));
    }
}
