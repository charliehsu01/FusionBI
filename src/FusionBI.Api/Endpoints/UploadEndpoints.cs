using FusionBI.Application.Uploads;
using Microsoft.AspNetCore.Http.Features;

namespace FusionBI.Api.Endpoints;

/// <summary>自訂資料集：上傳 CSV / Excel、預覽、匯入、分享、刪除。</summary>
public static class UploadEndpoints
{
    /// <summary>上傳檔案時前端一定會帶這個標頭；跨站表單帶不了自訂標頭，可以擋掉 CSRF。</summary>
    private const string UploadHeader = "X-FusionBI-Upload";

    public sealed record PreviewOptionsBody(string? Sheet, int? HeaderRow, string? Encoding);

    /// <summary>測試連線 / 預覽：DatasetId = 正在編輯的資料集（密碼留空時沿用它的）。</summary>
    public sealed record OpenDataDownloadBody(IReadOnlyList<string> Keys);
    public sealed record OfflinePackExportBody(IReadOnlyList<string> Ids);
    public sealed record ClearPublicBody(bool OpenDataOnly);

    public sealed record DbProbeBody(PersonalDbInput Connection, string? DatasetId);

    public static void MapUploadEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/uploads").WithTags("Uploads");

        g.MapGet("/", async (UploadService uploads, CancellationToken ct) =>
            Results.Ok(new { items = await uploads.ListAsync(ct), quota = await uploads.QuotaAsync(ct), allowDatabase = await uploads.DbAllowedAsync(ct) }));

        g.MapGet("/share-targets", (UploadService uploads, CancellationToken ct) => uploads.ShareTargetsAsync(ct));

