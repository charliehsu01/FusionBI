using FusionBI.Application.Uploads;
using Microsoft.AspNetCore.Http.Features;

namespace FusionBI.Api.Endpoints;

/// <summary>自訂資料集：上傳 CSV / Excel、預覽、匯入、分享、刪除。</summary>
public static class UploadEndpoints
{
    /// <summary>上傳檔案時前端一定會帶這個標頭；跨站表單帶不了自訂標頭，可以擋掉 CSRF。</summary>
    private const string UploadHeader = "X-FusionBI-Upload";

    public sealed record PreviewOptionsBody(string? Sheet, int? HeaderRow, string? Encoding);

    public static void MapUploadEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/uploads").WithTags("Uploads");

        g.MapGet("/", async (UploadService uploads, CancellationToken ct) =>
            Results.Ok(new { items = await uploads.ListAsync(ct), quota = await uploads.QuotaAsync(ct) }));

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
            Results.Ok(await uploads.CommitAsync(body, ct)));

        g.MapPatch("/{id}", async (string id, UploadUpdate body, UploadService uploads, CancellationToken ct) =>
            Results.Ok(await uploads.UpdateAsync(id, body, ct)));

        g.MapDelete("/{id}", async (string id, UploadService uploads, CancellationToken ct) =>
        {
            await uploads.DeleteAsync(id, ct);
            return Results.NoContent();
        });
    }
}
