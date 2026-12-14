using System.Text.Json.Nodes;
using FusionBI.Api.Export;
using FusionBI.Api.Infrastructure;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Ai;
using FusionBI.Application.Catalog;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Application.Settings;
using FusionBI.Application.Sources;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.Api.Endpoints;

public sealed record RunReportRequest(
    Dictionary<string, JsonNode?>? Parameters,
    List<FilterSpec>? Filters,
    string? PageId,
    bool Refresh = false);

public sealed record RunDraftRequest(ReportSpec Spec, Dictionary<string, JsonNode?>? Parameters, List<FilterSpec>? Filters, string? PageId, bool Refresh = false);

public sealed record PreviewRequest(string Source, string Tool, JsonObject? Args, string? Sql);

public sealed record QueryRequest(List<DatasetSpec> Datasets, string Sql, Dictionary<string, JsonNode?>? Parameters, List<DerivedTable>? Views = null);

public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/status", async (ISettingsStore store, ILlmClientFactory llm, CancellationToken ct) =>
        {
            var s = await store.GetAsync(ct);
            var client = await llm.CreateAsync(ct);
            return Results.Ok(new
            {
                version = typeof(Program).Assembly.GetName().Version?.ToString(),
                llm = new { configured = client is not null, provider = s.Llm.Provider, model = client?.DisplayName },
                sources = s.Sources.Select(x => new { x.Id, x.Name, x.Kind, x.Enabled }),
            });
        }).WithTags("System");
        return api;
    }
}

public static class SettingsEndpoints
{
    public static RouteGroupBuilder MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        // 資料來源連線、AI 模型與金鑰：只有管理員能查看與修改
        var g = api.MapGroup("/settings").WithTags("Settings").RequireAuthorization(Policies.Admin);

        g.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetMaskedAsync(ct));

        g.MapPut("/llm", (LlmSettings body, SettingsService s, CancellationToken ct) => s.UpdateLlmAsync(body, ct));

        g.MapPost("/llm/test", async (LlmSettings body, SettingsService s, ILlmClientFactory factory, CancellationToken ct) =>
        {
            var merged = await s.MergeLlmAsync(body, ct);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var client = factory.Create(merged);
                var r = await client.CompleteAsync(new LlmRequest(
                    "你是連線測試程式。", [LlmMessage.User("請只回覆兩個字：成功")], []), ct);
                return Results.Ok(new { ok = true, model = client.DisplayName, reply = r.Text, elapsedMs = sw.ElapsedMilliseconds });
            }
            catch (Exception ex) when (ex is LlmProviderException or LlmNotConfiguredException or HttpRequestException or TaskCanceledException)
            {
                return Results.Ok(new { ok = false, error = ex.Message, elapsedMs = sw.ElapsedMilliseconds });
            }
        });

        // 金鑰狀態：只回傳來源與遮罩後的提示（前 7 碼 + 末 4 碼），完整金鑰永遠不會送到瀏覽器
        g.MapGet("/llm/key-status", async (ISettingsStore store, CancellationToken ct) =>
        {
            var llm = (await store.GetAsync(ct)).Llm;
            return Results.Ok(new
            {
                anthropic = KeyStatus.Of(llm.Anthropic.ApiKey, "ANTHROPIC_API_KEY"),
                azureOpenAi = KeyStatus.Of(llm.AzureOpenAi.ApiKey, "AZURE_OPENAI_API_KEY"),
            });
        });

        // 單一登入（Entra ID）
        g.MapPut("/entra", (EntraIdSettings body, SettingsService s, CancellationToken ct) => s.UpdateEntraIdAsync(body, ct));
        g.MapPost("/entra/test", async (EntraIdSettings body, HttpContext http, SettingsService s, FusionBI.Infrastructure.Auth.EntraIdClient entra, CancellationToken ct) =>
        {
            var merged = await s.MergeEntraIdAsync(body, ct);
            var redirectUri = AuthEndpoints.EntraRedirectUri(http.Request, merged);
            if (!merged.IsConfigured)
                return Results.Ok(new { ok = false, message = merged.Mode == EntraLoginMode.Spa ? "請先填寫租用戶識別碼與應用程式（用戶端）識別碼。" : "請先填寫租用戶識別碼、應用程式（用戶端）識別碼與用戶端密碼。", redirectUri });
            try
            {
                return Results.Ok(new { ok = true, message = await entra.TestAsync(merged, ct), redirectUri });
            }
            catch (FusionBI.Infrastructure.Auth.EntraLoginException e)
            {
                return Results.Ok(new { ok = false, message = e.Message, redirectUri });
            }
        });

        g.MapPut("/general", (GeneralSettings body, SettingsService s, CancellationToken ct) => s.UpdateGeneralAsync(body, ct));
        return api;
    }
}

