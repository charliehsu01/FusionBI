using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Settings;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Connectors;
using FusionBI.Infrastructure.Fusion;
using FusionBI.Infrastructure.Llm;
using FusionBI.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class StdioTransportTests
{
    [Theory]
    [InlineData("npx.cmd")]
    [InlineData("npm.cmd")]
    public async Task Windows_batch_commands_resolve_against_path_instead_of_working_directory(string command)
    {
        if (!OperatingSystem.IsWindows()) return;

        var root = Path.Combine(Path.GetTempPath(), $"FusionBI test {Guid.NewGuid():N}");
        var bin = Path.Combine(root, "bin");
        var work = Path.Combine(root, "work");
        Directory.CreateDirectory(bin);
        Directory.CreateDirectory(work);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(bin, "marker.txt"), "test");
            await File.WriteAllTextAsync(Path.Combine(bin, command),
                "@echo off\r\nif not exist \"%~dp0marker.txt\" exit /b 42\r\nset /p input=\r\necho {\"id\":1,\"result\":{\"ok\":true}}\r\n");
            await using var transport = new StdioTransport(command, [], new Dictionary<string, string>
            {
                ["PATH"] = bin,
            }, work, NullLogger.Instance);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var result = await transport.RequestAsync(new JsonObject { ["id"] = 1 }, timeout.Token);
            Assert.True(result["result"]!["ok"]!.GetValue<bool>());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Windows_batch_command_reports_missing_path()
    {
        if (!OperatingSystem.IsWindows()) return;

        var error = Assert.Throws<McpException>(() => new StdioTransport("npx.cmd", [],
            new Dictionary<string, string> { ["PATH"] = "" }, Path.GetTempPath(), NullLogger.Instance));
        Assert.Contains("PATH", error.Message);
    }
}

public class RowParserTests
{
    private static JsonObject TextResult(params string[] texts) => new()
    {
        ["content"] = new JsonArray(texts.Select(t => (JsonNode)new JsonObject { ["type"] = "text", ["text"] = t }).ToArray()),
    };

    [Fact]
    public void Parses_json_array() =>
        Assert.Equal(2, RowParser.FromToolResult(TextResult("""[{"a":1},{"a":2}]""")).Count);

    [Fact]
    public void Parses_one_row_per_content_item() =>
        Assert.Equal(2, RowParser.FromToolResult(TextResult("""{"a":1}""", """{"a":2}""")).Count);

    [Fact]
    public void Unwraps_tableau_data_envelope()
    {
        var rows = RowParser.FromToolResult(TextResult("""{"data":[{"Region":"North","Sales":1.5}],"mcp":{"warnings":[]}}"""));
        Assert.Single(rows);
        Assert.Equal("North", rows[0]["Region"]!.GetValue<string>());
    }

    [Fact]
    public void Prefers_structured_content()
    {
        var result = TextResult("ignored");
        result["structuredContent"] = JsonNode.Parse("""{"rows":[{"x":1},{"x":2},{"x":3}]}""");
        Assert.Equal(3, RowParser.FromToolResult(result).Count);
    }

    [Fact]
    public void Parses_csv_with_quotes()
    {
        var rows = RowParser.FromToolResult(TextResult("Name,Sales\n\"Acme, Inc.\",10\nBeta,2.5\n"));
        Assert.Equal(2, rows.Count);
        Assert.Equal("Acme, Inc.", rows[0]["Name"]!.GetValue<string>());
        Assert.Equal(2.5, rows[1]["Sales"]!.GetValue<double>());
    }

    [Fact]
    public void Empty_results_produce_no_rows() => Assert.Empty(RowParser.FromToolResult(TextResult("[]", "null")));

    [Fact]
    public void Infers_field_types()
    {
        var fields = RowParser.InferFields([JsonNode.Parse("""{"id":1,"amt":1.5,"d":"2026-01-01","s":"x","b":true}""")!.AsObject()]);
        Assert.Equal(new[] { "integer", "number", "date", "string", "boolean" }, fields.Select(f => f.Type).ToArray());
    }
}

