using System.Text.Json.Nodes;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;

namespace FusionBI.UnitTests;

public class SpecValidatorTests
{
    private static ReportSpec Valid() => new()
    {
        Id = "sales",
        Title = "銷售",
        Datasets = [new DatasetSpec { Name = "orders", Source = "wh", Tool = "get_orders" }],
        Pages =
        [
            new ReportPage
            {
                Id = "p1", Name = "總覽",
                Widgets =
                [
                    new WidgetSpec { Id = "v1", Type = WidgetType.Bar, Title = "x", Sql = "SELECT a, b FROM orders", X = "a", Y = ["b"] },
                    new WidgetSpec { Id = "s1", Type = WidgetType.Slicer, Title = "區域", Field = "orders.region" },
                ],
            },
        ],
    };

    [Fact]
    public void Valid_spec_has_no_errors() => Assert.Empty(SpecValidator.Validate(Valid(), new HashSet<string> { "wh" }));

    [Fact]
    public void Unknown_source_is_reported()
    {
        var errors = SpecValidator.Validate(Valid(), new HashSet<string> { "other" });
        Assert.Contains(errors, e => e.Contains("wh"));
    }

    [Fact]
    public async Task Report_copies_get_a_new_unused_id_and_title()
    {
        var used = new HashSet<string> { "sales", "sales-copy", "sales-copy-2" };
        Task<bool> Exists(string id) => Task.FromResult(used.Contains(id));
        Assert.Equal("sales-copy-3", await ReportCopies.NewIdAsync("sales", Exists));
        Assert.Equal("sales-copy-3", await ReportCopies.NewIdAsync("sales-copy-2", Exists)); // 複製副本：接著編號
        Assert.Equal("report-copy", await ReportCopies.NewIdAsync("---", Exists));
        var longId = new string('a', 64);
        var id = await ReportCopies.NewIdAsync(longId, Exists);
        Assert.True(id.Length <= 64);
        Assert.True(SpecValidator.Slug().IsMatch(id));
        Assert.Equal("銷售總覽（副本）", ReportCopies.DefaultTitle("銷售總覽"));
        Assert.Equal("銷售總覽（副本）", ReportCopies.DefaultTitle("銷售總覽（副本）"));
    }

    [Fact]
    public void Visual_style_is_validated()
    {
        var spec = Valid();
        var w = spec.Pages[0].Widgets[0];
        w.Style = new VisualStyle { HideTitle = true, Background = "#FAFAFA", Colors = ["#4472C4", "#ED7D31"], Legend = "bottom", DataLabels = true, XTitle = "月份", YTitle = "營收（萬元）", GridLines = false, Smooth = true };
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string> { "wh" }));

        w.Style = new VisualStyle { Background = "red", Colors = ["blue"], Legend = "left", YTitle = new string('長', 61) };
        var errors = string.Join("\n", SpecValidator.Validate(spec, new HashSet<string> { "wh" }));
        Assert.Contains("底色「red」", errors);
        Assert.Contains("配色「blue」", errors);
        Assert.Contains("圖例位置", errors);
        Assert.Contains("座標軸標題太長", errors);

        // 組件（熱力圖等）的 options 有嚴格檢查；樣式放在 style，不會被當成組件設定擋下
        var spec2 = Valid();
        spec2.Pages[0].Widgets[0] = new WidgetSpec { Id = "h1", Type = WidgetType.Heatmap, Title = "h", Sql = "SELECT a, b, c FROM orders",
            Roles = new() { ["row"] = "a", ["column"] = "b", ["value"] = "c" }, Style = new VisualStyle { HideTitle = true, Background = "#FFFFFF" } };
        Assert.Empty(SpecValidator.Validate(spec2, new HashSet<string> { "wh" }));
    }

    [Fact]
    public void Long_refined_prompt_does_not_block_the_report()
    {
        // AI 整理的製作指示可以比使用者填的欄位長很多；超過上限時截短而不是擋下
        var spec = Valid();
        spec.Brief = new ReportBrief { Purpose = "看業績", Prompt = new string('指', 5000) };
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string> { "wh" }));

        spec.Brief.Prompt = new string('指', ReportBrief.PromptMaxLength + 10);
        Assert.Contains(SpecValidator.Validate(spec, new HashSet<string> { "wh" }), e => e.Contains("製作指示太長"));
        spec.Brief.ClipPrompt();
        Assert.Equal(ReportBrief.PromptMaxLength, spec.Brief.Prompt.Length);
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string> { "wh" }));

        spec.Brief.Description = new string('說', ReportBrief.MaxLength + 1);
        Assert.Contains(SpecValidator.Validate(spec, new HashSet<string> { "wh" }), e => e.Contains("對象、目的或說明太長"));
    }

    [Fact]
    public void Uploaded_datasets_are_always_a_known_source()
    {
        // 上傳的 CSV / Excel 用內建的 uploads 來源，不在設定頁的連線清單裡
        var spec = Valid();
        spec.Datasets = [new DatasetSpec { Name = "orders", Source = FusionBI.Domain.Uploads.UploadSource.Id, Tool = "u_123" }];
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string> { "wh" }));
        Assert.Empty(SpecValidator.Validate(spec, new HashSet<string>()));
    }

    [Fact]
    public void Chart_without_x_is_reported()
    {
        var spec = Valid();
        spec.Pages[0].Widgets[0].X = null;
        Assert.Contains(SpecValidator.Validate(spec), e => e.Contains("x 欄位"));
    }

    [Fact]
    public void Dataset_name_cannot_shadow_raw_tables()
    {
        var spec = Valid();
        spec.Datasets[0].Name = "__raw_orders";
        Assert.NotEmpty(SpecValidator.Validate(spec));
    }

    [Fact]
    public void Slicer_field_must_reference_known_dataset()
    {
        var spec = Valid();
        spec.Pages[0].Widgets[1].Field = "customers.region";
        Assert.Contains(SpecValidator.Validate(spec), e => e.Contains("customers"));
    }
}

