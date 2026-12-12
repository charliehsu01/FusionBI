using System.Net;
using Microsoft.Extensions.FileProviders;

namespace FusionBI.Api.Infrastructure;

/// <summary>
/// 提供前端 SPA：前端與 API 同一個站台（同網域、同 cookie，不需要 CORS）。
/// 回傳 index.html 時把 &lt;base href="/"&gt; 換成實際的站台路徑（例如 IIS 虛擬目錄 /FusionBI/），
/// 所以同一份建置結果放在站台根目錄或任何子目錄都能運作，不需要針對部署路徑重新建置前端。
/// </summary>
public static class SpaHost
{
    private const string BaseTag = "<base href=\"/\" />";

    public static IEndpointConventionBuilder MapSpaFallback(this WebApplication app)
    {
        var file = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
        string? template = null;

        return app.MapFallback(async (HttpContext http) =>
        {
            // 不存在的 API 路徑回 404，不要回前端頁面
            if (http.Request.Path.StartsWithSegments("/api"))
                return Results.NotFound();

            if (!file.Exists)
                return Results.Text("前端尚未建置：請在 web 資料夾執行 npm run build（開發時請改開 http://localhost:5173）。",
                    "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound);

            template ??= await ReadAsync(file);
            var basePath = WebUtility.HtmlEncode(http.Request.PathBase.Value?.TrimEnd('/') + "/");
            http.Response.Headers.CacheControl = "no-cache"; // index.html 不快取，更新版本後使用者會拿到新的資源檔名
            return Results.Content(template.Replace(BaseTag, $"<base href=\"{basePath}\" />", StringComparison.Ordinal),
                "text/html; charset=utf-8");
        });
    }

    private static async Task<string> ReadAsync(IFileInfo file)
    {
        await using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// 第一次部署：資料資料夾是空的時候，把隨程式發佈的範例資料（seed-data）複製過去。
    /// 已經有資料就不動（不會覆蓋使用者的報表與設定）。
    /// </summary>
    public static void SeedDataDirectory(string contentRoot, string dataDirectory, ILogger logger)
    {
        var seed = Path.Combine(contentRoot, "seed-data");
        if (!Directory.Exists(seed)) return;
        Directory.CreateDirectory(dataDirectory);
        if (File.Exists(Path.Combine(dataDirectory, "model.json")) || Directory.Exists(Path.Combine(dataDirectory, "reports")))
            return;

        foreach (var src in Directory.EnumerateFiles(seed, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(dataDirectory, Path.GetRelativePath(seed, src));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest)) File.Copy(src, dest);
        }
        logger.LogInformation("已把範例資料複製到資料資料夾 {DataDirectory}", dataDirectory);
    }
}