public class TableauConnectorTests
{
    [Fact]
    public void Parses_metadata_and_builds_default_query()
    {
        var meta = new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = """
                {"fieldGroups":[{"logicalTableId":"t","fields":[
                  {"name":"Region","dataType":"STRING","role":"DIMENSION"},
                  {"name":"Sales","dataType":"REAL","role":"MEASURE","defaultAggregation":"SUM"},
                  {"name":"Profit","dataType":"REAL","defaultAggregation":"AVG"}]}]}
                """,
            }),
        };

        var fields = TableauConnector.ParseMetadataFields(meta);
        Assert.Equal(new[] { "dimension", "measure", "measure" }, fields.Select(f => f.Field.Role).ToArray());

        var query = TableauConnector.BuildDefaultQuery("luid-1", fields);
        Assert.Equal("luid-1", query["datasourceLuid"]!.GetValue<string>());
        var items = query["query"]!["fields"]!.AsArray();
        Assert.Null(items[0]!["function"]);
        Assert.Equal("SUM", items[1]!["function"]!.GetValue<string>());
        Assert.Equal("AVG", items[2]!["function"]!.GetValue<string>());
    }
}

public class FusionEngineTests
{
    [Theory]
    [InlineData("O'Brien", "'O''Brien'")]
    [InlineData(42L, "42")]
    [InlineData(true, "TRUE")]
    public void Literals_are_escaped(object value, string expected)
    {
        JsonNode node = value switch
        {
            string s => JsonValue.Create(s)!,
            long l => JsonValue.Create(l),
            bool b => JsonValue.Create(b),
            _ => throw new ArgumentException(),
        };
        Assert.Equal(expected, DuckDbFusionEngine.Literal(node));
    }

    [Fact]
    public void Converts_huge_integers_and_dates_to_json()
    {
        Assert.Equal(123L, DuckDbFusionEngine.ToJson(new System.Numerics.BigInteger(123))!.GetValue<long>());
        Assert.Equal("2026-01-02", DuckDbFusionEngine.ToJson(new DateTime(2026, 1, 2))!.GetValue<string>());
        Assert.Null(DuckDbFusionEngine.ToJson(double.NaN));
        // 巢狀資料（LIST / STRUCT）顯示成 JSON 文字，不是 .NET 型別名稱
        var nested = new List<Dictionary<string, object>> { new() { ["Y Q"] = "2024Q3", ["amt"] = 1L } };
        Assert.Equal("""[{"Y Q":"2024Q3","amt":1}]""", DuckDbFusionEngine.CellValue(nested)!.GetValue<string>());
        Assert.Equal("""{"page":1}""", DuckDbFusionEngine.CellValue(new Dictionary<string, object> { ["page"] = 1 })!.GetValue<string>());
        Assert.Equal("abc", DuckDbFusionEngine.CellValue("abc")!.GetValue<string>());
    }
}

public class AnthropicMessageTests
{
    [Fact]
    public void Tool_results_are_merged_into_one_user_turn()
    {
        var call1 = new LlmToolCall("t1", "run_query", new JsonObject());
        var call2 = new LlmToolCall("t2", "run_query", new JsonObject());
        var messages = AnthropicClient.BuildMessages(
        [
            LlmMessage.User("問題"),
            LlmMessage.Assistant("查詢中", [call1, call2]),
            LlmMessage.ToolResult("t1", "ok"),
            LlmMessage.ToolResult("t2", "error", isError: true),
        ]);

        Assert.Equal(3, messages.Count);
        Assert.Equal("assistant", messages[1]!["role"]!.GetValue<string>());
        Assert.Equal(3, messages[1]!["content"]!.AsArray().Count); // text + 2 tool_use
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.True(results[1]!["is_error"]!.GetValue<bool>());
    }
}

public class SettingsServiceTests
{
    internal sealed class MemoryStore : ISettingsStore
    {
        public AppSettings Value { get; set; } = new();
        public Task<AppSettings> GetAsync(CancellationToken ct) =>
            Task.FromResult(Application.Common.FusionJson.Deserialize<AppSettings>(Application.Common.FusionJson.Serialize(Value))!);
        public Task SaveAsync(AppSettings settings, CancellationToken ct) { Value = settings; return Task.CompletedTask; }
    }

