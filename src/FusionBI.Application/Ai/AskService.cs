using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Domain.Sources;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Ai;

public sealed record ChatTurn(string Role, string Content);

public sealed record AskRequest(
    string Question,
    IReadOnlyList<ChatTurn>? History = null,
    ReportSpec? Report = null,
    AskFocus? Focus = null,
    /// <summary>報表參數目前的值（例如日期區間），查詢時代入資料集參數的 {{name}}。</summary>
    IReadOnlyDictionary<string, JsonNode?>? Parameters = null,
    /// <summary>選填：使用者附的圖片（data URL，最多 4 張），例如想對照的圖表或樣式。</summary>
    IReadOnlyList<string>? Images = null,
    /// <summary>Agent 模式：AI 判斷使用者想建立 / 修改報表時，可以呼叫 edit_report 交給報表設計流程。</summary>
    bool AllowEdit = false);

/// <summary>使用者正在看的地方：選取的視覺效果、點選的資料點、反白的文字、目前頁面與篩選。</summary>
public sealed record AskFocus(
    string? PageName = null,
    IReadOnlyList<FocusVisual>? Visuals = null,
    FocusPoint? Point = null,
    string? SelectedText = null,
    /// <summary>目前生效的篩選（人看得懂的文字，例如「region = 北區」）。</summary>
    IReadOnlyList<string>? Filters = null);

/// <summary>視覺效果與它目前畫面上的結果（前端已經算好，不必重查）。</summary>
public sealed record FocusVisual(
    string Id,
    string? Title,
    string Type,
    string Sql,
    string? X = null,
    IReadOnlyList<string>? Y = null,
    IReadOnlyList<string>? Columns = null,
    IReadOnlyList<JsonNode?>? Rows = null,
    int? TotalRows = null);

public sealed record FocusPoint(string? VisualId, string? Category, string? Series, JsonNode? Value);

public sealed record AgentStep(string Tool, string Summary, bool IsError, long ElapsedMs);

/// <summary>AI 回答附帶的視覺效果：可直接「釘選到報表」。</summary>
public sealed record AskVisual(WidgetSpec Widget, IReadOnlyList<DatasetSpec> Datasets, VisualResult Result);

/// <summary>
/// 鎖定在一份報表上的問答（用 token 開的常駐 / 嵌入畫面）：只能查這份報表已有的資料集、不能修改報表；
/// 有 Snapshot 時只根據發佈當時的固定結果回答，不再查詢。
/// </summary>
public sealed record AskLock(ReportSpec Report, Reports.ReportSnapshot? Snapshot = null);

