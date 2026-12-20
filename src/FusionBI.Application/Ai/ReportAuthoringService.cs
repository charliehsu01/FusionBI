using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Ai;

/// <param name="Images">選填：參考的報表樣式截圖（data URL，最多 4 張）。</param>
public sealed record GenerateReportRequest(string Prompt, ReportSpec? BaseSpec, IReadOnlyList<string>? Images = null);

public sealed record GenerateReportResult(ReportSpec Spec, IReadOnlyList<string> Warnings, int Attempts, string Model);

/// <summary>
/// 自然語言 → 報表規格。LLM 透過強制呼叫 submit_report 工具回傳結構化規格；
/// 後端驗證並試跑，有錯就把錯誤回饋給模型修正。
/// </summary>
public sealed partial class ReportAuthoringService(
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
        var images = LlmImage.Parse(request.Images);
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var catalog = await catalogService.GetAsync(false, ct);
        // 使用者已先選好資料集時：AI 只能用這些資料集組報表（目錄也只描述這些，省 token）
        var chosen = request.BaseSpec?.Datasets.Count > 0 ? request.BaseSpec.Datasets : null;
        if (chosen is not null) catalog = RestrictTo(catalog, chosen);
        var sources = (await settingsStore.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var pathNote = await DataPathNoteAsync(request.BaseSpec, ct);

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
- 使用者要求自由排版、圖文說明、KPI 卡片組、排行榜或狀態燈號時，可用 type = html（填 html 範本，語法見 widget schema 的 html 說明）。
- 使用者明確要求用 HTML（「用 html」「HTML 區塊」「網頁版面」等）時，相關的內容**必須**用 type = html 呈現，不可改用 bar、kpi、table 等一般視覺效果：
  長條與排名用 bar + {{pct}}，直條用 cols，數字卡用 card kpi，明細用 table 標籤。只有折線趨勢、散佈圖這類 HTML 做不到的，才用一般圖表並在標題註明。
- 兩個類別交叉比較（地區×月份、星期×時段）用 type = heatmap；專案時程、排程、工作起訖用 type = gantt。這兩種填 roles 與 options（見 widget schema 的 roles 說明），
  除非使用者明確要求 HTML，不要用 html 的 heat 格子或 timeline 代替。
- 需要段落標題、分區標籤或註解文字時用 type = text（width 12、height 1，填 text 與 textStyle，不需要 SQL）。
- 一般 3–8 個視覺效果；需求明顯分主題時可拆成多個 pages。
- 頁面與視覺效果標題、參數 label 使用繁體中文。
- 修改報表時保留既有的 theme，除非使用者要求改樣式或附了新的參考圖片。
{{{(images.Count > 0 ? SpecSchema.StyleRules : "")}}}
{{{(chosen is null ? "" : "## 資料集限制\n使用者已經先選好這份報表要用的資料集（見下方目前規格的 datasets）。只能使用這些資料集，不可新增或改用其他 MCP tool；保留它們的 name、source、tool 與 args。若需求無法只用這些資料完成，在標題或說明中註明缺少的資料。\n")}}}
# 可用資料（目錄）
{{{CatalogService.Describe(catalog, includeSamples: true)}}}
{{{pathNote}}}
""";

        var messages = new List<LlmMessage>();
        if (request.BaseSpec is not null)
        {
            messages.Add(LlmMessage.User(
                "這是目前的報表規格，請依我的需求修改並提交完整規格（保留 id 與未提到的部分）：\n```json\n" +
                FusionJson.Serialize(request.BaseSpec, indented: true) + "\n```\n\n修改需求：" + request.Prompt + ImageNote(images), images));
        }
        else
        {
            messages.Add(LlmMessage.User(request.Prompt + ImageNote(images), images));
        }

        var tools = new[] { new LlmToolDefinition(SubmitTool, "提交完整的報表規格。", SpecSchema.Report()) };
        ReportSpec? best = null;
        IReadOnlyList<string> problems = [];

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            LlmResponse response;
            try
            {
                response = await llm.CompleteAsync(new LlmRequest(system, messages, tools, ForceTool: SubmitTool), ct);
            }
            catch (LlmProviderException ex) when (images.Count > 0 && attempt == 1)
            {
                throw LlmProviderException.WithImageHint(ex);
            }
            var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool)
                       ?? throw new LlmProviderException("模型沒有回傳報表規格。" + response.Text);
            messages.Add(LlmMessage.Assistant(response.Text, [call]));

            ReportSpec? spec = null;
            try
            {
                spec = Normalize(FusionJson.Deserialize<ReportSpec>(call.Arguments) ?? throw new JsonException("空的規格"), request.BaseSpec);
                problems = await CheckAsync(spec, sources, ct);
                if (WantsHtml(request.Prompt) && HtmlProblem(spec, request.BaseSpec) is { } htmlProblem)
                    problems = [.. problems, htmlProblem];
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

    /// <summary>使用者是否明確要求用 HTML 區塊。</summary>
    internal static bool WantsHtml(string prompt) => HtmlIntent().IsMatch(prompt ?? "");

    [System.Text.RegularExpressions.GeneratedRegex(@"html|網頁版面|網頁樣式|HTML", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex HtmlIntent();

    /// <summary>
    /// 使用者要求 HTML，但 AI 交回的規格沒有用（或沒有新增、修改任何）HTML 區塊時，回傳要 AI 修正的問題。
    /// </summary>
    internal static string? HtmlProblem(ReportSpec spec, ReportSpec? baseSpec)
    {
        static List<string> Templates(ReportSpec? s) =>
            s?.AllWidgets.Where(w => w.Type == WidgetType.Html).Select(w => w.Html ?? "").ToList() ?? [];
        var now = Templates(spec);
        if (now.Count == 0)
            return "使用者要求用 HTML 區塊呈現，但規格中沒有任何 type = html 的視覺效果。請把相關內容改用 type = html（長條用 bar + {{pct}}、直條用 cols、數字卡用 card kpi），不要用 bar 等一般圖表代替。";
        var before = Templates(baseSpec);
        if (baseSpec is not null && now.Count <= before.Count && now.All(before.Contains))
            return "使用者要求用 HTML 區塊呈現，但規格中的 HTML 區塊和原本完全相同。請依需求新增或修改 type = html 的視覺效果。";
        return null;
    }

    private static string ImageNote(IReadOnlyList<LlmImage> images) =>
        images.Count == 0 ? "" : $"\n\n（附上 {images.Count} 張參考圖片：請依圖片的版面、圖表類型與配色設計報表，並填入 theme。）";

    /// <summary>驗證 + 試跑（抓 tool 參數錯誤與 SQL 錯誤）。</summary>
    private async Task<IReadOnlyList<string>> CheckAsync(ReportSpec spec, ISet<string> sources, CancellationToken ct)
    {
        var errors = SpecValidator.Validate(spec, sources).ToList();
        if (errors.Count > 0) return errors;

        var run = await executor.RunAsync(spec, new RunOptions(), ct);
        errors.AddRange(run.Datasets.Where(d => d.Error is not null).Select(d => $"dataset「{d.Name}」取資料失敗：{d.Error}"));
        errors.AddRange(run.Visuals.Where(v => v.Error is not null).Select(v => $"視覺效果「{v.Id}」執行錯誤：{v.Error}"));
        errors.AddRange(run.Datasets.Where(d => d.Error is null && d.RowCount == 0).Select(d => $"dataset「{d.Name}」沒有任何資料，請確認參數與篩選。"));
        errors.AddRange(HtmlTemplateProblems(spec, run.Visuals));
        return errors;
    }

    /// <summary>HTML 區塊：用試跑的資料實際套一次範本，找出不存在的欄位、script 等問題（AI 改壞範本時會被退回修正）。</summary>
    internal static IEnumerable<string> HtmlTemplateProblems(ReportSpec spec, IReadOnlyList<VisualResult> visuals)
    {
        var byId = visuals.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var w in spec.AllWidgets.Where(w => w.Type == WidgetType.Html && !string.IsNullOrWhiteSpace(w.Html)))
        {
            if (byId.TryGetValue(w.Id, out var v) && v.Error is not null) continue; // SQL 錯誤已經另外回報
            var problems = HtmlAssistService.Check(w.Html!, v?.Rows ?? []);
            if (problems.Count > 0)
                yield return $"HTML 區塊「{w.Id}」的範本有問題：{string.Join("；", problems)}（{{{{欄位}}}} 要用 SQL 輸出欄位的別名）";
        }
    }

    private static Abstractions.Catalog RestrictTo(Abstractions.Catalog catalog, IReadOnlyList<DatasetSpec> chosen) => catalog with
    {
        Sources = catalog.Sources
            .Select(s => s with { Datasets = s.Datasets.Where(d => chosen.Any(c => c.Source == d.Source && c.Tool == d.FetchTool)).ToList() })
            .Where(s => s.Datasets.Count > 0)
            .ToList(),
    };

    /// <summary>
    /// 使用者指定了資料位置的 dataset：目錄裡的欄位是「自動」那一層的，對它不準。
    /// 實際跑一次取出真正的欄位與幾筆範例，讓 AI 以這裡為準。
    /// </summary>
    private async Task<string> DataPathNoteAsync(ReportSpec? baseSpec, CancellationToken ct)
    {
        var withPath = baseSpec?.Datasets.Where(d => !string.IsNullOrWhiteSpace(d.DataPath)).ToList() ?? [];
        if (withPath.Count == 0) return "";
        var sb = new System.Text.StringBuilder("\n## 指定了資料位置的資料表（欄位以這裡為準，不要用目錄裡同一個 tool 的欄位）\n");
        foreach (var d in withPath)
        {
            try
            {
                var (result, _) = await executor.QueryAsync(new AdHocQuery([d], $"SELECT * FROM \"{d.Name.Replace("\"", "\"\"")}\" LIMIT 3"), 3, ct);
                if (result.Error is not null) { sb.Append($"- {d.Name}（資料位置 {d.DataPath}）：目前取不到資料（{result.Error}）\n"); continue; }
                sb.Append($"- {d.Name}（資料位置 {d.DataPath}）欄位：{string.Join("、", result.Columns.Select(c => $"{c.Name}（{c.Type}）"))}\n");
                if (result.Rows.Count > 0) sb.Append($"  範例：{FusionJson.Serialize(result.Rows)}\n");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                sb.Append($"- {d.Name}（資料位置 {d.DataPath}）：目前取不到資料（{ex.Message}）\n");
            }
        }
        sb.Append("修改報表時保留這些 dataset 的 dataPath。\n");
        return sb.ToString();
    }

    private static ReportSpec Normalize(ReportSpec spec, ReportSpec? baseSpec)
    {
        spec.Version = ReportSpec.CurrentVersion;
        // AI 改報表時常把 dataPath 漏掉：同一個 dataset（名稱、來源、tool 相同）沿用原本的資料位置
        if (baseSpec is not null)
            foreach (var d in spec.Datasets.Where(d => string.IsNullOrWhiteSpace(d.DataPath)))
                d.DataPath = baseSpec.Datasets.FirstOrDefault(b => b.Name == d.Name && b.Source == d.Source && b.Tool == d.Tool)?.DataPath;
        if (baseSpec is not null && string.IsNullOrWhiteSpace(spec.Id)) spec.Id = baseSpec.Id;
        spec.Id = (spec.Id ?? "").Trim().ToLowerInvariant();
        // AI 沒提到主題時沿用原本的主題（修改內容不應該把樣式洗掉）
        if (spec.Theme?.IsEmpty == true) spec.Theme = null;
        spec.Theme ??= baseSpec?.Theme;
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
