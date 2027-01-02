using FusionBI.Application.Migrations;
using FusionBI.Application.Uploads;
using Microsoft.AspNetCore.Http.Features;

namespace FusionBI.Api.Endpoints;

public sealed record MigrationAiRequest(List<string>? Names);
public sealed record MigrationGenerateRequest(string? Title);
public sealed record MigrationScreenshotRequest(string? Image);
public sealed record MigrationLayoutRequest(string? Instruction);

/// <summary>轉移報表（Tableau 工作簿 → FusionBI 報表）：只有系統管理員能用。</summary>
public static class MigrationEndpoints
{
    /// <summary>和自訂資料集一樣：前端一定會帶這個標頭，擋掉跨站表單。</summary>
    private const string UploadHeader = "X-FusionBI-Upload";

    public static void MapMigrationEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/migrations").WithTags("Migrations").RequireAuthorization(Policies.Admin);

        g.MapGet("/", (MigrationService s, CancellationToken ct) => s.ListAsync(ct));

        g.MapPost("/", async (HttpRequest request, MigrationService s, IUserContext user, CancellationToken ct) =>
        {
            if (!request.Headers.ContainsKey(UploadHeader)) return Results.BadRequest(new { detail = "缺少上傳標頭。" });
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = TableauWorkbookParser.MaxFileBytes + 1024 * 1024;
            if (!request.HasFormContentType) return Results.BadRequest(new { detail = "請用表單上傳檔案。" });
            request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = TableauWorkbookParser.MaxFileBytes }));
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Results.BadRequest(new { detail = "沒有收到檔案。" });
            if (file.Length > TableauWorkbookParser.MaxFileBytes) return Results.BadRequest(new { detail = "檔案太大（上限 100 MB）。" });
            // 檔案只在記憶體裡解析，不存檔
            await using var stream = file.OpenReadStream();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            ms.Position = 0;
            var created = await s.CreateAsync(ms, file.FileName, user.UserId, user.DisplayName, ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) { audit.TargetId = created.Id; audit.Detail = created.FileName; }
            return Results.Ok(created);
        }).DisableAntiforgery();

        // 用內建的測試工作簿試試：資料表對應到內建的練習資料
        g.MapPost("/sample", async (MigrationService s, IUserContext user,
            Microsoft.Extensions.Options.IOptions<FusionBI.Infrastructure.Persistence.StorageOptions> storage, CancellationToken ct) =>
        {
            var path = Path.Combine(storage.Value.DataDirectory, "samples", "migration", "sample.twbx");
            if (!File.Exists(path)) return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "找不到資源", detail: "找不到範例工作簿（samples/migration/sample.twbx）。");
            await using var f = File.OpenRead(path);
            var created = await s.CreateSampleAsync(f, user.UserId, user.DisplayName, ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.TargetId = created.Id;
            return Results.Ok(created);
        });

        g.MapGet("/{id}", (string id, MigrationService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPut("/{id}", (string id, MigrationUpdate body, MigrationService s, CancellationToken ct) => s.UpdateAsync(id, body, ct));
        g.MapPost("/{id}/suggest", (string id, MigrationService s, CancellationToken ct) => s.SuggestAsync(id, ct));
        g.MapGet("/{id}/preview", (string id, MigrationService s, CancellationToken ct) => s.PreviewAsync(id, ct));
        g.MapPost("/{id}/calcs/ai", (string id, MigrationAiRequest? body, MigrationService s, CancellationToken ct) =>
            s.ConvertWithAiAsync(id, body?.Names, ct));
        g.MapPost("/{id}/generate", async (string id, MigrationGenerateRequest? body, MigrationService s, ReportGuard guard, CancellationToken ct) =>
        {
            var (record, spec) = await s.GenerateAsync(id, body?.Title ?? "", guard.NewOwner(), ct);
            return Results.Ok(new { record, reportId = spec.Id });
        });
        // 原儀表板截圖（index = 工作簿裡儀表板的順序）
        g.MapPut("/{id}/dashboards/{index:int}/screenshot", (string id, int index, MigrationScreenshotRequest body, MigrationService s, CancellationToken ct) =>
            s.SaveScreenshotAsync(id, index, body.Image ?? "", ct));
        g.MapGet("/{id}/dashboards/{index:int}/screenshot", async (string id, int index, MigrationService s, HttpResponse response, CancellationToken ct) =>
        {
            var shot = await s.GetScreenshotAsync(id, index, ct);
            if (shot is null) return Results.NotFound();
            response.Headers.CacheControl = "private, no-store";
            return Results.File(shot.Bytes(), shot.MediaType);
        });
        g.MapDelete("/{id}/dashboards/{index:int}/screenshot", (string id, int index, MigrationService s, CancellationToken ct) =>
            s.DeleteScreenshotAsync(id, index, ct));
        // AI 依截圖調整這一頁的版面 / 還原
        g.MapPost("/{id}/dashboards/{index:int}/layout/ai", async (string id, int index, MigrationLayoutRequest? body, MigrationService s, CancellationToken ct) =>
        {
            var r = await s.AdjustLayoutAsync(id, index, body?.Instruction, ct);
            return Results.Ok(new { record = r.Record, note = r.Note, changed = r.Changed });
        });
        g.MapPost("/{id}/dashboards/{index:int}/layout/undo", (string id, int index, MigrationService s, CancellationToken ct) =>
            s.UndoLayoutAsync(id, index, ct));
        g.MapPost("/{id}/complete", (string id, MigrationService s, CancellationToken ct) => s.CompleteAsync(id, ct));
        g.MapDelete("/{id}", async (string id, MigrationService s, CancellationToken ct) =>
            await s.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}