public static class SourceEndpoints
{
    public static RouteGroupBuilder MapSourceEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/sources").WithTags("Data sources");

        g.MapPost("/", (DataSourceConnection body, SettingsService s, CancellationToken ct) => s.UpsertSourceAsync(body, ct))
            .RequireAuthorization(Policies.Admin);

        g.MapPut("/{id}", (string id, DataSourceConnection body, SettingsService s, CancellationToken ct) =>
        {
            body.Id = id;
            return s.UpsertSourceAsync(body, ct);
        }).RequireAuthorization(Policies.Admin);

        g.MapDelete("/{id}", async (string id, SettingsService s, CancellationToken ct) =>
            await s.DeleteSourceAsync(id, ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(Policies.Admin);

        // 測試尚未儲存的設定（會合併已存的機密）
        g.MapPost("/test", async (DataSourceConnection body, SettingsService s, DataSourceService sources, CancellationToken ct) =>
            await sources.TestAsync(await s.MergeSourceAsync(body, ct), ct))
            .RequireAuthorization(Policies.Admin);

        g.MapGet("/{id}/tools", (string id, DataSourceService sources, CancellationToken ct) => sources.ListToolsAsync(id, ct))
            .RequireAuthorization(Policies.Admin);

        // 一般員工也可以：用管理員定義好的連線預覽資料

        // 資料檢視：直接取一次資料（可選擇在結果上跑 SQL）
        g.MapPost("/preview", async (PreviewRequest body, ReportExecutionService exec, CancellationToken ct) =>
        {
            var ds = new DatasetSpec { Name = "data", Source = body.Source, Tool = body.Tool, Args = body.Args ?? new JsonObject() };
            var sql = string.IsNullOrWhiteSpace(body.Sql) ? "SELECT * FROM data LIMIT 500" : body.Sql;
            var (result, datasets) = await exec.QueryAsync(new AdHocQuery([ds], sql), 500, ct);
            return Results.Ok(new { result, datasets });
        });

        return api;
    }
}

public static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/catalog", (CatalogService c, bool? refresh, CancellationToken ct) => c.GetAsync(refresh ?? false, ct))
            .WithTags("Catalog");

        api.MapGet("/model", (IModelStore m, CancellationToken ct) => m.GetAsync(ct)).WithTags("Catalog");
        api.MapPut("/model", async (SemanticModel body, IModelStore m, CancellationToken ct) =>
        {
            await m.SaveAsync(body, ct);
            return Results.Ok(body);
        }).WithTags("Catalog");

        return api;
    }
}

