using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Ai;

/// <param name="BaseSpec">目前的報表（含使用者選好的資料集）；新增頁面時用來知道已經有哪些頁。</param>
/// <param name="PageId">選填：新增頁面時，要產生內容的那一頁。</param>
/// <param name="Images">選填：參考的報表樣式截圖（data URL，最多 4 張）。</param>
public sealed record RefineBriefRequest(
    string? Audience, string? Purpose, string? Description, string? LayoutId, ReportSpec? BaseSpec, string? PageId = null,
    IReadOnlyList<string>? Images = null);

/// <param name="Title">建議的報表（或頁面）標題。</param>
/// <param name="Prompt">優化後的需求：交給報表產生器的完整指示，使用者可以再修改。</param>
public sealed record RefinedBrief(string Title, string Prompt, string Model);

/// <summary>
/// 提示詞優化：把使用者填的「對象、目的、說明、風格」配合實際可用的資料欄位，
/// 整理成一份具體、可執行的報表需求（要回答哪些問題、用哪些欄位做哪些指標與圖）。
/// </summary>
public sealed class BriefService(ILlmClientFactory llmFactory, CatalogService catalogService)
{
    private const string SubmitTool = "submit_brief";

    public async Task<RefinedBrief> RefineAsync(RefineBriefRequest request, CancellationToken ct)
    {
        var images = LlmImage.Parse(request.Images);
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var catalog = await catalogService.GetAsync(false, ct);
        var chosen = request.BaseSpec?.Datasets ?? [];
        if (chosen.Count > 0)
        {
            catalog = catalog with
            {
                Sources = catalog.Sources
                    .Select(s => s with { Datasets = s.Datasets.Where(d => chosen.Any(c => c.Source == d.Source && c.Tool == d.FetchTool)).ToList() })
                    .Where(s => s.Datasets.Count > 0)
                    .ToList(),
            };
        }
        var layout = ReportLayouts.Find(request.LayoutId);
        var page = request.PageId is null ? null : request.BaseSpec?.Pages.FirstOrDefault(p => p.Id == request.PageId);
        var otherPages = request.BaseSpec?.Pages.Where(p => p.Id != request.PageId && p.Widgets.Count > 0).ToList() ?? [];

        var system = $$$"""
你是資深的商業分析顧問，負責在製作報表之前，把使用者的需求整理成一份「報表製作指示」，然後呼叫 {{{SubmitTool}}} 提交。
這份指示會直接交給報表產生器（另一個 AI）執行，也會給使用者確認、修改。

## 指示要包含（用繁體中文、條列、具體，總長 300–700 字）
1. **對象與目的**：一句話重述這份{{{(page is null ? "報表" : "頁面")}}}給誰看、要幫他們做什麼決定。
2. **要回答的問題**：3–5 個具體問題，依重要性排序。
3. **關鍵指標（KPI）**：3–4 個，寫出計算方式（用下面資料中實際存在的欄位與彙總，例如「營收 = SUM(amount)」），以及期間。
4. **視覺效果**：每一個寫成「圖表類型｜回答哪個問題｜維度欄位 × 指標」，依版面由上到下排列。
5. **篩選與參數**：需要讓讀者挑選的條件（日期區間、區域…），沒有就寫「無」。
6. **頁面安排**：{{{(page is null ? "一頁或多頁、每頁的主題" : "這一頁的名稱與主題（不要重複其他頁已經有的內容）")}}}。
7. **呈現重點**：標題怎麼寫出結論、哪些數字要特別強調、排序與筆數。

## 原則
- 只能使用下面「可用資料」裡真的存在的欄位；資料做不到的需求，在指示最後用「資料限制：」說明，不要捏造。
- 使用者沒寫清楚的地方，依對象與目的做最合理的假設並寫進指示，不要反問。
- 不要寫 SQL，也不要寫 JSON；寫給人看得懂、產生器照做就對的指示。
- title：簡短的{{{(page is null ? "報表" : "頁面")}}}名稱（4–14 字）。

{{{(layout is null
    ? "## 版面\n使用者沒有指定版面風格：由產生器自由編排，但要豐富、對齊、重點明顯（KPI 在上、主圖最大、明細最後）。"
    : $"## 版面風格：{layout.Name}\n{layout.Description}\n視覺效果要依序對應這些位置（類型與用途），在第 4 點逐一寫出每個位置放什麼：\n{ReportLayouts.Describe(layout)}")}}}

# 可用資料
{{{CatalogService.Describe(catalog, includeSamples: true)}}}
""";

        var user = $"""
報告對象：{Or(request.Audience, "（未填）")}
報告目的：{Or(request.Purpose, "（未填）")}
報告說明：{Or(request.Description, "（未填）")}
""";
        if (page is not null)
            user += $"\n要製作的是報表「{request.BaseSpec!.Title}」中的新頁面（目前名稱「{page.Name}」）。";
        if (images.Count > 0)
            user += "\n\n" + ImageNote(images.Count, layout is not null);
        if (otherPages.Count > 0)
            user += "\n報表已經有這些頁面（不要重複）：" + string.Join("；", otherPages.Select(p => $"{p.Name}（{string.Join("、", p.Widgets.Select(w => w.Title).Where(t => !string.IsNullOrWhiteSpace(t)).Take(8))}）"));

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["title"] = new JsonObject { ["type"] = "string", ["description"] = "報表或頁面名稱（繁體中文，4–14 字）" },
                ["prompt"] = new JsonObject { ["type"] = "string", ["description"] = "完整的報表製作指示（Markdown 條列）" },
            },
            ["required"] = new JsonArray("title", "prompt"),
        };
        LlmResponse response;
        try
        {
            response = await llm.CompleteAsync(new LlmRequest(system, [LlmMessage.User(user, images)],
                [new LlmToolDefinition(SubmitTool, "提交整理好的報表製作指示。", schema)], ForceTool: SubmitTool), ct);
        }
        catch (LlmProviderException ex) when (images.Count > 0)
        {
            throw LlmProviderException.WithImageHint(ex);
        }
        var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool)
                   ?? throw new LlmProviderException("模型沒有回傳整理好的需求。" + LlmHint.NoToolCall(response));
        var title = call.Arguments["title"]?.ToString()?.Trim();
        var prompt = call.Arguments["prompt"]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(prompt)) throw new LlmProviderException("模型回傳的需求是空的，請再試一次。");
        return new RefinedBrief(string.IsNullOrWhiteSpace(title) ? (page?.Name ?? "新報表") : title, prompt, llm.DisplayName);
    }

    /// <summary>整理需求時看參考圖：把看到的樣式寫成文字，讓產生器（與使用者）都知道要照什麼做。</summary>
    internal static string ImageNote(int count, bool hasLayout) => $"""
使用者附了 {count} 張參考圖片（喜歡的報表樣式）。請仔細看圖，在指示最後加一段「**參考圖片樣式**」，具體寫出：
{(hasLayout
    ? "- 版面已由上面的版面風格決定，圖片只參考樣式，不要改變版面的位置與數量。"
    : "- 版面：由上到下每一列放什麼（例如「上方一排 4 張 KPI 卡、中間左大右小兩張圖、下方明細表」），視覺效果清單（第 4 點）要照這個排列。")}
- 配色：背景、卡片、文字與強調色（用 #RRGGBB 估計），以及圖表用色。
- 元件樣式：KPI 卡的樣子（圖示、漲跌標籤、趨勢小圖）、是否有排行條、儀表、甜甜圈、平滑面積圖等。
- 只學樣式：數字、指標與標題一律來自使用者的資料，不要照抄圖上的數字或公司名稱。
""";

    private static string Or(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
}
