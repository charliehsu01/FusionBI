using System.Text.Json.Nodes;

namespace FusionBI.Application.Uploads;

/// <summary>要用瀏覽器下載的一個檔案（下載失敗時的備援）。</summary>
public sealed record OpenDataLink(string Label, string Url);

/// <summary>上傳的一個檔案。</summary>
public sealed record OpenDataFile(string Name, byte[] Bytes);

/// <summary>
/// 下載失敗時的備援：有些網站會擋伺服器程式的連線，但瀏覽器可以。
/// 管理員照畫面上的連結用瀏覽器下載檔案、再上傳，系統用和自動下載一樣的方式整理成公開資料集。
/// </summary>
public sealed partial class UploadService
{
    /// <summary>這份資料要用瀏覽器下載哪些檔案。</summary>
    public async Task<IReadOnlyList<OpenDataLink>> OpenDataLinksAsync(string key, CancellationToken ct)
    {
        RequireAdmin();
        var src = OpenDataCatalog.Find(key) ?? throw new KeyNotFoundException("不是內建清單裡的資料。");
        switch (src.Kind)
        {
            case OpenDataKind.ImfDataMapper:
                return [new("國家清單（countries）", ImfCountriesUrl), new($"指標資料（{src.Code}）", ImfUrl(src.Code!))];
            case OpenDataKind.WorldBank:
                return [new($"指標資料（{src.Code}）", WorldBankUrl(src.Code!))];
            case OpenDataKind.EcbRates:
                return [new("歷史匯率壓縮檔（eurofxref-hist.zip）", EcbHistoryUrl)];
        }
        // 政府資料開放平臺：查資料集 API 找到檔案網址；查不到就給資料集頁面
        try
        {
            var meta = await FetchMetaAsync(web ?? throw new InvalidOperationException(), src.DatasetId, ct);
            var links = (meta["distribution"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(d => (Desc: d["resourceDescription"]?.ToString()?.Trim() ?? "", Format: d["resourceFormat"]?.ToString()?.Trim().ToUpperInvariant() ?? "", Url: d["resourceDownloadUrl"]?.ToString() ?? ""))
                .Where(d => d.Format is "CSV" or "JSON" && (src.Resource is null || System.Text.RegularExpressions.Regex.IsMatch(d.Desc, src.Resource)))
                .Select(d => new OpenDataLink($"{d.Desc}（{d.Format}）", d.Url)).ToList();
            if (links.Count > 0) return links;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or UploadRuleException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // 連平臺都連不到：給資料集頁面，讓管理員自己找檔案
        }
        return [new("資料集頁面（請下載其中的 CSV 或 JSON 檔）", src.PageUrl)];
    }

    /// <summary>上傳用瀏覽器下載的檔案，整理成這份公開資料（和自動下載的結果一樣）。</summary>
    public async Task<OpenDataResult> ImportOpenDataFilesAsync(string key, IReadOnlyList<OpenDataFile> files, CancellationToken ct)
    {
        RequireAdmin();
        var src = OpenDataCatalog.Find(key) ?? throw new KeyNotFoundException("不是內建清單裡的資料。");
        if (files.Count == 0) throw new UploadRuleException("請選擇用瀏覽器下載的檔案。");
        if (files.Sum(f => f.Bytes.LongLength) > 200L * 1024 * 1024) throw new UploadRuleException("檔案超過 200 MB。");
        try
        {
            TypedTable table;
            string? modified = null;
            List<string> names = [.. files.Select(f => f.Name + "（瀏覽器下載）")];
            switch (src.Kind)
            {
                case OpenDataKind.ImfDataMapper:
                {
                    var countries = files.FirstOrDefault(f => JsonHas(f.Bytes, "countries"))
                        ?? throw new UploadRuleException("還需要「國家清單（countries）」這個檔案，請兩個檔案一起上傳。");
                    var values = files.FirstOrDefault(f => JsonHas(f.Bytes, "values"))
                        ?? throw new UploadRuleException($"還需要「指標資料（{src.Code}）」這個檔案，請兩個檔案一起上傳。");
                    (table, _, _) = await ImfAsync(new FileFetcher(url => url == ImfCountriesUrl ? countries.Bytes : values.Bytes), src, ct);
                    break;
                }
                case OpenDataKind.WorldBank:
                {
                    var file = files[0];
                    (table, _, modified) = await WorldBankAsync(new FileFetcher(_ => file.Bytes), src, ct);
                    break;
                }
                case OpenDataKind.EcbRates:
                {
                    var zip = files.FirstOrDefault(f => f.Bytes.Length > 4 && f.Bytes[0] == 0x50 && f.Bytes[1] == 0x4B)
                        ?? throw new UploadRuleException("請上傳歐洲央行的 eurofxref-hist.zip。");
                    (table, _, modified) = await EcbAsync(new FileFetcher(_ => zip.Bytes), ct);
                    break;
                }
                default:
                {
                    var tables = files.Select(f => LooksLikeJson(f.Bytes) ? JsonTable(f.Bytes) : TableFromFile(f)).ToList();
                    table = Merge(tables, src.DedupeBy);
                    break;
                }
            }
            return await SaveDownloadedAsync(src, table, names, modified, ct);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new UploadRuleException("檔案格式看不懂。請確認是照畫面上的連結下載的原始檔案，沒有另存或修改。");
        }
    }

    private static TypedTable TableFromFile(OpenDataFile f)
    {
        var raw = TabularFileReader.Read(f.Bytes, string.IsNullOrWhiteSpace(Path.GetExtension(f.Name)) ? f.Name + ".csv" : f.Name);
        return UploadTable.Build(raw, GuessHeaderRow(raw), null);
    }

    private static bool LooksLikeJson(byte[] b)
    {
        var text = System.Text.Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 64)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return text.StartsWith('[') || text.StartsWith('{');
    }

    private static bool JsonHas(byte[] bytes, string property)
    {
        if (!LooksLikeJson(bytes)) return false;
        try { return JsonNode.Parse(bytes) is JsonObject o && o.ContainsKey(property); }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>把上傳的檔案當成「下載結果」交給原本的轉換程式。</summary>
    private sealed class FileFetcher(Func<string, byte[]> pick) : IOpenDataFetcher
    {
        public string ApiBase => "";
        public Task<byte[]> GetAsync(string url, CancellationToken ct) => Task.FromResult(pick(url));
    }
}
