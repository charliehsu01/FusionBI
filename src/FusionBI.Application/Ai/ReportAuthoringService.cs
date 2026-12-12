using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Ai;

public sealed record GenerateReportRequest(string Prompt, ReportSpec? BaseSpec);

public sealed record GenerateReportResult(ReportSpec Spec, IReadOnlyList<string> Warnings, int Attempts, string Model);

/// <summary>
/// 自然語言 → 報表規格。LLM 透過強制呼叫 submit_report 工具回傳結構化規格；
/// 後端驗證並試跑，有錯就把錯誤回饋給模型修正。
/// </summary>
public sealed class ReportAuthoringService(
    ILlmClientFactory llmFactory,
    CatalogService catalogService,
    ReportExecutionService executor,
    ISettingsStore settingsStore,
    ILogger<ReportAuthoringService> logger)
{
    private const int MaxAttempts = 3;
    private const string SubmitTool = "submit_report";

    public async Task<GenerateReportResult> GenerateAsync(GenerateReportRequest request, CancellationToken ct)
    {
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var catalog = await catalogService.GetAsync(false, ct);
        // 使用者已先選好資料集時：AI 只能用這些資料集組報表（目錄也只描述這些，省 token）
        var chosen = request.BaseSpec?.Datasets.Count > 0 ? request.BaseSpec.Datasets : null;
        if (chosen is not null) catalog = RestrictTo(catalog, chosen);
        var sources = (await settingsStore.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        var system = $$$"""
你是資深 BI 報表設計師，負責把使用者的需求轉成「報表規格」，並呼叫 {{{SubmitTool}}} 工具提交。
規格存檔後會被程式固定地執行（不再經過 AI），必須精確、可執行。

## 執行模型
1. datasets：每個 dataset 對某個資料來源呼叫一次 MCP tool，結果載入 DuckDB 成為同名資料表。
2. pages[].widgets：每個視覺效果一段 DuckDB SQL，跨來源 JOIN 在這裡完成。
3. 參數：dataset args 的字串可寫 "{{param}}"；SQL 寫 $param。

{{{SpecSchema.Rules}}}
- 版面：12 欄格線。第一列放 3–4 個 KPI（width 3, height 2），接著主要圖表（width 6 或 8, height 4），明細表放最後（width 12, height 5）。
- 有日期欄位時提供 start_date / end_date 參數；需要讓使用者挑選類別時加入 slicer（width 3, height 2，填 field）。
- 一般 3–8 個視覺效果；需求明顯分主題時可拆成多個 pages。
- 頁面與視覺效果標題、參數 label 使用繁體中文。

{{{(chosen is null ? "" : "## 資料集限制\n使用者已經先選好這份報表要用的資料集（見下方目前規格的 datasets）。只能使用這些資料集，不可新增或改用其他 MCP tool；保留它們的 name、source、tool 與 args。若需求無法只用這些資料完成，在標題或說明中註明缺少的資料。\n")}}}
# 可用資料（目錄）
{{{CatalogService.Describe(catalog, includeSamples: true)}}}
""";

        var messages = new List<LlmMessage>();
        if (request.BaseSpec is not null)
        {
            messages.Add(LlmMessage.User(
                "這是目前的報表規格，請依我的需求修改並提交完整規格（保留 id 與未提到的部分）：\n```json\n" +
                FusionJson.Serialize(request.BaseSpec, indented: true) + "\n```\n\n修改需求：" + request.Prompt));
        }
        else
        {
            messages.Add(LlmMessage.User(request.Prompt));
        }

        var tools = new[] { new LlmToolDefinition(SubmitTool, "提交完整的報表規格。", SpecSchema.Report()) };
        ReportSpec? best = null;
        IReadOnlyList<string> problems = [];

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var response = await llm.CompleteAsync(new LlmRequest(system, messages, tools, ForceTool: SubmitTool), ct);
            var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool)
                       ?? throw new LlmProviderException("模型沒有回傳報表規格。" + response.Text);
            messages.Add(LlmMessage.Assistant(response.Text, [call]));

            ReportSpec? spec = null;
            try
            {
                spec = Normalize(FusionJson.Deserialize<ReportSpec>(call.Arguments) ?? throw new JsonException("空的規格"), request.BaseSpec);
                problems = await CheckAsync(spec, sources, ct);
                if (chosen is not null)
                {
                    var extra = spec.Datasets.Where(d => !chosen.Any(c => c.Source == d.Source && c.Tool == d.Tool)).Select(d => d.Name).ToList();
                    if (extra.Count > 0) problems = [.. problems, $"只能使用使用者選定的資料集，請移除：{string.Join("、", extra)}"];
                }
            }
            catch (JsonException ex)
            {
                problems = ["規格 JSON 結構錯誤：" + ex.Message];
            }

            if (spec is not null) best = spec;
            if (problems.Count == 0 && spec is not null)
                return new GenerateReportResult(spec, [], attempt, llm.DisplayName);

            logger.LogInformation("第 {Attempt} 次產生的規格有 {Count} 個問題", attempt, problems.Count);
            messages.Add(LlmMessage.ToolResult(call.Id,
                "規格有以下問題，請修正後重新呼叫 submit_report 提交完整規格：\n- " + string.Join("\n- ", problems), isError: true));
        }

        return best is null
            ? throw new LlmProviderException("AI 無法產生有效的報表規格：" + string.Join("；", problems))
            : new GenerateReportResult(best, problems, MaxAttempts, llm.DisplayName);
    }

    /// <summary>驗證 + 試跑（抓 tool 參數錯誤與 SQL 錯誤）。</summary>
    private async Task<IReadOnlyList<string>> CheckAsync(ReportSpec spec, ISet<string> sources, CancellationToken ct)
    {
        var errors = SpecValidator.Validate(spec, sources).ToList();
        if (errors.Count > 0) return errors;

        var run = await executor.RunAsync(spec, new RunOptions(), ct);
        errors.AddRange(run.Datasets.Where(d => d.Error is not null).Select(d => $"dataset「{d.Name}」取資料失敗：{d.Error}"));
        errors.AddRange(run.Visuals.Where(v => v.Error is not null).Select(v => $"視覺效果「{v.Id}」SQL 錯誤：{v.Error}"));
        errors.AddRange(run.Datasets.Where(d => d.Error is null && d.RowCount == 0).Select(d => $"dataset「{d.Name}」沒有任何資料，請確認參數與篩選。"));
        return errors;
    }

    private static Abstractions.Catalog RestrictTo(Abstractions.Catalog catalog, IReadOnlyList<DatasetSpec> chosen) => catalog with
    {
        Sources = catalog.Sources
            .Select(s => s with { Datasets = s.Datasets.Where(d => chosen.Any(c => c.Source == d.Source && c.Tool == d.FetchTool)).ToList() })
            .Where(s => s.Datasets.Count > 0)
            .ToList(),
    };

    private static ReportSpec Normalize(ReportSpec spec, ReportSpec? baseSpec)
    {
        spec.Version = ReportSpec.CurrentVersion;
        if (baseSpec is not null && string.IsNullOrWhiteSpace(spec.Id)) spec.Id = baseSpec.Id;
        spec.Id = (spec.Id ?? "").Trim().ToLowerInvariant();
        for (var i = 0; i < spec.Pages.Count; i++)
        {
            var page = spec.Pages[i];
            if (string.IsNullOrWhiteSpace(page.Id)) page.Id = $"p{i + 1}";
            if (string.IsNullOrWhiteSpace(page.Name)) page.Name = $"第 {i + 1} 頁";
        }
        var n = 0;
        foreach (var w in spec.AllWidgets)
        {
            n++;
            if (string.IsNullOrWhiteSpace(w.Id)) w.Id = $"v{n}";
            if (w.Height <= 0) w.Height = w.Type is WidgetType.Kpi or WidgetType.Slicer ? 2 : 4;
        }
        return spec;
    }
}
