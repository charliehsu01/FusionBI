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
/// <param name="LayoutId">選填：版面風格（ReportLayouts）。指定時視覺效果依版面的位置排列。</param>
/// <param name="CurrentPageId">選填：使用者正在看的頁面；新增的內容預設放在這一頁。</param>
/// <param name="TargetPageId">選填：只產生這一頁的內容（新增頁面時），其他頁面原樣保留。</param>
/// <param name="Polish">通過驗證後再請 AI 以設計師角度美化一次（標題、副標題、KPI 樣式、配色…），多花一些時間換更好看的報表。</param>
public sealed record GenerateReportRequest(
    string Prompt, ReportSpec? BaseSpec, IReadOnlyList<string>? Images = null,
    string? LayoutId = null, string? CurrentPageId = null, string? TargetPageId = null, bool Polish = false);

/// <summary>
/// 產生報表時的一個步驟（給畫面上的任務清單用）。
/// </summary>
/// <param name="Id">步驟代號：design、check、fix-2、polish、polish-check…（同一個 id 會先 running 再 done）。</param>
/// <param name="State">running、done、failed、skipped。</param>
/// <param name="Detail">補充說明，例如「發現 2 個問題」。</param>
public sealed record GenerationStep(string Id, string Label, string State, string? Detail = null);

