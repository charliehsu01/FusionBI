using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Sources;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Connectors;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class OpenApiTests
{
    private const string V3 = """
    {
      "openapi": "3.0.1",
      "info": { "title": "ERP API", "version": "v1" },
      "servers": [ { "url": "/erp" } ],
      "paths": {
        "/api/v1/orders": {
          "get": {
            "operationId": "ListOrders", "summary": "訂單清單", "tags": ["Orders"],
            "parameters": [
              { "$ref": "#/components/parameters/From" },
              { "name": "status", "in": "query", "schema": { "type": "string", "enum": ["open", "closed"] } },
              { "name": "page", "in": "query", "schema": { "type": "integer", "default": 1 } },
              { "name": "X-Tenant", "in": "header", "required": true, "schema": { "type": "string" } }
            ],
            "responses": { "200": { "description": "ok", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/OrderPage" } } } } }
          },
          "post": { "responses": { "201": { "description": "created" } } }
        },
        "/api/v1/orders/{id}": {
          "parameters": [ { "name": "id", "in": "path", "required": true, "schema": { "type": "integer" } } ],
          "get": { "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Order" } } } } } },
          "delete": { "responses": { "204": { "description": "deleted" } } }
        },
        "/api/v1/products": {
          "get": { "operationId": "getProducts", "responses": { "200": { "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/Product" } } } } } } }
        }
      },
      "components": {
        "parameters": { "From": { "name": "from", "in": "query", "required": true, "description": "開始日期", "schema": { "type": "string", "format": "date" } } },
        "schemas": {
          "Order": { "type": "object", "properties": { "id": { "type": "integer" }, "amount": { "type": "number", "description": "金額" }, "orderDate": { "type": "string", "format": "date" }, "customer": { "type": "object", "properties": { "name": { "type": "string" } } } } },
          "OrderPage": { "allOf": [ { "$ref": "#/components/schemas/Paged" }, { "type": "object", "properties": { "data": { "type": "array", "items": { "$ref": "#/components/schemas/Order" } } } } ] },
          "Paged": { "type": "object", "properties": { "total": { "type": "integer" }, "page": { "type": "integer" } } },
          "Product": { "type": "object", "properties": { "sku": { "type": "string" }, "price": { "type": "number" }, "active": { "type": "boolean" } } }
        }
      }
    }
    """;

    [Fact]
    public void Parses_openapi3_endpoints_parameters_and_response_fields()
    {
        var spec = OpenApiSpec.Parse(V3, new Uri("https://erp.company.local/swagger/v1/swagger.json"));
        Assert.Equal("ERP API", spec.Title);
        Assert.Equal("openapi 3.0.1", spec.SpecVersion);
        Assert.Equal("https://erp.company.local/erp", spec.BaseUrl);
        Assert.Equal("/api/v1/orders,/api/v1/orders/{id},/api/v1/products", string.Join(",", spec.Endpoints.Select(e => e.Path)));
        Assert.Contains(spec.Warnings, w => w.Contains("1 個 POST") && w.Contains("1 個 DELETE"));
        Assert.Contains(spec.Warnings, w => w.Contains("X-Tenant"));

        var orders = spec.Endpoints[0];
        Assert.Equal("list_orders", orders.SuggestedKey);
        Assert.Equal("Orders", orders.Tag);
        Assert.Equal("/data", orders.ItemsPath);
        Assert.Equal("from:query:True:string:date,status:query:False:string:,page:query:False:integer:",
            string.Join(",", orders.Parameters.Select(p => $"{p.Name}:{p.In}:{p.Required}:{p.Type}:{p.Format}")));
        Assert.Equal("open|closed", string.Join("|", orders.Parameters[1].Enum!));
        Assert.Equal("1", orders.Parameters[2].Default!.ToJsonString());
        Assert.Equal("id:number,amount:number,orderDate:date,customer:json", string.Join(",", orders.Fields.Select(f => $"{f.Name}:{f.Type}")));
        Assert.Equal("金額", orders.Fields[1].Description);

        var byId = spec.Endpoints[1];
        Assert.Equal("orders_by_id", byId.SuggestedKey);
        Assert.Equal("id:path:True", string.Join(",", byId.Parameters.Select(p => $"{p.Name}:{p.In}:{p.Required}")));
        Assert.Null(byId.ItemsPath); // 單一物件當成一列

        var products = spec.Endpoints[2];
        Assert.Equal("get_products", products.SuggestedKey);
        Assert.Null(products.ItemsPath);
        Assert.Equal("sku,price,active", string.Join(",", products.Fields.Select(f => f.Name)));
    }

    [Fact]
    public void Parses_swagger2_and_explains_bad_files()
    {
        var spec = OpenApiSpec.Parse("""
        { "swagger": "2.0", "info": { "title": "Old" }, "host": "hr.local:8080", "basePath": "/api", "schemes": ["http"],
          "paths": { "/employees": { "get": { "parameters": [ { "name": "dept", "in": "query", "type": "string" } ],
            "responses": { "200": { "schema": { "type": "object", "properties": { "results": { "type": "array", "items": { "$ref": "#/definitions/Emp" } } } } } } } } },
          "definitions": { "Emp": { "properties": { "no": { "type": "string" }, "salary": { "type": "integer" } } } } }
        """);
        Assert.Equal("http://hr.local:8080/api", spec.BaseUrl);
        var ep = spec.Endpoints.Single();
        Assert.Equal("employees", ep.SuggestedKey);
        Assert.Equal("/results", ep.ItemsPath);
        Assert.Equal("no:string,salary:number", string.Join(",", ep.Fields.Select(f => $"{f.Name}:{f.Type}")));
        Assert.Equal("dept", ep.Parameters.Single().Name);

        Assert.Contains("HTML", Assert.Throws<FormatException>(() => OpenApiSpec.Parse("<!doctype html><html>Swagger UI</html>")).Message);
        Assert.Contains("YAML", Assert.Throws<FormatException>(() => OpenApiSpec.Parse("openapi: 3.0.0\ninfo:\n  title: x")).Message);
        Assert.Contains("openapi", Assert.Throws<FormatException>(() => OpenApiSpec.Parse("""{"name":"not a spec"}""")).Message);
    }

    [Fact]
    public void Validates_settings_and_suggests_keys()
    {
        Assert.NotEmpty(OpenApiSourceValidator.Validate(new OpenApiSourceSettings()));
        Assert.Empty(OpenApiSourceValidator.Validate(Settings()));
        var bad = Settings();
        bad.SpecUrl = "ftp://x";
        bad.Auth = new OpenApiAuth { Type = OpenApiAuthType.ApiKey, Name = "bad header" };
        bad.Operations.Add(new OpenApiOperation { Key = "Orders", Path = "orders?x=1" });
        bad.Operations.Add(new OpenApiOperation { Key = "list_orders", Path = "/x", Paging = new OpenApiPaging { Type = OpenApiPagingType.Cursor, Param = "cursor" } });
        bad.Operations.Add(new OpenApiOperation { Key = "list_orders", Path = "/y" });
        var errors = string.Join("\n", OpenApiSourceValidator.Validate(bad));
        Assert.Contains("http://", errors);
        Assert.Contains("bad header", errors);
        Assert.Contains("小寫英文開頭", errors);
        Assert.Contains("路徑格式不對", errors);
        Assert.Contains("重複", errors);
        Assert.Contains("下一頁游標", errors);

        Assert.Equal("list_orders", OpenApiSourceValidator.SuggestKey("ListOrders", "/x"));
        Assert.Equal("customers_by_id_orders", OpenApiSourceValidator.SuggestKey(null, "/api/v2/customers/{id}/orders"));
        Assert.Equal("get_2024", OpenApiSourceValidator.SuggestKey("", "/2024"));
    }

    [Fact]
    public void Builds_urls_only_on_the_api_server()
    {
        var spec = OpenApiSpec.Parse(V3, new Uri("https://erp.company.local/swagger/v1/swagger.json"));
        var s = Settings();
        var list = spec.Endpoints[0];
        var byId = spec.Endpoints[1];
        var op = new OpenApiOperation { Key = "list_orders", Path = list.Path };

        var uri = OpenApiConnector.BuildUri(s, spec, list, op, new JsonObject { ["from"] = "2026-01-01", ["status"] = "open", ["evil"] = "1" }, null);
        Assert.Equal("https://erp.company.local/erp/api/v1/orders?from=2026-01-01&status=open&page=1", uri.AbsoluteUri);

        // 路徑參數會編碼，不能把請求導到別的路徑或主機
        var one = OpenApiConnector.BuildUri(s, spec, byId, new OpenApiOperation { Key = "o", Path = byId.Path }, new JsonObject { ["id"] = "../../admin?x=1" }, null);
        Assert.Equal("https://erp.company.local/erp/api/v1/orders/..%2F..%2Fadmin%3Fx%3D1", one.AbsoluteUri);
        var hostJump = OpenApiConnector.BuildUri(s, spec, byId, new OpenApiOperation { Key = "o", Path = byId.Path }, new JsonObject { ["id"] = "//evil.com" }, null);
        Assert.Equal("erp.company.local", hostJump.Host);
        Assert.Contains("..", Assert.Throws<ArgumentException>(() => OpenApiConnector.BuildUri(s, spec, byId, new OpenApiOperation { Key = "o", Path = byId.Path }, new JsonObject { ["id"] = ".." }, null)).Message);

        Assert.Contains("from", Assert.Throws<ArgumentException>(() => OpenApiConnector.BuildUri(s, spec, list, op, new JsonObject(), null)).Message);
        Assert.Contains("id", Assert.Throws<ArgumentException>(() => OpenApiConnector.BuildUri(s, spec, byId, new OpenApiOperation { Key = "o", Path = byId.Path }, new JsonObject(), null)).Message);

        // 管理員填的伺服器網址優先；API Key 放網址參數
        s.BaseUrl = "https://erp-test.company.local";
        s.Auth = new OpenApiAuth { Type = OpenApiAuthType.ApiKey, In = OpenApiKeyLocation.Query, Name = "api_key", Secret = "k&1" };
        var test = OpenApiConnector.BuildUri(s, spec, list, op, new JsonObject { ["from"] = "2026-01-01" }, new Dictionary<string, string> { ["page"] = "3" });
        Assert.Equal("https://erp-test.company.local/api/v1/orders?from=2026-01-01&page=3&api_key=k%261", test.AbsoluteUri);
    }

    [Fact]
    public async Task Fetches_rows_with_auth_and_paging()
    {
        var handler = new FakeApi();
        var connector = new OpenApiConnector(new FakeHttpFactory(handler), NullLogger<OpenApiConnector>.Instance);
        var conn = new DataSourceConnection
        {
            Id = "erp-" + Guid.NewGuid().ToString("N")[..6], Name = "ERP", Kind = DataSourceKind.OpenApi,
            OpenApi = new OpenApiSourceSettings
            {
                SpecUrl = "https://erp.company.local/swagger/v1/swagger.json",
                Auth = new OpenApiAuth { Type = OpenApiAuthType.ApiKey, In = OpenApiKeyLocation.Header, Name = "X-Api-Key", Secret = "secret-1" },
                Operations =
                [
                    new OpenApiOperation { Key = "list_orders", Path = "/api/v1/orders", DataPath = "/data",
                        Paging = new OpenApiPaging { Type = OpenApiPagingType.Page, Param = "page", SizeParam = "size", PageSize = 2, StartAt = 1 } },
                    new OpenApiOperation { Key = "products", Path = "/api/v1/products" },
                ],
            },
        };

        var tools = await connector.ListToolsAsync(conn, CancellationToken.None);
        Assert.Equal("list_orders,products", string.Join(",", tools.Select(t => t.Name)));
        Assert.Equal("secret-1", handler.Keys[0]); // 規格檔也帶金鑰（同一台主機）

        var rows = await connector.FetchAsync(conn, "list_orders", new JsonObject { ["from"] = "2026-01-01" }, CancellationToken.None);
        Assert.Equal("1,2,3,4,5", string.Join(",", rows.Select(r => r["id"]!.ToString())));
        Assert.Equal(3, handler.Calls.Count(c => c.Contains("/orders")));
        Assert.Contains(handler.Calls, c => c.EndsWith("/orders?from=2026-01-01&status=open&page=3&size=2") || c.Contains("page=3"));
        Assert.True(handler.Keys.All(k => k == "secret-1"));

        var products = await connector.FetchAsync(conn, "products", new JsonObject(), CancellationToken.None);
        Assert.Equal("A,B", string.Join(",", products.Select(r => r["sku"]!.ToString())));

        // 目錄：沒有必填參數的端點會先試跑一次拿欄位
        var catalog = await connector.DescribeAsync(conn, new SemanticModel(), CancellationToken.None);
        var p = catalog.Datasets.Single(d => d.Key == "products");
        Assert.Equal("sku,price", string.Join(",", p.Fields.Select(f => f.Name)));
        Assert.Null(p.Error);
        var o = catalog.Datasets.Single(d => d.Key == "list_orders");
        Assert.Equal("Orders", o.Group);
        Assert.NotEmpty(o.Fields); // 有必填參數：用規格裡的欄位

        // 金鑰錯誤 / 沒開放的端點
        handler.RejectKey = true;
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => connector.FetchAsync(conn, "products", new JsonObject(), CancellationToken.None));
        Assert.Contains("401", denied.Message);
        Assert.DoesNotContain("secret-1", denied.Message);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => connector.FetchAsync(conn, "nope", new JsonObject(), CancellationToken.None));
    }

    private static OpenApiSourceSettings Settings() => new() { SpecUrl = "https://erp.company.local/swagger/v1/swagger.json" };

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>假的 ERP：規格檔、分頁的訂單（共 5 筆，每頁 2 筆）、商品清單。</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public List<string?> Keys { get; } = [];
        public bool RejectKey { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Calls.Add(uri.AbsoluteUri);
            Keys.Add(request.Headers.TryGetValues("X-Api-Key", out var v) ? v.First() : null);
            if (RejectKey) return Json("""{"error":"bad key"}""", HttpStatusCode.Unauthorized);
            if (uri.AbsolutePath.EndsWith("swagger.json")) return Json(V3);
            if (uri.AbsolutePath == "/erp/api/v1/products") return Json("""[{"sku":"A","price":10},{"sku":"B","price":20}]""");
            if (uri.AbsolutePath == "/erp/api/v1/orders")
            {
                var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
                var page = int.Parse(q["page"] ?? "1");
                var size = int.Parse(q["size"] ?? "2");
                var all = Enumerable.Range(1, 5).ToList();
                var items = all.Skip((page - 1) * size).Take(size).Select(i => $$"""{"id":{{i}},"amount":{{i * 100}}}""");
                return Json($$"""{"total":5,"page":{{page}},"data":[{{string.Join(",", items)}}]}""");
            }
            return Json("""{"error":"not found"}""", HttpStatusCode.NotFound);
        }

        private static Task<HttpResponseMessage> Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
