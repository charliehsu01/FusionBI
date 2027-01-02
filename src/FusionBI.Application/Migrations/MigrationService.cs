using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Catalog;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Migrations;

/// <summary>管理員送出的修改（精靈每一步存檔）。</summary>
public sealed record MigrationUpdate(
    List<TableMapping>? Tables,
    List<CalcEdit>? Calcs,
    List<string>? Dashboards,
    bool? IncludeLooseSheets,
    int? Step,
    string? AiNotes = null);

/// <param name="Sql">null = 還原成規則轉換</param>
public sealed record CalcEdit(string Datasource, string Name, string? Sql, bool? Aggregate, bool? Confirmed);

public sealed record MigrationPreview(
    List<DatasetSpec> Datasets, List<DerivedTable> Views, Dictionary<string, JsonNode?> Parameters, Dictionary<string, string> ViewNames);

/// <summary>轉移報表：上傳工作簿、對應資料表、轉換計算欄位、產生報表。只有系統管理員能用（由 API 檢查）。</summary>
public sealed class MigrationService(IMigrationStore store, CatalogService catalog, IReportRepository reports, ISettingsStore settings,
    ILlmClientFactory llmFactory, TimeProvider clock)
{
    public const int MaxRecords = 500;
    /// <summary>給 AI 的文字（補充說明、調整這一頁的說明）長度上限。</summary>
    public const int MaxNotes = 2000;

    public async Task<IReadOnlyList<MigrationSummary>> ListAsync(CancellationToken ct) =>
        (await store.ListAsync(ct)).OrderByDescending(r => r.UpdatedAt).Select(Summary).ToList();

    public static MigrationSummary Summary(MigrationRecord r) => new(r.Id, r.WorkbookName, r.FileName, r.Status, r.Step, r.CreatedAt, r.UpdatedAt,
        r.CreatedByName, r.ReportId, r.ReportTitle, r.Manifest.Dashboards.Count(d => !d.IsStory), r.Manifest.Worksheets.Count,
        r.Issues.Count(i => i.Severity == "todo"), r.IsSample);

    public async Task<MigrationRecord> GetAsync(string id, CancellationToken ct) =>
        await store.GetAsync(id, ct) ?? throw new KeyNotFoundException("找不到這筆轉移紀錄。");

    public Task<MigrationRecord> CreateAsync(Stream content, string fileName, string? userId, string? userName, CancellationToken ct) =>
        CreateAsync(content, fileName, userId, userName, sample: false, ct);

    /// <summary>範例工作簿的資料表名稱 → 內建練習資料的檔案（自訂 SQL 的結果另外存成 target_actual）。</summary>
    public const string SampleFileName = "銷售分析.twbx";
    private const string SampleCustomSqlTool = "target_actual";

    /// <summary>用內建的測試工作簿建立一筆練習紀錄：資料表直接對應到「範例：Tableau 轉移練習」的資料。</summary>
    public Task<MigrationRecord> CreateSampleAsync(Stream content, string? userId, string? userName, CancellationToken ct) =>
        CreateAsync(content, SampleFileName, userId, userName, sample: true, ct);

    private async Task<MigrationRecord> CreateAsync(Stream content, string fileName, string? userId, string? userName, bool sample, CancellationToken ct)
    {
        if ((await store.ListAsync(ct)).Count >= MaxRecords)
            throw new ArgumentException($"轉移紀錄最多 {MaxRecords} 筆，請先刪除已完成的紀錄。");
        var manifest = TableauWorkbookParser.Parse(content, fileName);
        var now = clock.GetUtcNow();
        var record = new MigrationRecord
        {
            Id = NewId("mig"),
            WorkbookName = manifest.WorkbookName,
            FileName = Path.GetFileName(fileName),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedById = userId,
            CreatedByName = userName,
            Manifest = manifest,
            Dashboards = manifest.Dashboards.Where(d => !d.IsStory).Select(d => d.Name).ToList(),
            IsSample = sample,
        };
        foreach (var ds in manifest.Datasources)
            foreach (var t in ds.Tables)
                record.Tables.Add(new TableMapping { Datasource = ds.Name, Table = t.Id });
        MigrationCalcs.Recompute(record, new MigrationReportBuilder(record).ParameterNames);
        if (sample) await MapSampleAsync(record, ct);
        else await SuggestAsync(record, ct);
        await store.SaveAsync(record, ct);
        return record;
    }

    private async Task MapSampleAsync(MigrationRecord record, CancellationToken ct)
    {
        var source = (await catalog.GetAsync(false, ct, allTools: true)).Sources.FirstOrDefault(s => s.SourceId == Domain.Sources.BuiltInSources.Migration);
        if (source is null || source.Datasets.Count == 0)
            throw new ArgumentException("找不到「範例：Tableau 轉移練習」的資料：請到「設定 → 資料來源 → 範例資料」確認它是啟用的。");
        foreach (var t in record.Tables)
        {
            var table = record.Manifest.Datasources.First(d => d.Name == t.Datasource).Tables.First(x => x.Id == t.Table);
            var tool = table.CustomSql is not null ? SampleCustomSqlTool : (table.Table ?? table.Id).Split('.').Last();
            var d = source.Datasets.FirstOrDefault(x => string.Equals(x.FetchTool, tool, StringComparison.OrdinalIgnoreCase));
            if (d is null) continue;
            t.Source = d.Source;
            t.Tool = d.FetchTool;
            t.Args = (JsonObject)d.DefaultArgs.DeepClone();
            t.DatasetLabel = d.Name;
            t.Suggested = true;
            t.Columns = MatchColumns(table, d);
        }
    }

    public async Task<MigrationRecord> UpdateAsync(string id, MigrationUpdate body, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        if (body.Tables is not null)
        {
            foreach (var t in body.Tables)
            {
                var existing = record.Tables.FirstOrDefault(x => x.Datasource == t.Datasource && x.Table == t.Table)
                               ?? throw new ArgumentException($"工作簿沒有資料表「{t.Table}」。");
                existing.Source = string.IsNullOrWhiteSpace(t.Source) ? null : t.Source;
                existing.Tool = string.IsNullOrWhiteSpace(t.Tool) ? null : t.Tool;
                existing.Args = t.Args;
                existing.DataPath = t.DataPath;
                existing.DatasetLabel = t.DatasetLabel;
                existing.Columns = t.Columns ?? [];
                existing.Suggested = t.Suggested;
            }
        }
        if (body.Calcs is not null)
        {
            foreach (var e in body.Calcs)
            {
                var c = record.Calcs.FirstOrDefault(x => x.Datasource == e.Datasource && x.Name == e.Name)
                        ?? throw new ArgumentException($"找不到計算欄位「{e.Name}」。");
                if (e.Sql is null)
                {
                    // 還原：交給規則重新轉換
                    c.Status = CalcStatus.NeedsAi;
                    c.Sql = null;
                    c.Confirmed = false;
                    c.Note = null;
                    c.Model = null;
                    continue;
                }
                if (string.IsNullOrWhiteSpace(e.Sql)) throw new ArgumentException($"計算欄位「{c.Caption}」的 SQL 不可空白。");
                if (e.Sql.Length > 4000) throw new ArgumentException($"計算欄位「{c.Caption}」的 SQL 太長。");
                if (e.Sql.Contains(';')) throw new ArgumentException($"計算欄位「{c.Caption}」的 SQL 只能是一個運算式（不能有分號）。");
                var changed = !string.Equals(c.Sql, e.Sql.Trim(), StringComparison.Ordinal) || e.Aggregate is { } agg && agg != c.Aggregate;
                if (changed)
                {
                    c.Sql = e.Sql.Trim();
                    if (e.Aggregate is { } a) c.Aggregate = a;
                    c.Status = CalcStatus.Manual;
                    c.Note = null;
                    c.Model = null;
                }
                if (e.Confirmed is { } ok) c.Confirmed = ok;
            }
        }
        if (body.Dashboards is not null)
        {
            var names = record.Manifest.Dashboards.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
            record.Dashboards = body.Dashboards.Where(names.Contains).Distinct().ToList();
        }
        if (body.IncludeLooseSheets is { } loose) record.IncludeLooseSheets = loose;
        if (body.Step is { } step) record.Step = Math.Clamp(step, 1, 6);
        if (body.AiNotes is not null)
        {
            if (body.AiNotes.Length > MaxNotes) throw new ArgumentException($"補充說明最多 {MaxNotes} 字。");
            record.AiNotes = string.IsNullOrWhiteSpace(body.AiNotes) ? null : body.AiNotes.Trim();
        }
        MigrationCalcs.Recompute(record, new MigrationReportBuilder(record).ParameterNames);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct) => await store.DeleteAsync(id, ct);

    public async Task<MigrationRecord> CompleteAsync(string id, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        if (record.ReportId is null) throw new ArgumentException("還沒有產生報表。");
        record.Status = MigrationStatus.Done;
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    public async Task<MigrationPreview> PreviewAsync(string id, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        var p = new MigrationReportBuilder(record).GetPreview();
        return new MigrationPreview(p.Datasets, p.Views, p.Parameters, p.ViewNames);
    }

    // ── 自動對應資料表 ──

    /// <summary>依資料表與欄位名稱，從資料目錄找最像的資料集。已經對應的不動。</summary>
    public async Task<MigrationRecord> SuggestAsync(string id, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        await SuggestAsync(record, ct);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    private async Task SuggestAsync(MigrationRecord record, CancellationToken ct)
    {
        var all = (await catalog.GetAsync(false, ct, allTools: true)).Sources.SelectMany(s => s.Datasets).ToList();
        foreach (var t in record.Tables.Where(t => t.Source is null))
        {
            var table = record.Manifest.Datasources.First(d => d.Name == t.Datasource).Tables.First(x => x.Id == t.Table);
            var best = all.Select(d => (Dataset: d, Score: Score(table, d))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).FirstOrDefault();
            if (best.Dataset is null) continue;
            t.Source = best.Dataset.Source;
            t.Tool = best.Dataset.FetchTool;
            t.Args = (JsonObject)best.Dataset.DefaultArgs.DeepClone();
            t.DatasetLabel = best.Dataset.Name;
            t.Suggested = true;
            t.Columns = MatchColumns(table, best.Dataset);
        }
    }

    /// <summary>名稱比對：資料表名稱要一樣，再依欄位重疊的比例排序（範例資料不自動對應）。</summary>
    internal static int Score(TabTable table, CatalogDataset d)
    {
        if (Domain.Sources.BuiltInSources.Ids.Contains(d.Source)) return 0;
        var shortName = (table.Table ?? table.Id).Split('.').Last().Trim('[', ']');
        var full = table.Table ?? "";
        int level;
        if (full.Length > 0 && string.Equals(d.FetchTool, full, StringComparison.OrdinalIgnoreCase)) level = 3;
        else if (string.Equals(d.FetchTool.Split('.').Last(), shortName, StringComparison.OrdinalIgnoreCase)) level = 2;
        else if (string.Equals(d.SuggestedName, shortName, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Name, shortName, StringComparison.OrdinalIgnoreCase)
                 || string.Equals(d.Key, shortName, StringComparison.OrdinalIgnoreCase)) level = 1;
        else return 0;
        var coverage = 0;
        if (table.Columns.Count > 0 && d.Fields.Count > 0)
        {
            var names = d.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            coverage = 100 * table.Columns.Count(c => names.Contains(c.Remote)) / table.Columns.Count;
        }
        return coverage + level * 10;
    }

    internal static Dictionary<string, string> MatchColumns(TabTable table, CatalogDataset d)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in table.Columns)
        {
            var f = d.Fields.FirstOrDefault(x => x.Name == c.Remote) ?? d.Fields.FirstOrDefault(x => string.Equals(x.Name, c.Remote, StringComparison.OrdinalIgnoreCase));
            map[c.Remote] = f?.Name ?? "";
        }
        return map;
    }

    // ── AI 轉換 ──

    private const string SubmitTool = "submit_conversions";

    /// <summary>請 AI 轉換規則轉不了的計算欄位（LOD、表計算…）。只送欄位名稱、型別與公式，不送資料。</summary>
    public async Task<MigrationRecord> ConvertWithAiAsync(string id, List<string>? names, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        var targets = record.Calcs.Where(c => c.Status == CalcStatus.NeedsAi && (names is null || names.Count == 0 || names.Contains(c.Name))).ToList();
        if (targets.Count == 0) return record;
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();
        var builder = new MigrationReportBuilder(record);
        var preview = builder.GetPreview();

        foreach (var group in targets.GroupBy(c => c.Datasource))
        {
            var ds = record.Manifest.Datasources.First(d => d.Name == group.Key);
            var prompt = BuildPrompt(record, ds, group.ToList(), builder.ParameterNames, preview.ViewNames.GetValueOrDefault(ds.Name));
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["results"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "計算欄位的內部名稱（照題目給的）" },
                                ["sql"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["description"] = "DuckDB 運算式；做不到填 null" },
                                ["level"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("row", "aggregate") },
                                ["note"] = new JsonObject { ["type"] = "string", ["description"] = "給管理員的說明（繁體中文，一兩句）：怎麼改寫、和 Tableau 有什麼差異" },
                            },
                            ["required"] = new JsonArray("name", "sql", "level", "note"),
                        },
                    },
                },
                ["required"] = new JsonArray("results"),
            };
            var response = await llm.CompleteAsync(new LlmRequest(AiSystem, [LlmMessage.User(prompt)],
                [new LlmToolDefinition(SubmitTool, "提交計算欄位的轉換結果。", schema)], ForceTool: SubmitTool), ct);
            var call = response.ToolCalls.FirstOrDefault(c => c.Name == SubmitTool)
                       ?? throw new LlmProviderException("模型沒有回傳轉換結果。" + LlmHint.NoToolCall(response));
            foreach (var item in call.Arguments["results"]?.AsArray() ?? [])
            {
                var name = item?["name"]?.ToString();
                var c = group.FirstOrDefault(x => x.Name == name);
                if (c is null) continue;
                var sql = item?["sql"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? item["sql"]!.ToString().Trim() : null;
                var note = item?["note"]?.ToString();
                if (string.IsNullOrWhiteSpace(sql) || sql.Contains(';') || sql.Length > 4000)
                {
                    c.Model = llm.DisplayName;
                    c.Note = "AI 無法轉換" + (string.IsNullOrWhiteSpace(note) ? "" : "：" + note);
                    continue;
                }
                c.Sql = sql;
                c.Aggregate = item?["level"]?.ToString() == "aggregate";
                c.Status = CalcStatus.Ai;
                c.Confirmed = false;
                c.Model = llm.DisplayName;
                c.Note = string.IsNullOrWhiteSpace(note) ? null : note;
            }
        }
        // AI 轉好的可能讓依賴它的也能用規則轉換
        MigrationCalcs.Recompute(record, builder.ParameterNames);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    private const string AiSystem = """
你是把 Tableau 計算欄位改寫成 DuckDB SQL 運算式的專家。

規則：
- 只回傳運算式（不是整個 SELECT），不能有分號。
- 欄位一律用雙引號包住，名稱照「可用欄位」的寫法（含中文與括號），例如 "sales"、"customer_id (customers)"。
- 參數用 $名稱，例如 $parameter_1。
- 已經轉換好的聚合計算欄位可以直接把它的 SQL 放進來（用括號包住）。
- level：
  - row：每一列算一個值（會變成資料表的欄位），可以用視窗函數，例如 LOD 運算式 { FIXED [customer_id] : MIN([order_date]) }
    → MIN("order_date") OVER (PARTITION BY "customer_id")。INCLUDE / EXCLUDE 也改成 PARTITION BY 對應的維度。
  - aggregate：彙總後的值（放在圖表的 SELECT，圖表會 GROUP BY 維度）。
- 表計算（RUNNING_SUM、WINDOW_*、LOOKUP、RANK、INDEX、TOTAL…）改成「聚合函數 + OVER」，level 填 aggregate：
  RUNNING_SUM(SUM([sales])) → SUM(SUM("sales")) OVER (ORDER BY 維度運算式)
  LOOKUP(ZN(SUM([sales])), -12) → LAG(COALESCE(SUM("sales"), 0), 12) OVER (ORDER BY 維度運算式)
  RANK(SUM([sales])) → RANK() OVER (ORDER BY SUM("sales") DESC)
  TOTAL(SUM([sales])) → SUM(SUM("sales")) OVER ()
  ORDER BY / PARTITION BY 要用題目列出的「使用這個欄位的圖表」的維度運算式（照抄），Tableau 預設沿著橫軸計算。
- 除以零用 NULLIF 避免。
- 使用者函數（USERNAME、ISMEMBEROF…）或真的做不到的：sql 填 null，note 說明原因。
- note 用繁體中文寫給管理員看：怎麼改寫、和 Tableau 的結果可能有什麼差異、需要確認什麼。
""";

    private static string BuildPrompt(MigrationRecord record, TabDatasource ds, List<CalcMapping> targets, IReadOnlyDictionary<string, string> paramNames, string? viewName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"資料來源：{ds.Caption}（衍生資料表 {viewName}）");
        sb.AppendLine("\n## 可用欄位（名稱｜型別｜中文名稱）");
        foreach (var f in ds.Fields) sb.AppendLine($"- \"{f.Name}\"｜{f.DataType}｜{f.Label}");
        var converted = record.Calcs.Where(c => c.Datasource == ds.Name && c.Sql is not null && c.Status != CalcStatus.Unsupported).ToList();
        if (converted.Any(c => !c.Aggregate))
        {
            sb.AppendLine("\n## 已轉換的列層級計算欄位（可以當欄位用）");
            foreach (var c in converted.Where(c => !c.Aggregate)) sb.AppendLine($"- \"{MigrationReportBuilder.CalcColumn(ds, c)}\"（Tableau 內部名稱 [{c.Name}]）");
        }
        if (converted.Any(c => c.Aggregate))
        {
            sb.AppendLine("\n## 已轉換的聚合計算欄位（引用時把 SQL 放進來）");
            foreach (var c in converted.Where(c => c.Aggregate)) sb.AppendLine($"- [{c.Name}]（{c.Caption}）= {c.Sql}");
        }
        if (record.Manifest.Parameters.Count > 0)
        {
            sb.AppendLine("\n## 參數");
            foreach (var p in record.Manifest.Parameters) sb.AppendLine($"- [Parameters].[{p.Name}]（{p.Caption}，{p.DataType}）→ ${paramNames[p.Name]}");
        }
        if (!string.IsNullOrWhiteSpace(record.AiNotes))
        {
            sb.AppendLine("\n## 管理員的補充說明（業務規則、欄位意義，轉換時要照著做）");
            sb.AppendLine(record.AiNotes);
        }
        sb.AppendLine("\n## 要轉換的計算欄位");
        foreach (var c in targets)
        {
            var calc = ds.Calcs.FirstOrDefault(x => x.Name == c.Name);
            sb.AppendLine($"\n### {c.Name}（{c.Caption}，型別 {calc?.DataType}）");
            sb.AppendLine("```\n" + c.Formula + "\n```");
            var refs = MigrationCalcs.References(c.Formula).Select(n => record.Calcs.FirstOrDefault(x => x.Datasource == ds.Name && x.Name == n))
                .OfType<CalcMapping>().ToList();
            foreach (var r in refs) sb.AppendLine($"- 引用 [{r.Name}] = {r.Caption}");
            var sheets = record.Manifest.Worksheets.Where(w => w.Rows.Concat(w.Cols).Concat(w.Encodings.Select(e => e.Field)).Any(s => s.Field == c.Name)).ToList();
            foreach (var w in sheets.Take(3))
            {
                var dims = w.Rows.Concat(w.Cols).Where(s => s.Kind != "qk" || s.Derivation.StartsWith('t')).Select(DimExpression).OfType<string>().ToList();
                sb.AppendLine($"- 使用這個欄位的圖表「{w.Name}」的維度運算式：{(dims.Count > 0 ? string.Join("、", dims) : "（沒有維度）")}");
            }
        }
        return sb.ToString();
    }

    private static string? DimExpression(TabShelf s) => s.Derivation switch
    {
        "none" when s.Kind != "qk" => $"\"{s.Field}\"",
        "tmn" => $"DATE_TRUNC('month', \"{s.Field}\")",
        "tqr" => $"DATE_TRUNC('quarter', \"{s.Field}\")",
        "tyr" => $"DATE_TRUNC('year', \"{s.Field}\")",
        "twk" => $"DATE_TRUNC('week', \"{s.Field}\")",
        "tdy" => $"CAST(\"{s.Field}\" AS DATE)",
        "yr" => $"YEAR(\"{s.Field}\")",
        "mn" => $"MONTH(\"{s.Field}\")",
        _ => null,
    };

    // ── 產生報表 ──

    public async Task<(MigrationRecord Record, ReportSpec Spec)> GenerateAsync(string id, string title, ReportSharing owner, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        if (record.Dashboards.Count == 0 && !record.IncludeLooseSheets) throw new ArgumentException("請至少選一個儀表板。");
        if (record.Tables.All(t => t.Source is null)) throw new ArgumentException("還沒有任何資料表對應到資料集。");
        title = string.IsNullOrWhiteSpace(title) ? record.WorkbookName : title.Trim();
        if (title.Length > ReportCopies.MaxTitleLength) throw new ArgumentException($"報表名稱最多 {ReportCopies.MaxTitleLength} 字。");

        // 重新產生：覆蓋上次產生的報表（還是自己的才覆蓋），否則建新的
        ReportSpec? previous = record.ReportId is null ? null : await reports.GetAsync(record.ReportId, ct);
        var reportId = previous is not null ? record.ReportId! : await NewReportIdAsync(ct);
        var result = new MigrationReportBuilder(record).Build(reportId, title);
        var spec = result.Spec;
        if (spec.Pages.Count == 0 || spec.AllWidgets.All(w => w.Type is WidgetType.Text or WidgetType.Slicer))
            throw new ArgumentException("選的儀表板沒有可以轉換的工作表：請確認資料表已經對應。");

        var issues = result.Issues;
        foreach (var c in record.Calcs)
        {
            if (c.Status == CalcStatus.Unsupported) issues.Add(new("calc", c.Caption, c.Note ?? "這個計算欄位不轉換。"));
            else if (c.Status == CalcStatus.NeedsAi) issues.Add(new("calc", c.Caption, c.Note ?? "還沒轉換。"));
            else if (c.Status is CalcStatus.Ai && !c.Confirmed) issues.Add(new("calc", c.Caption, "AI 轉換的結果還沒確認。", "check"));
        }
        foreach (var t in record.Tables)
        {
            var label = $"{record.Manifest.Datasources.First(d => d.Name == t.Datasource).Caption}：{t.Table}";
            if (t.Source is null) issues.Add(new("table", label, "沒有對應到資料集。"));
            else if (t.Columns.Any(c => string.IsNullOrEmpty(c.Value)))
                issues.Add(new("table", label, $"這些欄位在資料集找不到：{string.Join("、", t.Columns.Where(c => string.IsNullOrEmpty(c.Value)).Select(c => c.Key))}。"));
        }

        var sources = (await settings.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var errors = SpecValidator.Validate(spec, sources);
        if (errors.Count > 0) throw new ArgumentException("產生的報表規格有問題：" + string.Join(" ", errors.Take(5)));

        spec.Access = previous?.Access ?? owner;
        spec.SavedAt = clock.GetUtcNow();
        await reports.SaveAsync(spec, ct);

        record.ReportId = reportId;
        record.ReportTitle = title;
        // 重新產生：頁面重建，上次 AI 調整的備份不再適用
        record.PageIds = spec.Pages.Where(p => record.Dashboards.Contains(p.Name)).GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().Id);
        record.LayoutBackups = [];
        record.LayoutNotes = [];
        record.LayoutInstructions = [];
        record.GeneratedFingerprint = record.Fingerprint();
        record.GeneratedAt = clock.GetUtcNow();
        record.Issues = issues.DistinctBy(i => (i.Kind, i.Item, i.Detail)).ToList();
        record.Status = record.Issues.Count == 0 ? MigrationStatus.Done : MigrationStatus.Review;
        record.Step = 6;
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return (record, spec);
    }

    // ── 原儀表板截圖 ──

    private static TabDashboard DashboardAt(MigrationRecord record, int index) =>
        index >= 0 && index < record.Manifest.Dashboards.Count && !record.Manifest.Dashboards[index].IsStory
            ? record.Manifest.Dashboards[index]
            : throw new ArgumentException("找不到這個儀表板。");

    /// <summary>上傳原儀表板的截圖（data URL）：之後可以和新報表並排比對，也可以請 AI 依截圖調整版面。</summary>
    public async Task<MigrationRecord> SaveScreenshotAsync(string id, int index, string dataUrl, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        var dash = DashboardAt(record, index);
        var image = LlmImage.Parse([dataUrl]).Single();
        await store.SaveScreenshotAsync(id, index, new MigrationScreenshot(image.MediaType, image.Base64), ct);
        if (!record.Screenshots.Contains(dash.Name)) record.Screenshots.Add(dash.Name);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    public async Task<MigrationScreenshot?> GetScreenshotAsync(string id, int index, CancellationToken ct) =>
        await store.GetScreenshotAsync(id, index, ct);

    public async Task<MigrationRecord> DeleteScreenshotAsync(string id, int index, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        var dash = DashboardAt(record, index);
        await store.DeleteScreenshotAsync(id, index, ct);
        record.Screenshots.Remove(dash.Name);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    // ── AI 依截圖調整版面 ──

    private const string LayoutTool = "submit_layout";

    /// <summary>可以互換的圖表類型（資料形狀一樣：一個分類 + 數值）。</summary>
    private static readonly HashSet<WidgetType> Swappable =
        [WidgetType.Bar, WidgetType.Hbar, WidgetType.Line, WidgetType.Area, WidgetType.Stacked, WidgetType.Pie, WidgetType.Donut, WidgetType.Barlist];

    public sealed record LayoutResult(MigrationRecord Record, string? Note, int Changed);

    /// <summary>
    /// 把原儀表板截圖和這一頁的視覺效果清單送給 AI，調整排列順序、寬高、圖表類型與標題，讓新報表更像原本的儀表板。
    /// 調整前的頁面會留一份，可以還原。截圖（含上面的數字）會送給管理員選的模型。
    /// </summary>
    public async Task<LayoutResult> AdjustLayoutAsync(string id, int index, string? instruction, CancellationToken ct)
    {
        instruction = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim();
        if (instruction?.Length > MaxNotes) throw new ArgumentException($"說明最多 {MaxNotes} 字。");
        var record = await GetAsync(id, ct);
        var dash = DashboardAt(record, index);
        if (record.ReportId is null || !record.PageIds.TryGetValue(dash.Name, out var pageId)) throw new ArgumentException("請先產生報表。");
        var spec = await reports.GetAsync(record.ReportId, ct) ?? throw new ArgumentException("產生的報表已經被刪除，請重新產生。");
        var page = spec.Pages.FirstOrDefault(p => p.Id == pageId) ?? throw new ArgumentException($"報表裡已經沒有「{dash.Name}」這一頁。");
        var shot = await store.GetScreenshotAsync(id, index, ct);
        if (shot is null && instruction is null) throw new ArgumentException("請上傳原本的截圖，或寫下想怎麼調整這一頁。");
        var llm = await llmFactory.CreateAsync(ct) ?? throw new LlmNotConfiguredException();

        var sb = new StringBuilder();
        sb.AppendLine(shot is not null
            ? $"Tableau 儀表板「{dash.Name}」的截圖在附件。下面是 FusionBI 報表這一頁目前的視覺效果（照版面順序）："
            : $"這一頁是從 Tableau 儀表板「{dash.Name}」轉過來的（沒有截圖）。下面是目前的視覺效果（照版面順序）：");
        foreach (var w in page.Widgets)
            sb.AppendLine($"- id={w.Id}｜類型={w.Type.ToString().ToLowerInvariant()}｜標題={w.Title ?? w.Text ?? ""}｜寬={w.Width}｜高={w.Height}");
        if (instruction is not null)
        {
            sb.AppendLine("\n## 管理員的說明（優先照著做；和截圖衝突時以說明為準）");
            sb.AppendLine(instruction);
        }
        sb.AppendLine($"\n可以互換的圖表類型：{string.Join("、", Swappable.Select(t => t.ToString().ToLowerInvariant()))}（只有目前是這幾種的才能換）。");

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["widgets"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "照新的版面順序（由左到右、由上到下）列出每個視覺效果",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = new JsonObject { ["type"] = "string" },
                            ["width"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 12 },
                            ["height"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 12 },
                            ["type"] = new JsonObject { ["type"] = "string", ["description"] = "要換的圖表類型；不換就不填" },
                            ["title"] = new JsonObject { ["type"] = "string", ["description"] = "截圖上的標題文字；不改就不填" },
                        },
                        ["required"] = new JsonArray("id", "width", "height"),
                    },
                },
                ["note"] = new JsonObject { ["type"] = "string", ["description"] = "給管理員的說明（繁體中文，兩三句）：改了什麼、截圖上有什麼沒辦法做到" },
            },
            ["required"] = new JsonArray("widgets", "note"),
        };
        LlmResponse response;
        try
        {
            response = await llm.CompleteAsync(new LlmRequest(LayoutSystem,
                [LlmMessage.User(sb.ToString(), shot is null ? null : [new LlmImage(shot.MediaType, shot.Base64)])],
                [new LlmToolDefinition(LayoutTool, "提交調整後的版面。", schema)], ForceTool: LayoutTool), ct);
        }
        catch (LlmProviderException ex) when (shot is not null)
        {
            throw LlmProviderException.WithImageHint(ex);
        }
        var call = response.ToolCalls.FirstOrDefault(c => c.Name == LayoutTool)
                   ?? throw new LlmProviderException("模型沒有回傳調整後的版面。" + LlmHint.NoToolCall(response));

        var before = System.Text.Json.JsonSerializer.Serialize(page, Common.FusionJson.Options);
        var byId = page.Widgets.ToDictionary(w => w.Id, StringComparer.Ordinal);
        var ordered = new List<WidgetSpec>();
        var changed = 0;
        foreach (var item in call.Arguments["widgets"]?.AsArray() ?? [])
        {
            var wid = item?["id"]?.ToString();
            if (wid is null || !byId.Remove(wid, out var w)) continue;
            var width = Math.Clamp((int?)item!["width"]?.GetValue<double>() ?? w.Width, 1, 12);
            var height = Math.Clamp((int?)item["height"]?.GetValue<double>() ?? w.Height, 1, 12);
            if (width != w.Width || height != w.Height) changed++;
            w.Width = width;
            w.Height = height;
            if (Enum.TryParse<WidgetType>(item["type"]?.ToString(), true, out var type) && type != w.Type && Swappable.Contains(w.Type) && Swappable.Contains(type))
            {
                w.Type = type;
                if (type is not (WidgetType.Stacked or WidgetType.Line or WidgetType.Area or WidgetType.Bar or WidgetType.Hbar)) w.Series = null;
                changed++;
            }
            var newTitle = item["title"]?.ToString()?.Trim();
            if (!string.IsNullOrEmpty(newTitle) && newTitle.Length <= 100 && w.Type != WidgetType.Text && newTitle != w.Title)
            {
                w.Title = newTitle;
                changed++;
            }
            ordered.Add(w);
        }
        // AI 漏掉的放在最後，原樣保留
        ordered.AddRange(page.Widgets.Where(w => byId.ContainsKey(w.Id)));
        if (!ordered.Select(w => w.Id).SequenceEqual(page.Widgets.Select(w => w.Id))) changed++;
        page.Widgets = ordered;

        var sources = (await settings.GetAsync(ct)).Sources.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var errors = SpecValidator.Validate(spec, sources);
        if (errors.Count > 0) throw new ArgumentException("調整後的報表規格有問題：" + string.Join(" ", errors.Take(3)));
        spec.SavedAt = clock.GetUtcNow();
        await reports.SaveAsync(spec, ct);

        // 連續調整時保留最早的版本：還原會回到 AI 調整之前
        record.LayoutBackups.TryAdd(pageId, before);
        var note = call.Arguments["note"]?.ToString();
        if (!string.IsNullOrWhiteSpace(note)) record.LayoutNotes[pageId] = note.Trim();
        if (instruction is not null) record.LayoutInstructions[pageId] = instruction;
        else record.LayoutInstructions.Remove(pageId);
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return new LayoutResult(record, note, changed);
    }

    /// <summary>還原成 AI 調整版面之前的頁面。</summary>
    public async Task<MigrationRecord> UndoLayoutAsync(string id, int index, CancellationToken ct)
    {
        var record = await GetAsync(id, ct);
        var dash = DashboardAt(record, index);
        if (record.ReportId is null || !record.PageIds.TryGetValue(dash.Name, out var pageId) || !record.LayoutBackups.TryGetValue(pageId, out var json))
            throw new ArgumentException("沒有可以還原的版面。");
        var spec = await reports.GetAsync(record.ReportId, ct) ?? throw new ArgumentException("產生的報表已經被刪除，請重新產生。");
        var i = spec.Pages.FindIndex(p => p.Id == pageId);
        if (i < 0) throw new ArgumentException($"報表裡已經沒有「{dash.Name}」這一頁。");
        spec.Pages[i] = System.Text.Json.JsonSerializer.Deserialize<ReportPage>(json, Common.FusionJson.Options)!;
        spec.SavedAt = clock.GetUtcNow();
        await reports.SaveAsync(spec, ct);
        record.LayoutBackups.Remove(pageId);
        record.LayoutNotes.Remove(pageId);
        // 說明留著，方便改一改再試
        record.UpdatedAt = clock.GetUtcNow();
        await store.SaveAsync(record, ct);
        return record;
    }

    private const string LayoutSystem = """
你要調整 FusionBI 報表的一頁：有截圖時讓它看起來像附件的 Tableau 儀表板截圖，有管理員的說明時照說明調整（兩者都有時以說明為準）。

FusionBI 的版面：
- 12 欄格線，視覺效果照順序由左到右排，一列放不下就換下一列。
- width 是佔幾欄（1–12），同一列的寬度加起來最好剛好 12。
- height 是高度（一格約 80px）：文字標題通常 1，KPI 與篩選器 2，圖表 3–6，大表格 5–8。

你可以調整：
1. 順序：照截圖（或說明）由上到下、由左到右。
2. 寬度與高度：照截圖的比例或說明。
3. 圖表類型：只有截圖明顯是另一種圖，或說明要求時才換，而且只能在允許的類型之間換。
4. 標題：截圖上看得清楚的標題文字可以照抄，說明要求時照改。
每個視覺效果都要列出來，不能新增或刪除，也不能改資料（SQL）。
note 用繁體中文寫給管理員：改了什麼；說明或截圖裡有什麼沒辦法在這裡做到（例如換資料欄位、顏色、地圖、圖片），
並建議到報表裡用 Copilot 或手動修改。
""";

    private async Task<string> NewReportIdAsync(CancellationToken ct)
    {
        for (var i = 0; i < 20; i++)
        {
            var id = NewId("report");
            if (await reports.GetAsync(id, ct) is null) return id;
        }
        throw new InvalidOperationException("無法產生報表識別碼。");
    }

    private static string NewId(string prefix)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
        var bytes = RandomNumberGenerator.GetBytes(8);
        return prefix + "-" + new string(bytes.Select(b => chars[b % chars.Length]).ToArray());
    }
}