public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/reports").WithTags("Reports");

        g.MapGet("/", (IReportRepository repo, CancellationToken ct) => repo.ListAsync(ct));

        g.MapGet("/{id}", async (string id, IReportRepository repo, CancellationToken ct) =>
            await repo.GetAsync(id, ct) is { } spec ? Results.Ok(spec) : Results.NotFound());

        g.MapPut("/{id}", async (string id, ReportSpec spec, IReportRepository repo, ISettingsStore settings, CancellationToken ct) =>
        {
            spec.Id = id;
            spec.Version = ReportSpec.CurrentVersion;
            var sources = (await settings.GetAsync(ct)).Sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var errors = SpecValidator.Validate(spec, sources);
            if (errors.Count > 0) return Validation.Problem(errors);
            await repo.SaveAsync(spec, ct);
            return Results.Ok(spec);
        });

        g.MapDelete("/{id}", async (string id, IReportRepository repo, CancellationToken ct) =>
            await repo.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        g.MapPost("/{id}/run", async (string id, RunReportRequest? body, IReportRepository repo, ReportExecutionService exec, CancellationToken ct) =>
        {
            var spec = await repo.GetAsync(id, ct);
            if (spec is null) return Results.NotFound();
            return Results.Ok(await exec.RunAsync(spec, new RunOptions(body?.Parameters, body?.Filters, body?.PageId, body?.Refresh ?? false), ct));
        });

        // ---------- 發佈：快照 JSON、常駐顯示、獨立 HTML ----------
        g.MapPost("/{id}/publish", async (string id, PublishService publish, CancellationToken ct) =>
        {
            var snap = await publish.PublishAsync(id, ct);
            return Results.Ok(new { id, snap.PublishedAt, pages = snap.Pages.Count });
        });

        g.MapGet("/{id}/snapshot", async (string id, ISnapshotStore store, CancellationToken ct) =>
            await store.GetAsync(id, ct) is { } snap ? Results.Ok(snap) : Results.NotFound());

        g.MapGet("/snapshots", (ISnapshotStore store, CancellationToken ct) => store.ListAsync(ct));

        g.MapGet("/{id}/export.html", async (string id, bool? refresh, ISnapshotStore store, PublishService publish, IWebHostEnvironment env, CancellationToken ct) =>
        {
            var snap = refresh == true ? await publish.PublishAsync(id, ct) : await store.GetAsync(id, ct) ?? await publish.PublishAsync(id, ct);
            var vendor = env.WebRootFileProvider.GetFileInfo("vendor/echarts.min.js");
            string? echarts = null;
            if (vendor.Exists)
            {
                await using var stream = vendor.CreateReadStream();
                using var reader = new StreamReader(stream);
                echarts = await reader.ReadToEndAsync(ct);
            }
            return Results.File(System.Text.Encoding.UTF8.GetBytes(StandaloneHtml.Render(snap, echarts)), "text/html; charset=utf-8", $"{id}.html");
        });

        // 執行尚未存檔的規格（編輯中 / AI 草稿預覽）
        g.MapPost("/run-draft", async (RunDraftRequest body, ReportExecutionService exec, CancellationToken ct) =>
        {
            var errors = SpecValidator.Validate(body.Spec, forExecution: true);
            if (errors.Count > 0) return Validation.Problem(errors);
            return Results.Ok(await exec.RunAsync(body.Spec, new RunOptions(body.Parameters, body.Filters, body.PageId, body.Refresh), ct));
        });

        // 單一 SQL 查詢（視覺效果編輯器的 SQL 試跑）
        g.MapPost("/query", async (QueryRequest body, ReportExecutionService exec, ISettingsStore settings, CancellationToken ct) =>
        {
            if (!SqlGuard.IsSingleSelect(body.Sql)) return Validation.Problem(["SQL 只能是單一 SELECT / WITH 查詢。"]);
            var max = (await settings.GetAsync(ct)).General.MaxRowsPerVisual;
            var (result, datasets) = await exec.QueryAsync(new AdHocQuery(body.Datasets, body.Sql, body.Parameters, body.Views), max, ct);
            return Results.Ok(new { result, datasets });
        });

        return api;
    }
}

public static class AiEndpoints
{
    public static RouteGroupBuilder MapAiEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/ai").WithTags("AI");

        g.MapPost("/ask", async (AskRequest body, AskService ask, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Question)) return Validation.Problem(["請輸入問題。"]);
            return Results.Ok(await ask.AskAsync(body, ct));
        });

        g.MapPost("/generate-report", async (GenerateReportRequest body, ReportAuthoringService authoring, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Prompt)) return Validation.Problem(["請描述想要的報表。"]);
            return Results.Ok(await authoring.GenerateAsync(body, ct));
        });

        return api;
    }
}


/// <summary>描述 LLM 金鑰從哪裡來（設定頁 / ${ENV} / 預設環境變數），以遮罩提示呈現。</summary>
public sealed record KeyStatus(string Source, string? EnvVar, string? Hint, int Length)
{
    public static KeyStatus Of(string? stored, string fallbackEnv)
    {
        if (!string.IsNullOrWhiteSpace(stored))
        {
            var m = System.Text.RegularExpressions.Regex.Match(stored, @"^\$\{([A-Za-z_][A-Za-z0-9_]*)\}$");
            if (m.Success)
            {
                var v = Environment.GetEnvironmentVariable(m.Groups[1].Value);
                return string.IsNullOrWhiteSpace(v) ? new("missing", m.Groups[1].Value, null, 0) : new("env", m.Groups[1].Value, Mask(v), v.Length);
            }
            var expanded = EnvExpander.Expand(stored) ?? "";
            return new("settings", null, Mask(expanded), expanded.Length);
        }
        var env = Environment.GetEnvironmentVariable(fallbackEnv);
        return string.IsNullOrWhiteSpace(env) ? new("none", fallbackEnv, null, 0) : new("env", fallbackEnv, Mask(env), env.Length);
    }

    private static string Mask(string v)
    {
        v = v.Trim();
        return v.Length <= 12 ? new string('•', v.Length) : $"{v[..7]}…{v[^4..]}";
    }
}