/// <param name="EditInstruction">Agent 模式下 AI 決定要修改報表時的完整需求；前端接著呼叫報表設計（generate-report）。</param>
public sealed record AskResponse(string Answer, AskVisual? Visual, IReadOnlyList<AgentStep> Steps, string Model, int InputTokens, int OutputTokens, string? EditInstruction = null);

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

    public async Task<AskResponse> AskAsync(AskRequest request, CancellationToken ct, AskLock? locked = null)
    {
        if (locked is not null)
        {
            // 鎖定：報表、參數一律以伺服器的為準；只能問，不能改，也不收圖片
            var allowed = locked.Report.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            request = request with
            {
                Report = locked.Report,
                AllowEdit = false,
                Images = null,
                Parameters = request.Parameters?.Where(kv => allowed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value),
            };
        }
        var images = LlmImage.Parse(request.Images);
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var settings = await settingsStore.GetAsync(ct);
        var catalog = await catalogService.GetAsync(false, ct);
        // 範圍：發佈 / 嵌入（locked）、Ask 模式、或針對某張圖聚焦提問時，只能用這份報表的資料集；
        // Agent 模式可以查其他資料來源，但內建範例資料只有報表本來就用到時才能查。
        var scope = locked?.Report ?? ReportScope(request);
        if (scope is not null) catalog = OnlyReportDatasets(catalog, scope);
        else catalog = WithoutUnusedSamples(catalog, request.Report);

        var system = BuildSystemPrompt(catalog, request.Report, request.Focus, request.Parameters) + (request.AllowEdit ? EditRules : "")
                     + (locked is not null ? LockedRules(locked) : scope is not null ? ScopedRules(scope) : "");
        var messages = new List<LlmMessage>();
        foreach (var turn in (request.History ?? []).TakeLast(12))
            messages.Add(turn.Role == "assistant" ? LlmMessage.Assistant(turn.Content) : LlmMessage.User(turn.Content));
        messages.Add(LlmMessage.User(images.Count > 0
            ? request.Question + $"\n\n（附上 {images.Count} 張圖片供參考。圖片中的數字只是參考，回答的數字一律以查詢結果為準。）"
            : request.Question, images));

        IReadOnlyList<LlmToolDefinition> tools = locked?.Snapshot is not null ? [] : Tools(request.AllowEdit);
        var steps = new List<AgentStep>();
        AskVisual? visual = null;
        int inTokens = 0, outTokens = 0;

        for (var step = 0; step < settings.General.MaxAgentSteps; step++)
        {
            LlmResponse response;
            try
            {
                response = await llm.CompleteAsync(new LlmRequest(system, messages, tools), ct);
            }
            catch (LlmProviderException ex) when (images.Count > 0 && step == 0)
            {
                throw LlmProviderException.WithImageHint(ex);
            }
            inTokens += response.Usage?.InputTokens ?? 0;
            outTokens += response.Usage?.OutputTokens ?? 0;

            if (response.ToolCalls.Count == 0)
                return new AskResponse(response.Text ?? "（沒有回應）", visual, steps, llm.DisplayName, inTokens, outTokens);

            // Agent 模式：要改報表就交給報表設計流程（前端會接著執行並套用）
            if (request.AllowEdit && response.ToolCalls.FirstOrDefault(c => c.Name == EditTool) is { } edit)
            {
                var instruction = edit.Arguments["instruction"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(instruction)) instruction = request.Question;
                steps.Add(new AgentStep(EditTool, "修改報表：" + FusionJson.Truncate(instruction, 80), false, 0));
                return new AskResponse(response.Text ?? "", visual, steps, llm.DisplayName, inTokens, outTokens, instruction);
            }

            messages.Add(LlmMessage.FromResponse(response));
            foreach (var call in response.ToolCalls)
            {
                var sw = Stopwatch.StartNew();
                string result;
                var isError = false;
                try
                {
                    (result, var shown) = await ExecuteToolAsync(call, catalog, request, settings.General.MaxRowsPerVisual, ct, locked, scope);
                    if (shown is not null) visual = shown;
                    steps.Add(new AgentStep(call.Name, StepSummary(call, scope is not null), false, sw.ElapsedMilliseconds));
                }
                catch (Exception ex) when (ex is ToolInputException or JsonException or KeyNotFoundException)
                {
                    isError = true;
                    result = "錯誤：" + ex.Message;
                    steps.Add(new AgentStep(call.Name, StepSummary(call, scope is not null) + " → " + ex.Message, true, sw.ElapsedMilliseconds));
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

    private async Task<(string Result, AskVisual? Visual)> ExecuteToolAsync(LlmToolCall call, Abstractions.Catalog catalog, AskRequest request, int maxRows, CancellationToken ct, AskLock? locked = null, ReportSpec? scope = null)
    {
        // 限定範圍時一律用報表自己的資料集（模型給的 datasets 不採用），不能查報表以外的資料
        scope ??= locked?.Report;
        List<DatasetSpec> Datasets(JsonObject a) => scope is null ? CheckSamples(ParseDatasets(a), request.Report) : [.. scope.Datasets];
        var args = call.Arguments;
        // 沿用報表目前的參數值與衍生表，讓追問的查詢和畫面上看到的是同一份資料
        var views = request.Report?.Views ?? [];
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
                var datasets = Datasets(args);
                var sql = Required(args, "sql");
                if (!SqlGuard.IsSingleSelect(sql)) throw new ToolInputException("sql 只能是單一 SELECT / WITH。");
                var (result, infos) = await executor.QueryAsync(new AdHocQuery(datasets, sql, request.Parameters, views), maxRows, ct);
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
                var datasets = Datasets(args);
                var widget = FusionJson.Deserialize<WidgetSpec>(args["visual"])
                             ?? throw new ToolInputException("缺少 visual。");
                if (string.IsNullOrWhiteSpace(widget.Id)) widget.Id = "qa-" + Guid.NewGuid().ToString("N")[..6];
                if (widget.Height <= 0) widget.Height = 4;
                if (widget.Type is WidgetType.Slicer or WidgetType.Text) throw new ToolInputException("show_visual 不支援 slicer 與 text。");
                var isHtml = widget.Type == WidgetType.Html;
                if (isHtml && string.IsNullOrWhiteSpace(widget.Html)) throw new ToolInputException("type = html 時必須提供 html 範本。");
                if (!(isHtml && string.IsNullOrWhiteSpace(widget.Sql)) && (string.IsNullOrWhiteSpace(widget.Sql) || !SqlGuard.IsSingleSelect(widget.Sql)))
                    throw new ToolInputException("visual.sql 必須是單一 SELECT / WITH。");

                QueryResult result = new(widget.Id, [], [], false, null);
                if (!string.IsNullOrWhiteSpace(widget.Sql))
                {
                    (result, _) = await executor.QueryAsync(new AdHocQuery(datasets, widget.Sql, request.Parameters, views), maxRows, ct);
                    if (result.Error is not null) throw new ToolInputException("圖表 SQL 執行失敗：" + result.Error);
                }
                var visualResult = new VisualResult(widget.Id, result.Columns, result.Rows, result.Truncated, null);
                if (isHtml)
                {
                    var rendered = HtmlTemplate.Render(widget.Html!, result.Rows);
                    visualResult = visualResult with { Html = HtmlTemplate.Document(rendered.Html, request.Report?.Theme) };
                    if (rendered.Warnings.Count > 0)
                        return ($"HTML 區塊已顯示，但範本有問題：{string.Join("；", rendered.Warnings)}。請修正後重新呼叫 show_visual。", new AskVisual(widget, datasets, visualResult));
                }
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

    /// <summary>鎖定時 datasets 一律是報表自己的：步驟不顯示模型要求的來源，以免誤會查了別的資料。</summary>
    private static string StepSummary(LlmToolCall call, bool scoped) =>
        scoped && call.Name is "run_query" or "show_visual" ? (call.Name == "run_query" ? "查詢這份報表的資料" : "製作圖表（這份報表的資料）") : Summarize(call);

    private static string Summarize(LlmToolCall call) => call.Name switch
    {
        "get_dataset_details" => $"查看資料集 {call.Arguments["source"]}/{call.Arguments["dataset"]}",
        "run_query" => "查詢 " + string.Join(" + ", (call.Arguments["datasets"] as JsonArray ?? [])
            .Select(d => $"{d?["source"]}:{d?["tool"]}")),
        "show_visual" => "產生圖表：" + call.Arguments["visual"]?["title"],
        _ => call.Name,
    };

    /// <summary>使用者選取的內容：問題通常就是針對這裡，回答要先扣住它。</summary>
    internal static string FocusContext(AskFocus? focus)
    {
        if (focus is null) return "";
        var hasVisuals = focus.Visuals is { Count: > 0 };
        if (!hasVisuals && focus.Point is null && string.IsNullOrWhiteSpace(focus.SelectedText)) return "";

        var sb = new System.Text.StringBuilder("\n# 使用者目前聚焦的內容（這次的問題針對這裡）\n");
        if (!string.IsNullOrWhiteSpace(focus.PageName)) sb.AppendLine($"- 頁面：{focus.PageName}");
        if (focus.Filters is { Count: > 0 }) sb.AppendLine($"- 目前生效的篩選：{string.Join("；", focus.Filters)}（畫面上的數字已套用；重新查詢時請在 SQL 加上相同條件）");
        foreach (var v in focus.Visuals ?? [])
        {
            sb.AppendLine($"\n## 視覺效果「{v.Title}」（{v.Type}{(v.X is null ? "" : $"，X = {v.X}")}{(v.Y is { Count: > 0 } ? $"，Y = {string.Join(", ", v.Y)}" : "")}）");
            sb.AppendLine("SQL：");
            sb.AppendLine("```sql\n" + FusionJson.Truncate(v.Sql, 3000) + "\n```");
            if (v.Rows is { Count: > 0 })
            {
                var more = v.TotalRows is int total && total > v.Rows.Count ? $"（共 {total} 列，以下是前 {v.Rows.Count} 列）" : "";
                sb.AppendLine($"畫面上的結果{more}，欄位 {string.Join(", ", v.Columns ?? [])}：");
                sb.AppendLine("```json\n" + FusionJson.Truncate(FusionJson.Serialize(v.Rows), 6000) + "\n```");
            }
        }
        if (focus.Point is { } p)
            sb.AppendLine($"\n- 使用者點選的資料點：類別「{p.Category}」{(p.Series is null ? "" : $"、數列「{p.Series}」")}、值 {p.Value?.ToJsonString()}");
        if (!string.IsNullOrWhiteSpace(focus.SelectedText))
            sb.AppendLine($"\n- 使用者反白的文字：「{FusionJson.Truncate(focus.SelectedText!, 500)}」");
        sb.AppendLine("""

回答方式：先直接回應聚焦的內容（例如解釋這個點為什麼高或低、這段文字代表什麼）。
需要更細的資料（下鑽、拆解、和前期比較）時，用 run_query 以同樣的 datasets 加上條件或維度重新查詢，數字以查詢結果為準；
畫面上的結果可以直接引用，不必重查。適合用圖呈現時呼叫 show_visual。
""");
        return sb.ToString();
    }

    private static string BuildSystemPrompt(Abstractions.Catalog catalog, ReportSpec? report, AskFocus? focus, IReadOnlyDictionary<string, JsonNode?>? parameters)
    {
        var reportContext = report is null ? "" :
            $"\n# 使用者目前開啟的報表（可沿用其中的 datasets；衍生表 views 可以直接在 SQL 中查詢）\n```json\n{FusionJson.Truncate(FusionJson.Serialize(new { report.Title, report.Datasets, report.Views, report.Parameters, currentParameterValues = parameters }), 8000)}\n```\n";
        reportContext += FocusContext(focus);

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
- show_visual 的 visual.type 可為 {{{SpecSchema.VisualTypes}}}（不含 slicer、text）。
- 使用者要求用 HTML（「用 html」「HTML 區塊」等）呈現時，show_visual 必須用 type = html，填 html 範本（語法見 visual 的 html 說明），不可改用 bar 等一般圖表。

# 可用資料（目錄）
{{{CatalogService.Describe(catalog, includeSamples: true)}}}
{{{reportContext}}}
""";
    }

    /// <summary>
    /// 報表裡的 Copilot 一律只用這份報表加入的資料集（Ask / Agent 模式、聚焦詢問都一樣）；
    /// 要用其他資料，請先把資料集加進報表。報表還沒有資料集時不限定（Agent 模式會先請使用者選資料）。
    /// </summary>
    internal static ReportSpec? ReportScope(AskRequest request) =>
        request.Report is { Datasets.Count: > 0 } report ? report : null;

    /// <summary>內建範例資料只在報表本來就用到時才提供，不然 AI 會拿範例資料回答公司的問題。</summary>
    internal static Abstractions.Catalog WithoutUnusedSamples(Abstractions.Catalog catalog, ReportSpec? report)
    {
        var used = report?.Datasets.Select(d => d.Source).ToHashSet() ?? [];
        return KeepRelationships(catalog with { Sources = catalog.Sources.Where(s => !BuiltInSources.Ids.Contains(s.SourceId) || used.Contains(s.SourceId)).ToList() });
    }

    /// <summary>關聯只留兩端都還在目錄裡的，不然 AI 會從關聯說明知道（並嘗試查詢）被拿掉的資料。</summary>
    internal static Abstractions.Catalog KeepRelationships(Abstractions.Catalog catalog)
    {
        var keys = catalog.Sources.SelectMany(s => s.Datasets.Select(d => (s.SourceId, d.Key))).ToHashSet();
        return catalog with { Relationships = catalog.Relationships.Where(r => keys.Contains((r.From.Source, r.From.Dataset)) && keys.Contains((r.To.Source, r.To.Dataset))).ToList() };
    }

    private static List<DatasetSpec> CheckSamples(List<DatasetSpec> datasets, ReportSpec? report)
    {
        var used = report?.Datasets.Select(d => d.Source).ToHashSet() ?? [];
        var sample = datasets.FirstOrDefault(d => BuiltInSources.Ids.Contains(d.Source) && !used.Contains(d.Source));
        if (sample is not null)
            throw new ToolInputException($"「{sample.Source}」是內建範例資料，這份報表沒有用到，不能拿來回答。請改用報表的資料集或公司的資料來源。");
        return datasets;
    }

    private static string ScopedRules(ReportSpec report) =>
        "\n# 範圍限制\n" +
        $"- 這次只能用這份報表的資料集回答：{string.Join("、", report.Datasets.Select(d => d.Name))}（run_query / show_visual 會自動帶入這些資料集，datasets 參數會被忽略）。\n" +
        "- 問題需要報表以外的資料時，直接告訴使用者這份報表沒有那些資料，可以先把資料集加進報表；不要拿其他資料來源或範例資料回答。\n";

    /// <summary>目錄只留這份報表用到的資料集（來源 + 工具相同）。</summary>
    private static Abstractions.Catalog OnlyReportDatasets(Abstractions.Catalog catalog, ReportSpec report)
    {
        var used = report.Datasets.Select(d => (d.Source, d.Tool)).ToHashSet();
        var sources = catalog.Sources
            .Select(s => s with { Datasets = s.Datasets.Where(d => used.Contains((d.Source, d.FetchTool))).ToList() })
            .Where(s => s.Datasets.Count > 0)
            .ToList();
        return KeepRelationships(catalog with { Sources = sources });
    }

    private const int SnapshotRowsPerVisual = 30;
    private const int SnapshotContextChars = 40_000;

    private static string LockedRules(AskLock locked)
    {
        var names = string.Join("、", locked.Report.Datasets.Select(d => d.Name));
        var rules =
            "\n\n# 唯讀問答（這次只能回答問題）\n" +
            $"- 使用者正在看已發佈的報表「{locked.Report.Title}」，只能回答和這份報表資料有關的問題，不能修改報表。\n" +
            $"- 只能使用這份報表的資料集：{names}。查詢時 datasets 一律照報表裡的設定（名稱、來源、工具、參數都不要改），SQL 只能查這些資料表與衍生表。\n" +
            "- 和這份報表無關的問題（其他系統的資料、一般知識、程式碼…）請禮貌說明只能回答這份報表的資料。\n";
        if (locked.Snapshot is not { } snap) return rules;

        // 快照：給模型發佈當時的結果，不能再查詢
        var widgets = locked.Report.AllWidgets.GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.First());
        var sb = new System.Text.StringBuilder();
        foreach (var (pageId, run) in snap.Pages)
        {
            var page = locked.Report.Pages.FirstOrDefault(p => p.Id == pageId);
            foreach (var v in run.Visuals)
            {
                if (v.Error is not null || v.Rows.Count == 0) continue;
                var title = widgets.TryGetValue(v.Id, out var w) ? w.Title ?? w.Id : v.Id;
                sb.Append($"\n## {page?.Name ?? pageId} / {title}（{v.Rows.Count} 列{(v.Rows.Count > SnapshotRowsPerVisual ? $"，只列前 {SnapshotRowsPerVisual} 列" : "")}）\n");
                sb.Append(string.Join(", ", v.Columns.Select(c => c.Name))).Append('\n');
                foreach (var row in v.Rows.Take(SnapshotRowsPerVisual)) sb.Append(row.ToJsonString()).Append('\n');
                if (sb.Length > SnapshotContextChars) break;
            }
            if (sb.Length > SnapshotContextChars) break;
        }
        return rules +
            $"- 這是 {snap.PublishedAt.ToLocalTime():yyyy-MM-dd HH:mm} 發佈的快照（固定結果），沒有查詢工具：只能根據下面的資料回答，資料裡沒有的就說明快照裡沒有。\n\n# 快照資料\n" +
            FusionJson.Truncate(sb.ToString(), SnapshotContextChars);
    }

    private const string EditTool = "edit_report";

    private const string EditRules = """

## 修改報表（Agent 模式）
使用者要求建立、新增、刪除、修改報表內容時（例如「加一張各區營收的圖」「把這張改成熱力圖」「換深色主題」「新增一頁」「改標題」），
不要用 show_visual 代替，直接呼叫 edit_report，把需求完整寫進 instruction：要改哪個視覺效果（用標題稱呼）、改成什麼、資料怎麼算。
使用者聚焦的視覺效果就是要修改的對象。只是問資料、要解釋或分析時，照一般方式查詢與回答，不要呼叫 edit_report。
""";

    private static IReadOnlyList<LlmToolDefinition> Tools(bool allowEdit = false)
    {
        var datasetsSchema = new JsonObject { ["type"] = "array", ["items"] = SpecSchema.Dataset(), ["description"] = "要載入 DuckDB 的資料集" };
        IReadOnlyList<LlmToolDefinition> edit = allowEdit
            ? [new(EditTool, "使用者要建立或修改報表時呼叫：把需求交給報表設計流程，系統會產生新的報表規格、試跑後套用到畫面。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["instruction"] = new JsonObject { ["type"] = "string", ["description"] = "完整的修改需求（繁體中文），包含要改的視覺效果標題、改成什麼、資料怎麼算" },
                    },
                    ["required"] = new JsonArray("instruction"),
                })]
            : [];
        return
        [
            .. edit,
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
