using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Ai;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Sources;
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

    private static ReportSpec ReportWith(string source) => new()
    {
        Id = "r", Title = "r",
        Datasets = [new DatasetSpec { Name = "orders", Source = source, Tool = "get_orders" }],
    };

    [Fact]
    public void CopilotAlwaysStaysInTheReportDatasets()
    {
        var report = ReportWith("erp");
        var focus = new AskFocus(Visuals: [new FocusVisual("v1", "各區營收", "bar", "SELECT 1")]);
        // Ask 模式：只能用報表的資料集
        Assert.Same(report, AskService.ReportScope(new AskRequest("q", Report: report, AllowEdit: false)));
        // Agent 模式聚焦在某張圖：也只能用報表的資料集
        Assert.Same(report, AskService.ReportScope(new AskRequest("q", Report: report, Focus: focus, AllowEdit: true)));
        // Agent 模式一般提問：一樣只用報表的資料集
        Assert.Same(report, AskService.ReportScope(new AskRequest("q", Report: report, AllowEdit: true)));
        // 報表還沒有資料集：沒有範圍 → AskAsync 直接請使用者先加入資料集（不查任何資料、不呼叫 AI）
        Assert.Null(AskService.ReportScope(new AskRequest("q", Report: new ReportSpec { Id = "e", Title = "e" })));
        Assert.Null(AskService.ReportScope(new AskRequest("q")));
        var none = AskService.NoDatasets();
        Assert.Equal(AskService.NoDatasetsAnswer, none.Answer);
        Assert.Empty(none.Steps);
        Assert.Null(none.EditInstruction);
    }

    [Fact]
    public void CatalogOnlyHasTheReportDatasets()
    {
        var catalog = new Catalog(
        [
            new SourceCatalog("erp", "ERP", DataSourceKind.OpenApi, [new CatalogDataset("erp", "orders", "訂單", null, "get_orders", new(), null, [], [])]),
            new SourceCatalog(BuiltInSources.Sales, "範例", DataSourceKind.Mock, [new CatalogDataset(BuiltInSources.Sales, "sales_order", "範例訂單", null, "get_sales_order", new(), null, [], [])]),
        ], [], null);
        // 報表只用 ERP：範例資料不會出現在目錄
        Assert.Equal(["erp"], AskService.OnlyReportDatasets(catalog, ReportWith("erp")).Sources.Select(s => s.SourceId));
    }
}
