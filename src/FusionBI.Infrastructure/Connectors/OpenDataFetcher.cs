using FusionBI.Application.Uploads;
using Microsoft.Extensions.Configuration;

namespace FusionBI.Infrastructure.Connectors;

/// <summary>
/// 從政府資料開放平臺下載檔案（只有可以上網的環境用得到；離線的正式機用「匯入離線包」）。
/// 只允許 http / https，每個檔案最多 200 MB。政府資料開放平臺的網址可以用設定 OpenData:ApiBase 改；
/// 所有來源都要經過內部鏡像站時設定 OpenData:MirrorBase。
/// </summary>
public sealed class OpenDataFetcher(IHttpClientFactory http, IConfiguration config) : IOpenDataFetcher
{
    public const string HttpClientName = "opendata";
    private const long MaxBytes = 200L * 1024 * 1024;

    /// <summary>像一般瀏覽器的識別（部分政府與國際組織網站會擋程式的請求），後面標明 FusionBI。</summary>
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 FusionBI/1.0";

    /// <summary>網路暫時斷線、對方忙碌（429 / 5xx）時重試的間隔。</summary>
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    public string ApiBase => config["OpenData:ApiBase"] is { Length: > 0 } v ? v.TrimEnd('/') + "/" : "https://data.gov.tw/api/v2/rest/dataset/";

    public async Task<byte[]> GetAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new ArgumentException($"不支援的網址：{url}");
        // 設定 OpenData:MirrorBase 時改走內部鏡像站（或測試站）：https://主機/路徑 → {MirrorBase}/主機/路徑
        if (config["OpenData:MirrorBase"] is { Length: > 0 } mirror && Uri.TryCreate($"{mirror.TrimEnd('/')}/{uri.Host}{uri.PathAndQuery}", UriKind.Absolute, out var mirrored))
            uri = mirrored;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await DownloadAsync(uri, ct);
            }
            catch (Exception ex) when (attempt < RetryDelays.Length && IsTransient(ex) && !ct.IsCancellationRequested)
            {
                await Task.Delay(RetryDelays[attempt], ct);
            }
        }
    }

    /// <summary>值得重試的錯誤：連線被切斷、逾時、對方太忙（429）或伺服器錯誤（5xx）；403 / 404 重試也沒用。</summary>
    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } code } => (int)code == 429 || (int)code >= 500,
        IOException or TaskCanceledException => true,
        _ => false,
    };

    private async Task<byte[]> DownloadAsync(Uri uri, CancellationToken ct)
    {
        var client = http.CreateClient(HttpClientName);
        using var res = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode} {res.ReasonPhrase}（{uri.Host}）", null, res.StatusCode);
        if (res.Content.Headers.ContentLength > MaxBytes) throw new HttpRequestException("檔案超過 200 MB。", null, System.Net.HttpStatusCode.RequestEntityTooLarge);
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > MaxBytes) throw new HttpRequestException("檔案超過 200 MB。", null, System.Net.HttpStatusCode.RequestEntityTooLarge);
        }
        return ms.ToArray();
    }
}
