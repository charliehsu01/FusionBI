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
        var provider = app.Environment.WebRootFileProvider;
        string? template = null;
        DateTimeOffset cachedAt = default;

        return app.MapFallback(async (HttpContext http) =>
        {
            // 不存在的 API 路徑回 404，不要回前端頁面
            if (http.Request.Path.StartsWithSegments("/api"))
                return Results.NotFound();

            var file = provider.GetFileInfo("index.html");
            if (!file.Exists)
                return Results.Text("前端尚未建置：請在 web 資料夾執行 npm run build（開發時請改開 http://localhost:5173）。",
                    "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound);

            // 前端重新建置（index.html 改變）時重新讀取，不必重啟後端
            if (template is null || file.LastModified != cachedAt)
            {
                template = await ReadAsync(file);
                cachedAt = file.LastModified;
            }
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
        {
            // 已經有資料：內建範例（samples/ 底下，系統擁有、介面上不能修改）跟著新版本更新——
            // 缺少的補上、內容不同的換成新版；不動使用者的報表、設定與其他資料夾（例如 opendata/）。
            // 資料庫裡的範例報表是否跟著更新，由 DatabaseInitializer 依「使用者有沒有改過」決定。
            var (added, updated) = SyncSamples(Path.Combine(seed, "samples"), Path.Combine(dataDirectory, "samples"));
            if (added + updated > 0)
                logger.LogInformation("內建範例檔：新增 {Added} 個、更新 {Updated} 個（{DataDirectory}）", added, updated, dataDirectory);
            return;
        }

        foreach (var src in Directory.EnumerateFiles(seed, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(dataDirectory, Path.GetRelativePath(seed, src));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest)) File.Copy(src, dest);
        }
        logger.LogInformation("已把範例資料複製到資料資料夾 {DataDirectory}", dataDirectory);
    }

    /// <summary>把隨程式發佈的內建範例同步到資料資料夾：缺少的補上、內容不同的覆蓋（不刪除任何檔案）。</summary>
    internal static (int Added, int Updated) SyncSamples(string seedSamples, string destSamples)
    {
        int added = 0, updated = 0;
        if (!Directory.Exists(seedSamples)) return (0, 0);
        foreach (var src in Directory.EnumerateFiles(seedSamples, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destSamples, Path.GetRelativePath(seedSamples, src));
            if (File.Exists(dest))
            {
                if (SameContent(src, dest)) continue;
                File.Copy(src, dest, overwrite: true);
                updated++;
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest);
                added++;
            }
        }
        return (added, updated);
    }

    private static bool SameContent(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }
}