/// <param name="Polished">是否經過美化檢查（美化後的版本也通過驗證）。</param>
public sealed record GenerateReportResult(ReportSpec Spec, IReadOnlyList<string> Warnings, int Attempts, string Model, bool Polished = false);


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

    public async Task<GenerateReportResult> GenerateAsync(GenerateReportRequest request, CancellationToken ct, Func<GenerationStep, Task>? onStep = null)
    {
        var images = LlmImage.Parse(request.Images);
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var catalog = await catalogService.GetAsync(false, ct);
        // 使用者已先選好資料集時：AI 只能用這些資料集組報表（目錄也只描述這些，省 token）
        var chosen = request.BaseSpec?.Datasets.Count > 0 ? request.BaseSpec.Datasets : null;
        // 關聯也只留兩端都在目錄裡的（不然 AI 會從關聯說明知道報表沒加入的資料）；內建範例只有報表用到才提供
        catalog = chosen is not null ? AskService.KeepRelationships(RestrictTo(catalog, chosen)) : AskService.WithoutUnusedSamples(catalog, request.BaseSpec);
        var settings = await settingsStore.GetAsync(ct);
        var sources = settings.Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var layout = ReportLayouts.Find(request.LayoutId);
        var targetPage = request.TargetPageId is null ? null : request.BaseSpec?.Pages.FirstOrDefault(p => p.Id == request.TargetPageId);
        var currentPage = request.CurrentPageId is null ? null : request.BaseSpec?.Pages.FirstOrDefault(p => p.Id == request.CurrentPageId);
        var pathNote = await DataPathNoteAsync(request.BaseSpec, ct);

        var system = $$$"""
你是資深 BI 報表設計師，負責把使用者的需求轉成「報表規格」，並呼叫 {{{SubmitTool}}} 工具提交。
規格存檔後會被程式固定地執行（不再經過 AI），必須精確、可執行。

## 執行模型
1. datasets：每個 dataset 對某個資料來源呼叫一次 MCP tool，結果載入 DuckDB 成為同名資料表。
2. pages[].widgets：每個視覺效果一段 DuckDB SQL，跨來源 JOIN 在這裡完成。
3. 參數：dataset args 的字串可寫 "{{param}}"；SQL 寫 $param。

{{{SpecSchema.Rules}}}
- 有日期欄位時提供 start_date / end_date 參數；需要讓使用者挑選類別時加入 slicer（width 3, height 2，填 field）。
- 使用者要求自由排版、圖文說明、KPI 卡片組、排行榜或狀態燈號時，可用 type = html（填 html 範本，語法見 widget schema 的 html 說明）。
- 使用者明確要求用 HTML（「用 html」「HTML 區塊」「網頁版面」等）時，相關的內容**必須**用 type = html 呈現，不可改用 bar、kpi、table 等一般視覺效果：
  長條與排名用 bar + {{pct}}，直條用 cols，數字卡用 card kpi，明細用 table 標籤。只有折線趨勢、散佈圖這類 HTML 做不到的，才用一般圖表並在標題註明。
- 兩個類別交叉比較（地區×月份、星期×時段）用 type = heatmap；專案時程、排程、工作起訖用 type = gantt。這兩種填 roles 與 options（見 widget schema 的 roles 說明），
  除非使用者明確要求 HTML，不要用 html 的 heat 格子或 timeline 代替。
- 需要段落標題、分區標籤或註解文字時用 type = text（width 12、height 1，填 text 與 textStyle，不需要 SQL）。
- 頁面與視覺效果標題、參數 label 使用繁體中文。
- 修改報表時保留既有的 theme，除非使用者要求改樣式或附了新的參考圖片。
{{{(images.Count > 0 ? SpecSchema.StyleRules : "")}}}

{{{DesignGuide.Resolve(settings.Llm.DesignGuide)}}}
{{{LayoutSection(layout, targetPage is not null)}}}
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
                FusionJson.Serialize(request.BaseSpec, indented: true) + "\n```\n" + BriefNote(request.BaseSpec.Brief) +
                PageNote(targetPage, currentPage) + "\n修改需求：" + request.Prompt + ImageNote(images, layout is not null), images));
        }
        else
        {
            messages.Add(LlmMessage.User(request.Prompt + ImageNote(images, layout is not null), images));
        }

        var tools = new[] { new LlmToolDefinition(SubmitTool, "提交完整的報表規格。", SpecSchema.Report()) };
        RunResult? lastRun = null;
        ReportSpec? best = null;
        IReadOnlyList<string> problems = [];
        // 美化檢查：第一份通過驗證的規格先留著（approved），再請 AI 美化；美化後的版本有問題時給一次修正機會，還是不行就用 approved
        ReportSpec? approved = null;
        var polishFixes = 0;
        var maxCalls = MaxAttempts + (request.Polish ? 2 : 0);

        // 目前這一輪在做什麼（任務清單用）：第一輪設計、之後是修正或美化
        var step = (Id: "design", Label: "AI 設計版面、撰寫查詢");
        Task Step(string id, string label, string state, string? detail = null) =>
            onStep is null ? Task.CompletedTask : onStep(new GenerationStep(id, label, state, detail));

        for (var attempt = 1; attempt <= maxCalls; attempt++)
        {
            LlmResponse response;
            await Step(step.Id, step.Label, "running");
            try
            {
                response = await llm.CompleteAsync(new LlmRequest(system, messages, tools, ForceTool: SubmitTool), ct);
            }
            catch (LlmProviderException ex) when (images.Count > 0 && attempt == 1)
            {
                throw LlmProviderException.WithImageHint(ex);
            }
            var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool);
            if (call is null)
            {
                await Step(step.Id, step.Label, "failed");
                throw new LlmProviderException("模型沒有回傳報表規格。" + LlmHint.NoToolCall(response));
            }
            messages.Add(LlmMessage.FromResponse(response, [call]));
            await Step(step.Id, step.Label, "done");
            var checkId = approved is null ? "check" : "polish-check";
            var checkLabel = approved is null ? "驗證規格並試跑查詢" : "驗證美化後的結果";
            if (step.Id.StartsWith("fix", StringComparison.Ordinal)) (checkId, checkLabel) = ($"{step.Id}-check", "再次驗證並試跑");
            await Step(checkId, checkLabel, "running");

            ReportSpec? spec = null;
            try
            {
                spec = Normalize(FusionJson.Deserialize<ReportSpec>(call.Arguments) ?? throw new JsonException("空的規格"), request.BaseSpec);
                var layoutProblems = Arrange(spec, request.BaseSpec, layout, targetPage);
                spec.Brief?.ClipPrompt();
                var (checkProblems, run) = await CheckAsync(spec, sources, ct);
                problems = [.. layoutProblems, .. checkProblems];
                lastRun = run;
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

            if (spec is not null && approved is null) best = spec;
            if (problems.Count == 0 && spec is not null)
            {
                await Step(checkId, checkLabel, "done", lastRun is null ? null : $"{lastRun.Visuals.Count} 個視覺效果試跑成功");
                if (approved is not null) return new GenerateReportResult(spec, [], attempt, llm.DisplayName, Polished: true);
                if (!request.Polish || attempt >= maxCalls)
                    return new GenerateReportResult(spec, [], attempt, llm.DisplayName);
                approved = spec;
                logger.LogInformation("規格通過驗證，進行美化檢查");
                messages.Add(LlmMessage.ToolResult(call.Id, PolishPrompt(spec, lastRun, layout is not null, images.Count > 0)));
                step = ("polish", "美化檢查：標題、副標題、KPI 樣式、配色");
                continue;
            }
            await Step(checkId, checkLabel, "failed", $"發現 {problems.Count} 個問題");
            if (approved is not null)
            {
                // 美化後的版本壞掉：修正一次，還是不行就交回美化前的版本
                if (polishFixes++ >= 1 || attempt >= maxCalls)
                {
                    await Step("polish-revert", "美化結果有問題，改用美化前的版本", "done");
                    return new GenerateReportResult(approved, [], attempt, llm.DisplayName);
                }
            }
            step = ($"fix-{attempt + 1}", $"修正 {problems.Count} 個問題");

            logger.LogInformation("第 {Attempt} 次產生的規格有 {Count} 個問題", attempt, problems.Count);
            messages.Add(LlmMessage.ToolResult(call.Id,
                "規格有以下問題，請修正後重新呼叫 submit_report 提交完整規格：\n- " + string.Join("\n- ", problems), isError: true));
        }

        if (approved is not null)
        {
            await Step("polish-revert", "美化結果有問題，改用美化前的版本", "done");
            return new GenerateReportResult(approved, [], maxCalls, llm.DisplayName);
        }
        return best is null
            ? throw new LlmProviderException("AI 無法產生有效的報表規格：" + string.Join("；", problems))
            : new GenerateReportResult(best, problems, maxCalls, llm.DisplayName);
    }

    /// <summary>版面風格的說明（放進系統提示）。</summary>
    private static string LayoutSection(ReportLayout? layout, bool singlePage) => layout is null ? "" : $"""

## 指定的版面風格：{layout.Name}
{layout.Description}
{(singlePage ? "這一頁" : "每一頁")}的 widgets 必須**依序**對應下面的位置，類型相同（或同類可互換：bar / hbar / stacked、line / area、pie / donut），數量一致：
{string.Join("\n", layout.Slots.Select((s, i) => $"{i + 1}. type = {s.Type.ToString().ToLowerInvariant()}，width {s.Width}、height {s.Height}：{s.Purpose}"))}
type = text 的位置填 text、subtitle 與 textStyle（標題列：size 20、bold、background "soft"；分段標題：size 15、bold、background "card"），不需要 SQL。
可互換的類型（bar / hbar / stacked / barlist、line / area、pie / donut、kpi / gauge）只在資料不適合原本的類型時才換。
{(layout.Notes is null ? "" : "\n" + layout.Notes)}
""";

    private static string BriefNote(ReportBrief? brief) =>
        brief is null || string.IsNullOrWhiteSpace(brief.Audience + brief.Purpose + brief.Description) ? "" :
            $"\n報表背景：對象「{brief.Audience}」；目的「{brief.Purpose}」{(string.IsNullOrWhiteSpace(brief.Description) ? "" : $"；說明「{brief.Description}」")}。\n";

    private static string PageNote(ReportPage? target, ReportPage? current)
    {
        if (target is not null)
            return $"\n**這次只製作頁面「{target.Name}」（id = {target.Id}）的內容**：把視覺效果放在這一頁（可以改頁面名稱，id 不變）；其他頁面原樣保留，不要修改。\n";
        if (current is not null)
            return $"\n使用者目前正在看頁面「{current.Name}」（id = {current.Id}）。新增的視覺效果放在這一頁；只有需求明確指定其他頁面、或要求新增頁面時才放到別頁。\n";
        return "";
    }

    /// <summary>
    /// 產生後的版面處理：
    /// 只製作單一頁時，其他頁面還原成原本的樣子；有指定版面風格就照位置設定寬高（對不上時請 AI 修正）；
    /// 其餘有變動的頁面做版面整理（每列排滿、同列等高）。
    /// </summary>
    internal static IReadOnlyList<string> Arrange(ReportSpec spec, ReportSpec? baseSpec, ReportLayout? layout, ReportPage? targetPage)
    {
        var problems = new List<string>();
        if (targetPage is not null && baseSpec is not null)
        {
            var made = spec.Pages.FirstOrDefault(p => p.Id == targetPage.Id && p.Widgets.Count > 0)
                       ?? spec.Pages.FirstOrDefault(p => baseSpec.Pages.All(b => b.Id != p.Id) && p.Widgets.Count > 0)
                       ?? spec.Pages.FirstOrDefault(p => p.Id == targetPage.Id)
                       ?? new ReportPage { Id = targetPage.Id, Name = targetPage.Name };
            // AI 把新內容放到別頁（或自己另開一頁）：收回到要製作的這一頁，不然還原別頁時會被丟掉
            if (made.Widgets.Count == 0)
            {
                foreach (var p in spec.Pages.Where(p => !ReferenceEquals(p, made)))
                {
                    var before = baseSpec.Pages.FirstOrDefault(b => b.Id == p.Id);
                    var known = before?.Widgets.Select(w => w.Id).ToHashSet(StringComparer.Ordinal) ?? [];
                    made.Widgets.AddRange(p.Widgets.Where(w => !known.Contains(w.Id)));
                }
            }
            made.Id = targetPage.Id;
            if (string.IsNullOrWhiteSpace(made.Name)) made.Name = targetPage.Name;
            spec.Pages = baseSpec.Pages.Select(p => p.Id == targetPage.Id ? made : FusionJson.Clone(p)).ToList();
            // 搬過來的視覺效果 id 可能和別頁重複
            var used = spec.Pages.Where(p => p.Id != made.Id).SelectMany(p => p.Widgets).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var w in made.Widgets)
            {
                var id = w.Id;
                for (var n = 2; used.Contains(id); n++) id = $"{w.Id}_{n}";
                w.Id = id;
                used.Add(id);
            }
            if (made.Widgets.Count == 0)
                problems.Add($"頁面「{made.Name}」（id = {made.Id}）沒有任何視覺效果。這次要製作的就是這一頁：請把視覺效果放在 id = {made.Id} 的頁面的 widgets 裡，其他頁面不要動。");
        }
        if (layout is not null && spec.Theme is null && baseSpec?.Theme is null) spec.Theme = FusionJson.Clone(layout.Theme);
        // 版面指定了外觀（例如營運監控看板是傳統直角風格）：整份報表照版面的外觀，配色仍可沿用 AI 的設定
        if (layout?.Theme?.Look is { } look && targetPage is null)
        {
            spec.Theme ??= new ReportTheme();
            spec.Theme.Look = look;
            spec.Theme.Radius = layout.Theme.Radius;
        }
        spec.Brief ??= baseSpec?.Brief;

        foreach (var page in ChangedPages(spec, baseSpec))
        {
            // 新報表：每一頁都套版面；新增單一頁：只套那一頁；一般修改：不強制版面
            var useLayout = layout is not null && (targetPage is null ? baseSpec is null || !baseSpec.AllWidgets.Any() : page.Id == targetPage.Id);
            if (useLayout && ReportLayouts.Apply(layout!, page) is { } problem) problems.Add(problem);
            LayoutTidy.Apply(page);
        }
        return problems;
    }

    /// <summary>新增或內容有變動的頁面（使用者沒動到的頁面不重排，保留手動調整的版面）。</summary>
    internal static IEnumerable<ReportPage> ChangedPages(ReportSpec spec, ReportSpec? baseSpec) =>
        spec.Pages.Where(p =>
        {
            var before = baseSpec?.Pages.FirstOrDefault(b => b.Id == p.Id);
            return before is null || FusionJson.Serialize(before.Widgets) != FusionJson.Serialize(p.Widgets);
        });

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

    internal static string ImageNote(IReadOnlyList<LlmImage> images, bool hasLayout) =>
        images.Count == 0 ? "" : hasLayout
            ? $"\n\n（附上 {images.Count} 張參考圖片：版面依指定的版面風格；配色、卡片與元件樣式照圖片，並填入 theme。）"
            : $"\n\n（附上 {images.Count} 張參考圖片：請依圖片的版面、圖表類型、元件樣式與配色設計報表，並填入 theme。）";

    /// <summary>驗證 + 試跑（抓 tool 參數錯誤與 SQL 錯誤）。回傳問題與試跑結果（美化檢查時給 AI 看資料長什麼樣子）。</summary>
    private async Task<(IReadOnlyList<string> Problems, RunResult? Run)> CheckAsync(ReportSpec spec, ISet<string> sources, CancellationToken ct)
    {
        var errors = SpecValidator.Validate(spec, sources).ToList();
        if (errors.Count > 0) return (errors, null);

        var run = await executor.RunAsync(spec, new RunOptions(), ct);
        errors.AddRange(run.Datasets.Where(d => d.Error is not null).Select(d => $"dataset「{d.Name}」取資料失敗：{d.Error}"));
        errors.AddRange(run.Visuals.Where(v => v.Error is not null).Select(v => $"視覺效果「{v.Id}」執行錯誤：{v.Error}"));
        errors.AddRange(run.Datasets.Where(d => d.Error is null && d.RowCount == 0).Select(d => $"dataset「{d.Name}」沒有任何資料，請確認參數與篩選。"));
        errors.AddRange(HtmlTemplateProblems(spec, run.Visuals));
        errors.AddRange(TableStyleProblems(spec, run.Visuals));
        return (errors, run);
    }

    /// <summary>
    /// 美化檢查的指示：以設計師角度逐項檢查，並附上每個視覺效果的試跑結果（筆數、欄位、前兩列），
    /// 讓 AI 知道哪張圖資料太少、類別太多、該換圖表類型。
    /// </summary>
    internal static string PolishPrompt(ReportSpec spec, RunResult? run, bool fixedLayout, bool fromImages = false)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("""
規格已通過驗證並試跑成功。接下來請以資深視覺設計師的角度做一次「美化檢查」：依設計規範逐項改善，然後重新呼叫 submit_report 提交完整規格。
id、datasets、parameters 與頁面不變，只改善呈現；SQL 只在需要時調整（例如 KPI 改成依期間回傳多列、排名加 ORDER BY / LIMIT），改了要確保仍能執行。

檢查清單：
1. 每頁第一個是 type = text 的標題列（width 12、height 1、textStyle {size 20, bold, background "soft"}），text 寫主題或結論，subtitle 寫範圍與資料來源。
2. 每張 KPI 都有 kpiStyle（icon 各不相同、compareLabel）；資料有日期欄位時改成「x = 期間、依期間排序回傳多列」以顯示漲跌與趨勢小圖，標題寫「本月…」。
3. 每個圖表都有 subtitle（單位、期間或怎麼看）；標題寫重點或問題，不是欄位名稱。
4. 每個數值都有合適的 format（金額 currency、0–1 的比率 percent）。
5. 排名、分配（10 項以內）改用 barlist；比率對目標改用 gauge；占比超過 6 類改 barlist 或 bar；單一數值不要用圖表。
6. {{THEME}}
7. 依下方試跑結果：沒有資料或只有 1 列的圖表要調整查詢或換類型；類別太多的圖要限制筆數。

""");
        sb.Replace("{{THEME}}", fromImages
            ? "theme 沿用參考圖片的配色（背景、卡片、文字、accent、palette），只補齊缺的欄位，不要改成預設的淺色系；元件樣式也要像圖片。"
            : "theme 完整：淺色柔和背景、白色卡片、深色文字、accent、6 色 palette、radius 14。");
        if (fixedLayout) sb.Append("使用者指定了版面風格：每頁視覺效果的數量、順序與類型都不能改變（寬高由系統依版面設定），theme 沿用目前的設定。\n\n");
        else sb.Append("版面：每一列排滿 12 欄、同列等高；不要刪掉回答重要問題的視覺效果。\n\n");
        if (run is not null)
        {
            sb.Append("試跑結果（每個視覺效果）：\n");
            var byId = run.Visuals.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var page in spec.Pages)
            foreach (var w in page.Widgets)
            {
                if (w.Type == WidgetType.Text) { sb.Append($"- [{page.Name}] {w.Id}（text）「{w.Text}」\n"); continue; }
                if (!byId.TryGetValue(w.Id, out var v)) { sb.Append($"- [{page.Name}] {w.Id}（{w.Type.ToString().ToLowerInvariant()}「{w.Title}」）\n"); continue; }
                var sample = FusionJson.Truncate(FusionJson.Serialize(v.Rows.Take(2)), 240);
                sb.Append($"- [{page.Name}] {w.Id}（{w.Type.ToString().ToLowerInvariant()}「{w.Title}」）：{v.Rows.Count} 列；欄位 {string.Join("、", v.Columns.Select(c => $"{c.Name}:{c.Type}"))}；前兩列 {sample}\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>HTML 區塊：用試跑的資料實際套一次範本，找出不存在的欄位、script 等問題（AI 改壞範本時會被退回修正）。</summary>
    /// <summary>表格樣式提到的欄位要真的在查詢結果裡（AI 常把欄位別名寫錯）。</summary>
    internal static IEnumerable<string> TableStyleProblems(ReportSpec spec, IReadOnlyList<VisualResult> visuals)
    {
        var byId = visuals.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var w in spec.AllWidgets.Where(w => w.Type == WidgetType.Table && w.TableStyle is not null))
        {
            if (!byId.TryGetValue(w.Id, out var v) || v.Error is not null) continue;
            var names = v.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var refs = (w.TableStyle!.Merge ?? []).Concat((w.TableStyle.Columns ?? []).SelectMany(c => new[] { c.Name, c.Target }))
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal)
                .Where(n => !names.Contains(n!)).ToList();
            if (refs.Count > 0)
                yield return $"表格「{w.Id}」的 tableStyle 用到查詢結果沒有的欄位：{string.Join("、", refs)}（查詢結果的欄位：{string.Join("、", names)}）。";
            if (w.TableStyle.Transpose == true && w.TableStyle.Merge is { Count: > 0 })
                yield return $"表格「{w.Id}」轉置（transpose）時不能同時合併分組欄（merge）。";
        }
    }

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
