using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Ai;

/// <param name="Html">目前的範本（空白 = 從頭寫一個）。</param>
/// <param name="Instruction">使用者想怎麼改，例如「改成三欄、數字加上漲跌箭頭」。</param>
/// <param name="Columns">查詢結果的欄位（範本只能用這些）。</param>
/// <param name="Rows">查詢結果（只取前幾列給 AI 參考，並用來檢查範本）。</param>
public sealed record EditHtmlRequest(
    string? Html, string Instruction, IReadOnlyList<ColumnInfo>? Columns, IReadOnlyList<JsonObject>? Rows,
    ReportTheme? Theme = null, string? Title = null, IReadOnlyList<string>? Images = null);

public sealed record EditHtmlResult(string Html, string? Summary, IReadOnlyList<string> Warnings, string Model);

/// <summary>
/// 用一句話請 AI 修改 HTML 區塊的範本。AI 只交回新的範本；後端用實際資料試套，
/// 有找不到的欄位或用了 script 就把問題回饋給 AI 修正（最多 3 次）。
/// </summary>
public sealed class HtmlAssistService(ILlmClientFactory llmFactory, ILogger<HtmlAssistService> logger)
{
    private const string SubmitTool = "submit_html";
    private const int MaxAttempts = 3;
    private const int SampleRows = 8;

    public async Task<EditHtmlResult> EditAsync(EditHtmlRequest request, CancellationToken ct)
    {
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var images = LlmImage.Parse(request.Images);
        var rows = request.Rows ?? [];
        var columns = request.Columns ?? [];

        var system = $$$"""
你是 FusionBI 的 HTML 區塊設計師。使用者會給你目前的範本與修改需求，你要呼叫 {{{SubmitTool}}} 交回「完整的新範本」。

## 範本語法
{{{SpecSchema.HtmlHelp}}}

## 規則
- 只能用下面列出的欄位（大小寫、中文要完全一致）；不要捏造欄位或寫死數字，數字一律用 {{欄位}} 或彙總語法帶入。
- 不可以用 <script>、onclick 等事件屬性或外部 CSS / 字型（區塊在沙箱中顯示，會被擋掉）。需要樣式就用內建 class、style 屬性或 <style>。
- 顏色優先用報表主題變數 var(--fb-accent)、var(--fb-text)、var(--fb-card)、var(--fb-c1)…，換主題時才會跟著變。
- 沒有要求改的部分盡量保留；需求不清楚時做最合理的解讀，不要反問。
- 文字用繁體中文。summary 用一句話說明你改了什麼。
""";

        var sample = rows.Take(SampleRows).ToList();
        var prompt = $$$"""
## 區塊標題
{{{(string.IsNullOrWhiteSpace(request.Title) ? "（未命名）" : request.Title)}}}

## 查詢結果欄位
{{{(columns.Count == 0 ? "（沒有資料，範本只能放文字）" : string.Join("、", columns.Select(c => $"{c.Name}（{c.Type}）")))}}}
共 {{{rows.Count}}} 列，前 {{{sample.Count}}} 列：
```json
{{{FusionJson.Serialize(sample, indented: false)}}}
```

## 目前的範本
```html
{{{(string.IsNullOrWhiteSpace(request.Html) ? "（空白，請從頭設計）" : request.Html)}}}
```

## 修改需求
{{{request.Instruction}}}{{{(images.Count > 0 ? $"\n\n（附上 {images.Count} 張參考圖片，請仿照它的版面與配色。）" : "")}}}
""";

        var messages = new List<LlmMessage> { LlmMessage.User(prompt, images) };
        var tool = new LlmToolDefinition(SubmitTool, "交回完整的新 HTML 範本。", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["html"] = new JsonObject { ["type"] = "string", ["description"] = "完整的新範本（不是片段或差異）" },
                ["summary"] = new JsonObject { ["type"] = "string", ["description"] = "一句話說明改了什麼（繁體中文）" },
            },
            ["required"] = new JsonArray("html", "summary"),
        });

        string? best = null, summary = null;
        IReadOnlyList<string> problems = [];
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            LlmResponse response;
            try
            {
                response = await llm.CompleteAsync(new LlmRequest(system, messages, [tool], ForceTool: SubmitTool), ct);
            }
            catch (LlmProviderException ex) when (images.Count > 0 && attempt == 1)
            {
                throw LlmProviderException.WithImageHint(ex);
            }
            var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool)
                       ?? throw new LlmProviderException("模型沒有回傳範本。" + LlmHint.NoToolCall(response));
            messages.Add(LlmMessage.FromResponse(response, [call]));

            var html = call.Arguments["html"]?.GetValue<string>() ?? "";
            summary = call.Arguments["summary"]?.GetValue<string>();
            problems = Check(html, rows);
            if (!string.IsNullOrWhiteSpace(html)) best = html;
            if (problems.Count == 0 && best is not null) return new EditHtmlResult(best, summary, [], llm.DisplayName);

            logger.LogInformation("HTML 範本第 {Attempt} 次有 {Count} 個問題", attempt, problems.Count);
            messages.Add(LlmMessage.ToolResult(call.Id, "範本有以下問題，請修正後重新呼叫 " + SubmitTool + "：\n- " + string.Join("\n- ", problems), isError: true));
        }

        return best is null
            ? throw new LlmProviderException("AI 無法產生範本：" + string.Join("；", problems))
            : new EditHtmlResult(best, summary, problems, llm.DisplayName);
    }

    /// <summary>用實際資料試套範本，找出 AI 需要修正的地方。</summary>
    internal static IReadOnlyList<string> Check(string html, IReadOnlyList<JsonObject> rows)
    {
        if (string.IsNullOrWhiteSpace(html)) return ["範本是空的。"];
        var problems = new List<string>();
        if (System.Text.RegularExpressions.Regex.IsMatch(html, @"<script\b|\son[a-z]+\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            problems.Add("不能使用 <script> 或 onclick 這類事件屬性。");
        problems.AddRange(HtmlTemplate.Render(html, rows).Warnings);
        return problems;
    }
}