        // 第一步：上傳檔案、讀出前幾列讓使用者確認（檔案先暫存，確定匯入時再讀）
        g.MapPost("/preview", async (HttpRequest request, UploadService uploads, CancellationToken ct) =>
        {
            if (!request.Headers.ContainsKey(UploadHeader)) return Results.BadRequest(new { detail = "缺少上傳標頭。" });
            // 實際大小上限由設定決定（UploadService 會檢查），這裡先放寬框架預設的 30 MB
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = 1024L * 1024 * 1024;
            if (!request.HasFormContentType) return Results.BadRequest(new { detail = "請用表單上傳檔案。" });
            request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = 1024L * 1024 * 1024 }));
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Results.BadRequest(new { detail = "沒有收到檔案。" });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var options = new UploadPreviewOptions(form["sheet"].FirstOrDefault(),
                int.TryParse(form["headerRow"].FirstOrDefault(), out var h) ? h : 0, form["encoding"].FirstOrDefault());
            return Results.Ok(await uploads.PreviewAsync(ms.ToArray(), file.FileName, options, ct));
        }).DisableAntiforgery();

        // 換工作表、標題列、編碼時重新預覽（用同一份暫存檔）
        g.MapPost("/preview/{token}", async (string token, PreviewOptionsBody body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.PreviewTokenAsync(token, new UploadPreviewOptions(body.Sheet, body.HeaderRow ?? 1, body.Encoding), ct)));

        // 第二步：確定匯入（新資料集、取代或附加）
        g.MapPost("/", async (UploadCommit body, UploadService uploads, CancellationToken ct) =>
        {
            var ds = await uploads.CommitAsync(body, ct);
            // 事件紀錄：新建立的資料集 id（取代 / 附加時是原本的）
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.TargetId = ds.Id;
            return Results.Ok(ds);
        });

        // ── 公開資料集：政府開放資料下載與離線包（只有系統管理員） ──
        var od = g.MapGroup("/opendata").RequireAuthorization(Policies.Admin);
        od.MapGet("/sources", (UploadService uploads, CancellationToken ct) => uploads.OpenDataSourcesAsync(ct));
        od.MapPost("/download", async (OpenDataDownloadBody body, UploadService uploads, CancellationToken ct) =>
        {
            var results = await uploads.DownloadOpenDataAsync(body.Keys ?? [], ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit)
                audit.Detail = $"{results.Count(r => r.Ok)}/{results.Count} 成功：{string.Join("、", results.Select(r => r.Name))}";
            return Results.Ok(results);
        });
        // 下載失敗時的備援：列出要用瀏覽器下載的檔案、上傳下載好的檔案
        od.MapGet("/{key}/links", (string key, UploadService uploads, CancellationToken ct) => uploads.OpenDataLinksAsync(key, ct));
        od.MapPost("/{key}/files", async (string key, HttpRequest request, UploadService uploads, CancellationToken ct) =>
        {
            if (!request.Headers.ContainsKey(UploadHeader)) return Results.BadRequest(new { detail = "缺少上傳標頭。" });
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = 256L * 1024 * 1024;
            if (!request.HasFormContentType) return Results.BadRequest(new { detail = "請用表單上傳檔案。" });
            request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = 256L * 1024 * 1024 }));
            var form = await request.ReadFormAsync(ct);
            var files = new List<OpenDataFile>();
            foreach (var f in form.Files.Take(10))
            {
                using var ms = new MemoryStream();
                await f.CopyToAsync(ms, ct);
                files.Add(new OpenDataFile(Path.GetFileName(f.FileName), ms.ToArray()));
            }
            var result = await uploads.ImportOpenDataFilesAsync(key, files, ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.Detail = $"{key}：{string.Join("、", files.Select(f => f.Name))}";
            return Results.Ok(result);
        }).DisableAntiforgery();
        od.MapPost("/clear", async (ClearPublicBody body, UploadService uploads, CancellationToken ct) =>
        {
            var count = await uploads.ClearPublicAsync(body.OpenDataOnly, ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.Detail = $"{count} 份（{(body.OpenDataOnly ? "只有下載的公開資料" : "全部公開資料集")}）";
            return Results.Ok(new { deleted = count });
        });
        od.MapPost("/export", async (OfflinePackExportBody body, UploadService uploads, CancellationToken ct) =>
        {
            var (bytes, name) = await uploads.ExportOfflinePackAsync(body.Ids ?? [], ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.Detail = $"{body.Ids?.Count ?? 0} 份";
            return Results.File(bytes, "application/zip", name);
        });
        od.MapPost("/import", async (HttpRequest request, UploadService uploads, CancellationToken ct) =>
        {
            if (!request.Headers.ContainsKey(UploadHeader)) return Results.BadRequest(new { detail = "缺少上傳標頭。" });
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = 2048L * 1024 * 1024;
            if (!request.HasFormContentType) return Results.BadRequest(new { detail = "請用表單上傳檔案。" });
            request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = 2048L * 1024 * 1024 }));
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null) return Results.BadRequest(new { detail = "沒有收到檔案。" });
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var results = await uploads.ImportOfflinePackAsync(ms.ToArray(), ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit)
                audit.Detail = $"{file.FileName}：{results.Count(r => r.Ok)}/{results.Count} 成功";
            return Results.Ok(results);
        }).DisableAntiforgery();

        // ── 個人資料庫連線 ──
        g.MapGet("/database/connections", (UploadService uploads, CancellationToken ct) => uploads.DbConnectionsAsync(ct));

        g.MapPost("/database/objects", async (DbProbeBody body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.DbObjectsAsync(body.Connection, body.DatasetId, ct)));

        g.MapPost("/database/preview", async (DbProbeBody body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.DbPreviewAsync(body.Connection, body.DatasetId, ct)));

        g.MapPost("/database", async (PersonalDbCreate body, UploadService uploads, CancellationToken ct) =>
        {
            var ds = await uploads.DbCreateAsync(body, ct);
            if (FusionBI.Application.Audit.AuditScope.Current is { } audit) { audit.TargetId = ds.Id; audit.Detail = ds.Database?.Host; }
            return Results.Ok(ds);
        });

        g.MapPut("/{id}/database", async (string id, PersonalDbInput body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.DbUpdateAsync(id, body, ct)));

        g.MapPatch("/{id}", async (string id, UploadUpdate body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.UpdateAsync(id, body, ct)));

        g.MapDelete("/{id}", async (string id, UploadService uploads, CancellationToken ct) =>
        {
            await uploads.DeleteAsync(id, ct);
            return Results.NoContent();
        });
    }
}