    [Fact]
    public async Task Secrets_are_masked_and_kept_when_mask_is_sent_back()
    {
        var store = new MemoryStore();
        var service = new SettingsService(store);
        await service.UpsertSourceAsync(new DataSourceConnection
        {
            Name = "Tableau Cloud", Kind = DataSourceKind.Tableau, Transport = McpTransportKind.Stdio,
            Env = [new SecretPair { Name = "PAT_VALUE", Value = "s3cret", Secret = true }],
        }, CancellationToken.None);

        var masked = await service.GetMaskedAsync(CancellationToken.None);
        var src = Assert.Single(masked.Sources);
        Assert.Equal("tableau-cloud", src.Id);
        Assert.Equal(SettingsService.Mask, src.Env[0].Value);

        await service.UpsertSourceAsync(src, CancellationToken.None); // 前端送回遮罩值
        Assert.Equal("s3cret", store.Value.Sources[0].Env[0].Value);
    }

    [Fact]
    public async Task Built_in_sources_are_locked_except_enable_toggle()
    {
        var builtIn = new DataSourceConnection { Id = BuiltInSources.Tableau, Name = "範例", Kind = DataSourceKind.Mock, SampleDataPath = "samples/tableau" };
        var store = new MemoryStore { Value = new AppSettings { Sources = [builtIn] } };
        var service = new SettingsService(store);
        Assert.True(builtIn.BuiltIn);

        // 想改名稱 / 路徑會被忽略，只套用啟用狀態
        await service.UpsertSourceAsync(new DataSourceConnection
        {
            Id = BuiltInSources.Tableau, Name = "被改掉", Kind = DataSourceKind.GenericMcp, Endpoint = "https://evil", Enabled = false,
        }, CancellationToken.None);
        var saved = Assert.Single(store.Value.Sources);
        Assert.Equal("範例", saved.Name);
        Assert.Equal(DataSourceKind.Mock, saved.Kind);
        Assert.False(saved.Enabled);

        await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteSourceAsync(BuiltInSources.Tableau, CancellationToken.None));
        // 刪掉之後不能用保留的 id 建立別的來源
        store.Value.Sources.Clear();
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpsertSourceAsync(
            new DataSourceConnection { Id = BuiltInSources.Sales, Name = "x", Endpoint = "https://x" }, CancellationToken.None));
        // 已移除的內建範例 id 也不能拿來用（否則每次啟動都會被移除）
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpsertSourceAsync(
            new DataSourceConnection { Id = "demo-toolbox", Name = "x", Endpoint = "https://x" }, CancellationToken.None));
    }

    [Fact]
    public async Task Llm_key_is_masked_and_preserved()
    {
        var store = new MemoryStore();
        var service = new SettingsService(store);
        await service.UpdateLlmAsync(new LlmSettings { Provider = LlmProvider.Anthropic, Anthropic = { ApiKey = "sk-ant-1" } }, CancellationToken.None);
        var masked = await service.UpdateLlmAsync(new LlmSettings { Provider = LlmProvider.Anthropic, Anthropic = { ApiKey = SettingsService.Mask, Model = "claude-opus-5-5" } }, CancellationToken.None);
        Assert.Equal(SettingsService.Mask, masked.Anthropic.ApiKey);
        Assert.Equal("sk-ant-1", store.Value.Llm.Anthropic.ApiKey);
        Assert.Equal("claude-opus-5-5", store.Value.Llm.Anthropic.Model);
    }
}

public class EnvironmentPlaceholderTests
{
    [Fact]
    public void Expands_placeholders_and_falls_back_to_standard_variables()
    {
        Environment.SetEnvironmentVariable("FUSIONBI_TEST_SECRET", "abc");
        Assert.Equal("Bearer abc", Application.Common.EnvExpander.Expand("Bearer ${FUSIONBI_TEST_SECRET}"));
        Assert.Equal("plain", Application.Common.EnvExpander.Expand("plain"));

        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "sk-env");
        var resolved = LlmClientFactory.Resolve(new LlmSettings { Provider = LlmProvider.None });
        Assert.Equal(LlmProvider.Anthropic, resolved.Provider);
        Assert.Equal("sk-env", resolved.Anthropic.ApiKey);
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
    }

    [Fact]
    public async Task Placeholder_values_are_not_masked()
    {
        var store = new SettingsServiceTests.MemoryStore();
        var service = new SettingsService(store);
        var saved = await service.UpsertSourceAsync(new DataSourceConnection
        {
            Name = "Tableau", Kind = DataSourceKind.Tableau,
            Env = [new SecretPair { Name = "PAT_VALUE", Value = "${TABLEAU_PAT_VALUE}", Secret = true }],
        }, CancellationToken.None);
        Assert.Equal("${TABLEAU_PAT_VALUE}", saved.Env[0].Value);
    }
}
