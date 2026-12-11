using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Ai;

public sealed record ChatTurn(string Role, string Content);

public sealed record AskRequest(string Question, IReadOnlyList<ChatTurn>? History = null, ReportSpec? Report = null);

public sealed record AgentStep(string Tool, string Summary, bool IsError, long ElapsedMs);

/// <summary>AI 回答附帶的視覺效果：可直接「釘選到報表」。</summary>
public sealed record AskVisual(WidgetSpec Widget, IReadOnlyList<DatasetSpec> Datasets, VisualResult Result);

public sealed record AskResponse(string Answer, AskVisual? Visual, IReadOnlyList<AgentStep> Steps, string Model, int InputTokens, int OutputTokens);

/// <summary>
/// 自然語言問答（類似 Power BI Copilot / Q&A）：
/// LLM 以工具迴圈自行查目錄 → 向一或多個 MCP 來源取資料 → 在 DuckDB 融合計算 → 回答並可附上圖表。
/// 所有數字都來自實際查詢結果，模型只負責規劃查詢與解讀。
/// </summary>
public sealed class AskService(
    ILlmClientFactory llmFactory,
    CatalogService catalogService,
    ReportExecutionService executor,
    ISettingsStore settingsStore,
    ILogger<AskService> logger)
{
    private const int RowsToModel = 40;

    public async Task<AskResponse> AskAsync(AskRequest request, CancellationToken ct)
    {
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var settings = await settingsStore.GetAsync(ct);
        var catalog = await catalogService.GetAsync(false, ct);

        var system = BuildSystemPrompt(catalog, request.Report);
        var messages = new List<LlmMessage>();
        foreach (var turn in (request.History ?? []).TakeLast(12))
            messages.Add(turn.Role == "assistant" ? LlmMessage.Assistant(turn.Content) : LlmMessage.User(turn.Content));
        messages.Add(LlmMessage.User(request.Question));

        var tools = Tools();
        var steps = new List<AgentStep>();
        AskVisual? visual = null;
        int inTokens = 0, outTokens = 0;

        for (var step = 0; step < settings.General.MaxAgentSteps; step++)
        {
            var response = await llm.CompleteAsync(new LlmRequest(system, messages, tools), ct);
            inTokens += response.Usage?.InputTokens ?? 0;
            outTokens += response.Usage?.OutputTokens ?? 0;

            if (response.ToolCalls.Count == 0)
                return new AskResponse(response.Text ?? "（沒有回應）", visual, steps, llm.DisplayName, inTokens, outTokens);

            messages.Add(LlmMessage.Assistant(response.Text, response.ToolCalls));
            foreach (var call in response.ToolCalls)
            {
                var sw = Stopwatch.StartNew();
                string result;
                var isError = false;
                try
                {
                    (result, var shown) = await ExecuteToolAsync(call, catalog, settings.General.MaxRowsPerVisual, ct);
                    if (shown is not null) visual = shown;
                    steps.Add(new AgentStep(call.Name, Summarize(call), false, sw.ElapsedMilliseconds));
                }
                catch (Exception ex) when (ex is ToolInputException or JsonException or KeyNotFoundException)
                {
                    isError = true;
                    result = "錯誤：" + ex.Message;
                    steps.Add(new AgentStep(call.Name, Summarize(call) + " → " + ex.Message, true, sw.ElapsedMilliseconds));
                }
                messages.Add(LlmMessage.ToolResult(call.Id, FusionJson.Truncate(result, 12_000), isError));
            }
        }

        logger.LogWarning("問答超過 {Max} 個步驟仍未完成", settings.General.MaxAgentSteps);
        var final = await llm.CompleteAsync(new LlmRequest(system,
            [.. messages, LlmMessage.User("已達工具呼叫上限，請根據目前取得的結果直接回答。")], []), ct);
        return new AskResponse(final.Text ?? "（無法在步驟上限內完成）", visual, steps, llm.DisplayName,
            inTokens + (final.Usage?.InputTokens ?? 0), outTokens + (final.Usage?.OutputTokens ?? 0));
    }

    private async Task<(string Result, AskVisual? Visual)> ExecuteToolAsync(LlmToolCall call, Abstractions.Catalog catalog, int maxRows, CancellationToken ct)
    {
        var args = call.Arguments;
        switch (call.Name)
        {
            case "get_dataset_details":
            {
                var source = Required(args, "source");
                var key = Required(args, "dataset");
                var ds = catalog.Sources.FirstOrDefault(s => s.SourceId == source)?.Datasets
                             .FirstOrDefault(d => d.Key == key || d.Name == key)
                         ?? throw new KeyNotFoundException($"目錄中找不到 {source}/{key}");
                return (FusionJson.Serialize(new
                {
                    ds.Source, ds.Key, ds.Name, ds.Description, tool = ds.FetchTool, defaultArgs = ds.DefaultArgs,
                    ds.InputSchema, ds.Fields, sampleRows = ds.SampleRows, hint = ds.FetchHint, ds.Error,
                }), null);
            }

            case "run_query":
            {
                var datasets = ParseDatasets(args);
                var sql = Required(args, "sql");
                if (!SqlGuard.IsSingleSelect(sql)) throw new ToolInputException("sql 只能是單一 SELECT / WITH。");
                var (result, infos) = await executor.QueryAsync(new AdHocQuery(datasets, sql), maxRows, ct);
                return (FusionJson.Serialize(new
                {
                    datasets = infos.Select(i => new { i.Name, rows = i.RowCount, i.Error }),
                    error = result.Error,
                    columns = result.Columns,
                    rowCount = result.Rows.Count,
                    truncated = result.Truncated,
                    rows = result.Rows.Take(RowsToModel),
                    note = result.Rows.Count > RowsToModel ? $"只顯示前 {RowsToModel} 列" : null,
                }), null);
            }

            case "show_visual":
            {
                var datasets = ParseDatasets(args);
                var widget = FusionJson.Deserialize<WidgetSpec>(args["visual"])
                             ?? throw new ToolInputException("缺少 visual。");
                if (string.IsNullOrWhiteSpace(widget.Id)) widget.Id = "qa-" + Guid.NewGuid().ToString("N")[..6];
                if (widget.Height <= 0) widget.Height = 4;
                if (string.IsNullOrWhiteSpace(widget.Sql) || !SqlGuard.IsSingleSelect(widget.Sql))
                    throw new ToolInputException("visual.sql 必須是單一 SELECT / WITH。");

                var (result, _) = await executor.QueryAsync(new AdHocQuery(datasets, widget.Sql), maxRows, ct);
                if (result.Error is not null) throw new ToolInputException("圖表 SQL 執行失敗：" + result.Error);
                var visualResult = new VisualResult(widget.Id, result.Columns, result.Rows, result.Truncated, null);
                return ($"圖表已顯示給使用者（{result.Rows.Count} 列）。請接著用文字回答。", new AskVisual(widget, datasets, visualResult));
            }

            default:
                throw new ToolInputException($"未知的工具：{call.Name}");
        }
    }

    private static List<DatasetSpec> ParseDatasets(JsonObject args)
    {
        var list = FusionJson.Deserialize<List<DatasetSpec>>(args["datasets"]) ?? [];
        if (list.Count == 0) throw new ToolInputException("datasets 不可為空。");
        foreach (var d in list)
        {
            if (!SpecValidator.Identifier().IsMatch(d.Name) || d.Name.StartsWith("__", StringComparison.Ordinal))
                throw new ToolInputException($"dataset 名稱「{d.Name}」不合法。");
            if (string.IsNullOrWhiteSpace(d.Source) || string.IsNullOrWhiteSpace(d.Tool))
                throw new ToolInputException($"dataset「{d.Name}」需要 source 與 tool。");
        }
        return list;
    }

    private static string Required(JsonObject args, string name) =>
        args[name]?.GetValue<string>() is { Length: > 0 } v ? v : throw new ToolInputException($"缺少參數 {name}。");

    private static string Summarize(LlmToolCall call) => call.Name switch
    {
        "get_dataset_details" => $"查看資料集 {call.Arguments["source"]}/{call.Arguments["dataset"]}",
        "run_query" => "查詢 " + string.Join(" + ", (call.Arguments["datasets"] as JsonArray ?? [])
            .Select(d => $"{d?["source"]}:{d?["tool"]}")),
        "show_visual" => "產生圖表：" + call.Arguments["visual"]?["title"],
        _ => call.Name,
    };

    private static string BuildSystemPrompt(Abstractions.Catalog catalog, ReportSpec? report)
    {
        var reportContext = report is null ? "" :
            $"\n# 使用者目前開啟的報表（可沿用其中的 datasets）\n```json\n{FusionJson.Truncate(FusionJson.Serialize(new { report.Title, report.Datasets, report.Parameters }), 8000)}\n```\n";

        return $$$"""
你是企業 BI 分析助理（類似 Power BI Copilot）。使用者用自然語言提問，你要從多個 MCP 資料來源
（例如 Google MCP Toolbox 的資料庫、Tableau 的已發佈資料來源）取得資料，必要時跨來源融合，然後回答。

## 工作方式
1. 先看目錄判斷需要哪些資料集；不確定欄位或參數時呼叫 get_dataset_details。
2. 呼叫 run_query：datasets 定義要從哪些來源取哪些資料，sql 是在 DuckDB 中對這些資料表執行的查詢（跨來源 JOIN 在這裡做）。
3. 數字一律來自 run_query 的結果，絕不臆測。查詢出錯就修正後再試。
4. 結果適合用圖表呈現時（趨勢、排名、占比、比較），呼叫一次 show_visual，然後用文字回答。
5. 最後用繁體中文簡潔回答：先給結論與關鍵數字，再補充 1–3 點洞察；說明資料來自哪些來源。
   不要貼 SQL，除非使用者要求。

{{{SpecSchema.Rules}}}
- show_visual 的 visual.type 可為 {{{SpecSchema.VisualTypes}}}（不含 slicer）。

# 可用資料（目錄）
{{{CatalogService.Describe(catalog, includeSamples: true)}}}
{{{reportContext}}}
""";
    }

    private static IReadOnlyList<LlmToolDefinition> Tools()
    {
        var datasetsSchema = new JsonObject { ["type"] = "array", ["items"] = SpecSchema.Dataset(), ["description"] = "要載入 DuckDB 的資料集" };
        return
        [
            new("get_dataset_details", "取得某個資料集的完整欄位、inputSchema、預設參數與範例資料。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["source"] = new JsonObject { ["type"] = "string", ["description"] = "資料來源 id" },
                        ["dataset"] = new JsonObject { ["type"] = "string", ["description"] = "資料集 key" },
                    },
                    ["required"] = new JsonArray("source", "dataset"),
                }),
            new("run_query", "從一或多個 MCP 資料來源取資料，載入 DuckDB 後執行 SQL，回傳查詢結果。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["datasets"] = datasetsSchema.DeepClone(),
                        ["sql"] = new JsonObject { ["type"] = "string", ["description"] = "DuckDB SQL（單一 SELECT/WITH），只能查 datasets 的資料表" },
                    },
                    ["required"] = new JsonArray("datasets", "sql"),
                }),
            new("show_visual", "把查詢結果以圖表或表格顯示給使用者（使用者可以釘選到報表）。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["datasets"] = datasetsSchema.DeepClone(),
                        ["visual"] = SpecSchema.Widget(),
                    },
                    ["required"] = new JsonArray("datasets", "visual"),
                }),
        ];
    }
}

public sealed class ToolInputException(string message) : Exception(message);
