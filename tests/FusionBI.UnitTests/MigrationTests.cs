using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Migrations;
using FusionBI.Domain.Reports;
using Xunit;

namespace FusionBI.UnitTests;

public class MigrationTests
{
    /// <summary>samples/tableau 的測試工作簿（由 generate.py 產生）。</summary>
    private static string Sample(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "samples", "tableau"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("找不到 samples/tableau"), "samples", "tableau", name);
    }

    private static TableauManifest Workbook()
    {
        using var f = File.OpenRead(Sample("銷售分析.twb"));
        return TableauWorkbookParser.Parse(f, "銷售分析.twb");
    }

    [Fact]
    public void Parser_reads_datasources_tables_relationships_and_fields()
    {
        var m = Workbook();
        Assert.Equal("銷售分析", m.WorkbookName);
        Assert.False(m.HasExtract);
        Assert.Equal(2, m.Datasources.Count);
        var sales = m.Datasources[0];
        Assert.Equal("銷售資料", sales.Caption);
        Assert.Equal("sqlserver", sales.ConnectionClass);
        Assert.Equal("SalesDW", sales.Database);
        Assert.Equal("customers,orders,products", string.Join(",", sales.Tables.Select(t => t.Id).Order()));
        Assert.Equal("dbo.orders", sales.Tables.First(t => t.Id == "orders").Table);
        // 新版關聯：orders → customers、orders → products
        Assert.Equal(2, sales.Joins.Count);
        Assert.Contains(sales.Joins, j => j.LeftTable == "orders" && j.RightTable == "customers" && j.LeftColumn == "customer_id" && j.RightColumn == "customer_id");
        // 重複的欄位名稱在工作簿裡加上表名
        Assert.Contains(sales.Tables.First(t => t.Id == "customers").Columns, c => c.Local == "customer_id (customers)" && c.Remote == "customer_id");
        Assert.Equal("類別", sales.Fields.First(f => f.Name == "category").Caption);
        Assert.Equal("企業", sales.Fields.First(f => f.Name == "segment").Aliases["Corporate"]);
        Assert.True(sales.Fields.First(f => f.Name == "shipping_cost").Hidden);
        Assert.Equal(16, sales.Calcs.Count);
        Assert.Single(sales.Filters);

        var target = m.Datasources[1];
        Assert.Contains("FROM dbo.sales_targets", Assert.Single(target.Tables).CustomSql);
    }

    [Fact]
    public void Parser_reads_parameters_sheets_dashboards_and_actions()
    {
        var m = Workbook();
        Assert.Equal(3, m.Parameters.Count);
        Assert.Equal("10", m.Parameters[0].Value);
        Assert.Equal("銷售額,利潤,數量", string.Join(",", m.Parameters[1].Members));
        Assert.Equal(14, m.Worksheets.Count);
        Assert.True(m.Worksheets.First(w => w.Name == "KPI 銷售額").Hidden);

        var bar = m.Worksheets.First(w => w.Name == "各類別銷售");
        Assert.Equal("Bar", bar.Mark);
        Assert.Equal("category", Assert.Single(bar.Rows).Field);
        Assert.Equal("sum", Assert.Single(bar.Cols).Derivation);
        Assert.True(Assert.Single(bar.Sorts).Descending);

        var top = m.Worksheets.First(w => w.Name == "前 N 名商品");
        var f = Assert.Single(top.Filters);
        Assert.Equal("top", f.Kind);
        Assert.Equal("[Parameters].[Parameter 1]", f.TopCount);
        Assert.Equal("SUM([sales])", f.TopBy);

        var trend = m.Worksheets.First(w => w.Name == "月銷售趨勢");
        Assert.Equal("tmn", trend.Cols[0].Derivation);
        Assert.Equal(2, trend.Rows.Count);

        Assert.Equal(4, m.Dashboards.Count);
        var overview = m.Dashboards[0];
        Assert.Equal(1200, overview.Width);
        Assert.Contains(overview.Zones, z => z.Type == "filter" && z.Param == "[federated.0k2m9x41a8d1xt1b3zq7c0].[none:region:nk]");
        Assert.Contains(overview.Zones, z => z.Type == "text" && z.Text == "銷售總覽");
        Assert.Null(m.Dashboards[1].Width);
        Assert.Contains(m.Dashboards[1].Zones, z => z.Name == "累計銷售與年增率" && z.Floating);
        Assert.True(m.Dashboards[3].IsStory);
        Assert.Equal(2, m.Dashboards[3].StoryPoints.Count);
        Assert.Equal("filter,highlight,url", string.Join(",", m.Actions.Select(a => a.Kind)));
    }

    [Fact]
    public void Packaged_workbook_is_read_without_touching_the_extract()
    {
        using var f = File.OpenRead(Sample("銷售分析.twbx"));
        var m = TableauWorkbookParser.Parse(f, "銷售分析.twbx");
        Assert.True(m.HasExtract);
        Assert.Equal(14, m.Worksheets.Count);
        Assert.Contains(m.Notes, n => n.Contains(".hyper"));
    }

    [Fact]
    public void Parser_rejects_dtd_other_files_and_broken_packages()
    {
        var xxe = "<?xml version='1.0'?><!DOCTYPE workbook [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><workbook>&x;</workbook>";
        Assert.Throws<TableauFormatException>(() => TableauWorkbookParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xxe)), "a.twb"));
        Assert.Throws<TableauFormatException>(() => TableauWorkbookParser.Parse(new MemoryStream([1, 2, 3]), "a.twbx"));
        Assert.Throws<TableauFormatException>(() => TableauWorkbookParser.Parse(new MemoryStream([1, 2, 3]), "a.pbix"));
        Assert.Throws<TableauFormatException>(() => TableauWorkbookParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes("<root/>")), "a.twb"));
    }

    private static TableauCalcConverter Converter() => new(name => name switch
    {
        "sales" => new("sales", "real"),
        "profit" => new("profit", "real"),
        "segment" => new("segment", "string"),
        "city" => new("city", "string"),
        "region" => new("region", "string"),
        "order_date" => new("order_date", "date"),
        "ship_date" => new("ship_date", "date"),
        "order_id" => new("order_id", "integer"),
        "Calculation_1" => new("利潤率", "real", Aggregate: true, InlineSql: "SUM(\"profit\") / NULLIF(SUM(\"sales\"), 0)"),
        _ => null,
    }, p => p == "Parameter 1" ? "parameter_1" : null);

    [Fact]
    public void Converter_translates_common_formulas()
    {
        var c = Converter();
        var r = c.Convert("SUM([profit]) / SUM([sales])");
        Assert.Equal(CalcStatus.Rule, r.Status);
        Assert.True(r.Aggregate);
        Assert.Equal("SUM(\"profit\") / NULLIF(SUM(\"sales\"), 0)", r.Sql);

        Assert.Equal("CASE WHEN \"sales\" >= 50000 THEN '大單' WHEN \"sales\" >= 10000 THEN '中單' ELSE '一般' END",
            c.Convert("IF [sales] >= 50000 THEN '大單'\nELSEIF [sales] >= 10000 THEN '中單'\nELSE '一般' END").Sql);
        Assert.Equal("CASE \"segment\" WHEN 'Corporate' THEN '企業' ELSE '其他' END", c.Convert("CASE [segment] WHEN 'Corporate' THEN '企業' ELSE \"其他\" END").Sql);
        Assert.Equal("\"city\" || ' / ' || \"region\"", c.Convert("[city] + ' / ' + [region]").Sql);
        Assert.Equal("DATE_DIFF('day', \"order_date\", \"ship_date\")", c.Convert("DATEDIFF('day', [order_date], [ship_date])").Sql);
        Assert.Equal("COUNT(DISTINCT \"order_id\")", c.Convert("COUNTD([order_id])").Sql);
        Assert.Equal("CASE WHEN SUM(\"sales\") = 0 THEN 0 ELSE SUM(\"profit\") / NULLIF(SUM(\"sales\"), 0) END",
            c.Convert("IIF(SUM([sales]) = 0, 0, SUM([profit]) / SUM([sales]))").Sql);
        Assert.Equal("DATE_TRUNC('month', \"order_date\")", c.Convert("DATETRUNC('month', [order_date])").Sql);
        Assert.Equal("\"order_date\" >= DATE '2025-01-01'", c.Convert("[order_date] >= #2025-01-01#").Sql);
        Assert.Equal("\"sales\" > $parameter_1", c.Convert("[sales] > [Parameters].[Parameter 1] // 註解").Sql);
        Assert.Equal("\"region\" IN ('北區', '中區')", c.Convert("[region] IN ('北區', '中區')").Sql);
        // 聚合的計算欄位直接帶入運算式
        var nested = c.Convert("[Calculation_1] * 100");
        Assert.True(nested.Aggregate);
        Assert.Equal("(SUM(\"profit\") / NULLIF(SUM(\"sales\"), 0)) * 100", nested.Sql);
    }

    [Fact]
    public void Converter_hands_lod_and_table_calcs_to_ai_and_skips_user_functions()
    {
        var c = Converter();
        var lod = c.Convert("{ FIXED [customer_id] : MIN([order_date]) }");
        Assert.Equal(CalcStatus.NeedsAi, lod.Status);
        Assert.Contains("LOD", lod.Note);
        var running = c.Convert("RUNNING_SUM(SUM([sales]))");
        Assert.Equal(CalcStatus.NeedsAi, running.Status);
        Assert.True(running.Aggregate);
        Assert.Equal(CalcStatus.Unsupported, c.Convert("USERNAME() = [region] OR ISMEMBEROF('主管')").Status);
        Assert.Equal(CalcStatus.NeedsAi, c.Convert("SOMEFUNC([sales])").Status);
        Assert.Equal(CalcStatus.NeedsAi, c.Convert("[sales] +").Status);
        Assert.Equal(CalcStatus.Unsupported, c.Convert("").Status);
    }

    /// <summary>把工作簿的每張表對應到同名資料集，欄位同名。</summary>
    private static MigrationRecord Mapped(TableauManifest m)
    {
        var record = new MigrationRecord { Id = "mig-test", FileName = "銷售分析.twb", WorkbookName = m.WorkbookName, Manifest = m,
            Dashboards = m.Dashboards.Select(d => d.Name).ToList() };
        foreach (var ds in m.Datasources)
            foreach (var t in ds.Tables)
                record.Tables.Add(new TableMapping
                {
                    Datasource = ds.Name, Table = t.Id, Source = "db", Tool = t.Table ?? "dbo.sales_targets",
                    Columns = t.Columns.ToDictionary(c => c.Remote, c => c.Remote == "actual_amount" ? "" : c.Remote),
                });
        MigrationCalcs.Recompute(record, new MigrationReportBuilder(record).ParameterNames);
        return record;
    }

    [Fact]
    public void Recompute_converts_calcs_in_dependency_order()
    {
        var record = Mapped(Workbook());
        CalcMapping Calc(string caption) => record.Calcs.First(c => c.Caption == caption);
        Assert.Equal(CalcStatus.Rule, Calc("利潤率").Status);
        Assert.Equal(CalcStatus.Rule, Calc("客群中文").Status);
        Assert.False(Calc("客群中文").Aggregate);
        Assert.Equal(CalcStatus.NeedsAi, Calc("客戶首購日").Status);
        // 依賴 LOD：等 AI 轉好才能轉
        Assert.Equal(CalcStatus.NeedsAi, Calc("新客戶").Status);
        Assert.Contains("客戶首購日", Calc("新客戶").Note);
        Assert.Equal(CalcStatus.Unsupported, Calc("只看自己的區域").Status);

        // AI 轉好客戶首購日之後，新客戶用規則就能轉
        var first = Calc("客戶首購日");
        first.Status = CalcStatus.Ai;
        first.Sql = "MIN(\"order_date\") OVER (PARTITION BY \"customer_id\")";
        MigrationCalcs.Recompute(record, new MigrationReportBuilder(record).ParameterNames);
        Assert.Equal(CalcStatus.Rule, Calc("新客戶").Status);
        Assert.Equal("YEAR(\"客戶首購日\") = YEAR(\"order_date\")", Calc("新客戶").Sql);
    }

    [Fact]
    public void Builder_creates_a_valid_report_with_pages_widgets_and_issues()
    {
        var record = Mapped(Workbook());
        var result = new MigrationReportBuilder(record).Build("report-mig", "銷售分析");
        var spec = result.Spec;
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string> { "db" }));

        // 業績目標的工作表沒有轉過來（實際金額沒有對應）：用不到的資料集與衍生資料表拿掉
        Assert.Equal("customers,orders,products", string.Join(",", spec.Datasets.Select(d => d.Name).Order()));
        Assert.Single(spec.Views);
        var view = spec.Views[0];
        Assert.Equal("v_orders", view.Name);
        Assert.Contains("LEFT JOIN \"customers\" AS t1 ON t0.\"customer_id\" = t1.\"customer_id\"", view.Sql);
        Assert.Contains("t1.\"customer_id\" AS \"customer_id (customers)\"", view.Sql);
        Assert.Contains("AS \"客群中文\"", view.Sql);
        Assert.Contains(spec.Relationships, r => r.From == "orders.customer_id" && r.To == "customers.customer_id");
        // 只留下視覺效果用到的參數（前 N 名）
        Assert.Equal("parameter_1", Assert.Single(spec.Parameters).Name);
        Assert.Equal(10, spec.Parameters[0].Default!.GetValue<long>());

        // 故事不是頁面
        Assert.Equal("銷售總覽,商品與客戶,目標追蹤", string.Join(",", spec.Pages.Select(p => p.Name)));
        var overview = spec.Pages[0].Widgets;
        Assert.Equal(WidgetType.Text, overview[0].Type);
        Assert.Equal(3, overview.Count(w => w.Type == WidgetType.Kpi));
        var kpi = overview.First(w => w.Title == "總銷售額");
        Assert.Equal("SELECT SUM(\"sales\") AS \"銷售額\"\nFROM \"v_orders\"", kpi.Sql);
        var percent = overview.First(w => w.Title == "利潤率");
        Assert.Equal(ValueFormat.Percent, percent.Format);
        var slicer = overview.Single(w => w.Type == WidgetType.Slicer);
        Assert.Equal("customers.region", slicer.Field);
        Assert.Equal("dropdown", slicer.SlicerStyle!.Layout);

        var bar = overview.First(w => w.Title == "各類別銷售");
        Assert.Equal(WidgetType.Hbar, bar.Type);
        Assert.Equal("類別", bar.X);
        Assert.Equal("products.category", bar.Field);
        Assert.Contains("ORDER BY \"銷售額\" DESC", bar.Sql);
        var trend = overview.First(w => w.Title == "月銷售趨勢");
        Assert.Equal(WidgetType.Line, trend.Type);
        Assert.Equal("銷售額,利潤", string.Join(",", trend.Y!));
        Assert.Contains("DATE_TRUNC('month', \"order_date\")", trend.Sql);
        Assert.Contains("\"order_date\" >= DATE '2024-01-01'", trend.Sql);
        Assert.Equal(WidgetType.Pie, overview.First(w => w.Title == "區域銷售佔比").Type);
        var stacked = overview.First(w => w.Title == "各區月銷售");
        Assert.Equal(WidgetType.Stacked, stacked.Type);
        Assert.Equal("區域", stacked.Series);
        Assert.Contains("IN ('北區', '中區', '南區', '東區')", stacked.Sql);
        // 每一列寬度加起來是 12
        Assert.Equal(12, overview.Where(w => w.Type == WidgetType.Kpi).Sum(w => w.Width) + overview.Where(w => w.Type == WidgetType.Slicer).Sum(w => w.Width));

        var second = spec.Pages[1].Widgets;
        var topN = second.First(w => w.Title == "銷售前 10 名商品");
        Assert.Contains("LIMIT $parameter_1", topN.Sql);
        Assert.Equal(WidgetType.Scatter, second.First(w => w.Title == "出貨天數與銷售").Type);
        Assert.Equal(WidgetType.Table, second.First(w => w.Title == "客戶分布地圖").Type);
        var detail = second.First(w => w.Title == "訂單明細");
        Assert.Equal(WidgetType.Table, detail.Type);
        Assert.Contains("SUM(\"quantity\") AS \"數量\"", detail.Sql);
        Assert.Equal(WidgetType.Heatmap, second.First(w => w.Title == "客群熱度").Type);
        // 表計算還沒轉換：工作表沒有轉過來
        Assert.False(second.Any(w => w.Title == "累計銷售與年增率"));

        Assert.Contains(result.Issues, i => i.Kind == "dashboard" && i.Item == "年度回顧");
        Assert.Contains(result.Issues, i => i.Kind == "object" && i.Detail.Contains("logo.png"));
        Assert.Contains(result.Issues, i => i.Kind == "security");
        Assert.Contains(result.Issues, i => i.Kind == "action" && i.Severity == "check");
        Assert.Contains(result.Issues, i => i.Item == "累計銷售與年增率");
    }

    [Fact]
    public void Suggestions_match_tables_by_name_and_columns()
    {
        var m = Workbook();
        var orders = m.Datasources[0].Tables.First(t => t.Id == "orders");
        CatalogDataset D(string tool, string name, params string[] fields) =>
            new("db", tool, name, null, tool, new JsonObject(), null, fields.Select(f => new CatalogField(f, null, null)).ToList(), []);
        Assert.Equal(0, MigrationService.Score(orders, D("dbo.customers", "customers", "customer_id")));
        // 欄位比較齊的優先；範例資料不自動對應
        Assert.True(MigrationService.Score(orders, D("u_1", "orders", orders.Columns.Select(c => c.Remote).ToArray())) > MigrationService.Score(orders, D("dbo.orders", "dbo.orders", "order_id", "sales")));
        Assert.Equal(0, MigrationService.Score(orders, new CatalogDataset("demo-sales", "orders", "orders", null, "orders", new JsonObject(), null, [], [])));
        var cols = MigrationService.MatchColumns(orders, D("dbo.orders", "orders", "ORDER_ID", "sales"));
        Assert.Equal("ORDER_ID", cols["order_id"]);
        Assert.Equal("", cols["profit"]);
    }

    [Fact]
    public void Built_in_sample_workbook_matches_the_practice_data()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "data", "samples", "migration"))) dir = dir.Parent;
        var folder = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("找不到 data/samples/migration"), "data", "samples", "migration");
        using var f = File.OpenRead(Path.Combine(folder, "sample.twbx"));
        var m = TableauWorkbookParser.Parse(f, MigrationService.SampleFileName);
        Assert.Equal("銷售分析", m.WorkbookName);
        // 每張資料表都有同名的 CSV，欄位都找得到（自訂 SQL 的結果是 target_actual.csv）
        foreach (var t in m.Datasources.SelectMany(d => d.Tables))
        {
            var file = Path.Combine(folder, (t.CustomSql is not null ? "target_actual" : t.Table!.Split('.').Last()) + ".csv");
            var header = File.ReadLines(file).First().TrimStart('\uFEFF').Split(',');
            foreach (var c in t.Columns) Assert.Contains(c.Remote, header);
        }
    }

    [Fact]
    public void Pages_only_create_views_whose_datasets_are_loaded()
    {
        DatasetSpec D(string n) => new() { Name = n, Source = "s", Tool = n };
        var views = new List<DerivedTable>
        {
            new() { Name = "v_orders", Sql = "SELECT * FROM orders JOIN customers USING (customer_id)" },
            new() { Name = "v_target", Sql = "SELECT * FROM target_actual" },
            new() { Name = "v_target_sum", Sql = "SELECT SUM(x) FROM v_target" },
        };
        var all = new[] { D("orders"), D("customers"), D("target_actual") };
        var kept = FusionBI.Application.Reports.ReportExecutionService.ViewsFor(views, all, [D("orders"), D("customers")]);
        Assert.Equal("v_orders", Assert.Single(kept).Name);
        Assert.Equal(3, FusionBI.Application.Reports.ReportExecutionService.ViewsFor(views, all, all).Count);
    }
}
