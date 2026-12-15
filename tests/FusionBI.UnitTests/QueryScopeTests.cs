using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Xunit;

namespace FusionBI.UnitTests;

public class QueryScopeTests
{
    private static readonly List<DatasetSpec> Datasets =
    [
        new() { Name = "orders", Source = "s", Tool = "get_orders" },
        new() { Name = "products", Source = "s", Tool = "list_products" },
        new() { Name = "orders_2", Source = "s", Tool = "get_orders" },
    ];

    [Fact]
    public void OnlyLoadsDatasetsTheSqlMentions()
    {
        var (ds, views) = ReportExecutionService.Referenced(Datasets, "SELECT * FROM \"orders\" LIMIT 0", null);
        Assert.Equal(["orders"], ds.Select(d => d.Name).ToArray());
        Assert.Empty(views);
    }

    [Fact]
    public void ExpandsDerivedTablesTransitively()
    {
        List<DerivedTable> views =
        [
            new() { Name = "v_sales", Sql = "SELECT o.*, p.category FROM orders o JOIN products p USING (product_id)" },
            new() { Name = "v_top", Sql = "SELECT * FROM v_sales ORDER BY amount DESC LIMIT 10" },
            new() { Name = "v_unused", Sql = "SELECT * FROM orders_2" },
        ];
        var (ds, used) = ReportExecutionService.Referenced(Datasets, "select * from V_TOP", views);
        Assert.Equal(["orders", "products"], ds.Select(d => d.Name).ToArray());
        Assert.Equal(["v_sales", "v_top"], used.Select(v => v.Name).ToArray());
    }

    [Fact]
    public void FallsBackToEverythingWhenNothingMatches()
    {
        var (ds, _) = ReportExecutionService.Referenced(Datasets, "SELECT 1", null);
        Assert.Equal(3, ds.Count);
    }
}