public class SqlGuardTests
{
    [Theory]
    [InlineData("SELECT 1", true)]
    [InlineData("  with x as (select 1) select * from x;", true)]
    [InlineData("SELECT ';' AS semi", true)]
    [InlineData("SELECT 1; DROP TABLE orders", false)]
    [InlineData("DELETE FROM orders", false)]
    [InlineData("COPY orders TO 'x.csv'", false)]
    [InlineData("SELECT 1 -- ; comment", true)]
    public void Only_single_select_is_allowed(string sql, bool expected) => Assert.Equal(expected, SqlGuard.IsSingleSelect(sql));
}

public class ParameterResolverTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);

    [Theory]
    [InlineData("today", "2026-12-11")]
    [InlineData("today-30", "2026-11-11")]
    [InlineData("month_start", "2026-12-01")]
    [InlineData("quarter_start", "2026-10-01")]
    [InlineData("year_start", "2026-01-01")]
    [InlineData("2025-05-05", "2025-05-05")]
    public void Relative_dates(string input, string expected) => Assert.Equal(expected, ParameterResolver.ResolveDate(input, Today));

    [Fact]
    public void Defaults_and_overrides()
    {
        var defs = new List<ReportParameter>
        {
            new() { Name = "start", Type = ParameterType.Date, Default = "year_start" },
            new() { Name = "n", Type = ParameterType.Number, Default = 5 },
        };
        var resolved = ParameterResolver.Resolve(defs, new Dictionary<string, JsonNode?> { ["n"] = "12" }, Today);
        Assert.Equal("2026-01-01", resolved["start"]!.GetValue<string>());
        Assert.Equal(12d, resolved["n"]!.GetValue<double>());
    }

    [Fact]
    public void Template_keeps_type_and_recurses_into_nested_objects()
    {
        var args = JsonNode.Parse("""{"limit":"{{n}}","query":{"filters":[{"minDate":"{{start}}","label":"from {{start}}"}]}}""")!.AsObject();
        var p = new Dictionary<string, JsonNode?> { ["n"] = 10, ["start"] = "2026-01-01" };
        var result = ParameterResolver.ApplyTemplate(args, p);
        Assert.Equal(10, result["limit"]!.GetValue<int>());
        Assert.Equal("2026-01-01", result["query"]!["filters"]![0]!["minDate"]!.GetValue<string>());
        Assert.Equal("from 2026-01-01", result["query"]!["filters"]![0]!["label"]!.GetValue<string>());
    }

    [Fact]
    public void Sql_parameters_report_missing_names()
    {
        var values = ParameterResolver.SqlParameters("SELECT * FROM t WHERE d >= $start AND x = $nope",
            new Dictionary<string, JsonNode?> { ["start"] = "2026-01-01" }, out var missing);
        Assert.IsType<DateTime>(values["start"]);
        Assert.Equal(new[] { "nope" }, missing.ToArray());
    }
}

public class FusionJsonTests
{
    [Fact]
    public void Enums_round_trip_as_camel_case_strings()
    {
        var json = FusionJson.Serialize(new WidgetSpec { Id = "a", Type = WidgetType.Hbar, Format = ValueFormat.Currency });
        Assert.Contains("\"hbar\"", json);
        Assert.Contains("\"currency\"", json);
        var back = FusionJson.Deserialize<WidgetSpec>("""{"id":"a","type":"Donut","width":"4"}""")!;
        Assert.Equal(WidgetType.Donut, back.Type);
        Assert.Equal(4, back.Width);
    }

    [Fact]
    public void Canonical_is_order_independent()
    {
        Assert.Equal(
            FusionJson.Canonical(JsonNode.Parse("""{"b":1,"a":{"y":2,"x":[1,2]}}""")),
            FusionJson.Canonical(JsonNode.Parse("""{"a":{"x":[1,2],"y":2},"b":1}""")));
    }
}

public class DatasetMatchingTests
{
    [Fact]
    public void Matches_toolbox_by_tool_and_tableau_by_luid()
    {
        var toolbox = new DatasetSpec { Name = "o", Source = "wh", Tool = "get_orders" };
        var tableau = new DatasetSpec { Name = "c", Source = "tab", Tool = "query-datasource", Args = new JsonObject { ["datasourceLuid"] = "abc" } };
        Assert.True(ReportExecutionService.Matches(toolbox, "wh", "get_orders"));
        Assert.True(ReportExecutionService.Matches(tableau, "tab", "abc"));
        Assert.False(ReportExecutionService.Matches(tableau, "wh", "abc"));
    }
}
