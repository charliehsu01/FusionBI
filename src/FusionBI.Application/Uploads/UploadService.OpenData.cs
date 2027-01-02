using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Application.Common;
using FusionBI.Domain.Uploads;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Uploads;

/// <summary>向外部網站取檔案（政府資料開放平臺）。離線環境會失敗，由呼叫端顯示清楚的說明。</summary>
public interface IOpenDataFetcher
{
    /// <summary>資料集 API 的網址前綴，後面接資料集編號（預設 https://data.gov.tw/api/v2/rest/dataset/）。</summary>
    string ApiBase { get; }
    Task<byte[]> GetAsync(string url, CancellationToken ct);
}

/// <summary>內建清單的一項，加上這台伺服器上目前的狀態。</summary>
public sealed record OpenDataSourceInfo(
    string Key, string Name, string Provider, string Description, string Category, string PageUrl, string License,
    string? DatasetId, int? RowCount, string? ModifiedDate, DateTimeOffset? DownloadedAt);

/// <summary>下載或匯入一項的結果。</summary>
public sealed record OpenDataResult(string Key, string Name, bool Ok, string? DatasetId, int RowCount, bool Created, string? Error);

/// <summary>離線包（zip）裡的清單：manifest.json。</summary>
public sealed record OfflinePackManifest(int Version, DateTimeOffset ExportedAt, string? ExportedBy, IReadOnlyList<OfflinePackItem> Datasets);

public sealed record OfflinePackItem(
    string File, string Name, string TableName, string? Description,
    IReadOnlyList<UploadColumn> Columns, int RowCount, string? SourceFileName, OpenDataInfo? OpenData);

public sealed partial class UploadService
{
    private const string ManifestName = "manifest.json";
    private const int PackVersion = 1;

    // ───────────── 政府開放資料：下載 ─────────────

    /// <summary>內建清單與每一項在這台伺服器上的狀態（有沒有下載過、資料多新）。</summary>
    public async Task<IReadOnlyList<OpenDataSourceInfo>> OpenDataSourcesAsync(CancellationToken ct)
    {
        RequireAdmin();
        var publics = (await store.ListAsync(ct)).Where(d => d.OpenData is not null).ToList();
        return OpenDataCatalog.Sources.Select(s =>
        {
            var ds = publics.FirstOrDefault(d => d.OpenData!.Key == s.Key);
            return new OpenDataSourceInfo(s.Key, s.Name, s.Provider, s.Description, s.Category, s.PageUrl, s.License,
                ds?.Id, ds?.RowCount, ds?.OpenData?.ModifiedDate, ds?.OpenData?.DownloadedAt);
        }).ToList();
    }

    /// <summary>
    /// 從政府資料開放平臺下載選好的資料，存成公開資料集（所有人都能用）；已經下載過的直接更新同一份資料集。
    /// 每一項各自成功或失敗，不會因為一項失敗就全部停下。
    /// </summary>
    public async Task<IReadOnlyList<OpenDataResult>> DownloadOpenDataAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        RequireAdmin();
        var fetcher = web ?? throw new InvalidOperationException("沒有設定下載功能。");
        var results = new List<OpenDataResult>();
        var metaCache = new Dictionary<string, JsonObject>();
        foreach (var key in keys.Distinct())
        {
            var src = OpenDataCatalog.Find(key);
            if (src is null) { results.Add(new(key, key, false, null, 0, false, "不是內建清單裡的資料。")); continue; }
            try
            {
                TypedTable table;
                List<string> files;
                string? modified;
                if (src.Kind == OpenDataKind.DataGovTw)
                {
                    if (!metaCache.TryGetValue(src.DatasetId, out var meta))
                        metaCache[src.DatasetId] = meta = await FetchMetaAsync(fetcher, src.DatasetId, ct);
                    (table, files) = await DownloadTableAsync(fetcher, src, meta, ct);
                    modified = meta["modifiedDate"]?.GetValue<string>();
                }
                else (table, files, modified) = await DownloadInternationalAsync(fetcher, src, ct);
                results.Add(await SaveDownloadedAsync(src, table, files, modified, ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "下載公開資料 {Key} 失敗", src.Key);
                results.Add(new(src.Key, src.Name, false, null, 0, false, DownloadError(ex)));
            }
        }
        return results;
    }

    /// <summary>下載（或上傳）好的表格存成公開資料集。</summary>
    private async Task<OpenDataResult> SaveDownloadedAsync(OpenDataSource src, TypedTable table, List<string> files, string? modified, CancellationToken ct)
    {
        if (src.YmdDateColumn is { } dateCol) table = YmdToDate(table, dateCol);
        if (table.Rows.Count == 0) throw new UploadRuleException("下載到的資料是空的。");
        var info = new OpenDataInfo
        {
            Key = src.Key, DatasetId = src.Kind == OpenDataKind.DataGovTw ? src.DatasetId : src.Code ?? src.Key, Provider = src.Provider,
            SourceUrl = src.PageUrl, License = src.License, ModifiedDate = modified, Files = files, DownloadedAt = DateTimeOffset.UtcNow,
        };
        var (ds, created) = await SavePublicAsync(src.Key, src.Name, src.Key, src.Description, table.Columns, table.Rows, src.Provider, info, ct);
        logger.LogInformation("{User} 下載公開資料 {Key}（{Rows} 列，{Files} 個檔案）", user.DisplayName, src.Key, ds.RowCount, files.Count);
        return new(src.Key, src.Name, true, ds.Id, ds.RowCount, created, null);
    }

    internal static async Task<JsonObject> FetchMetaAsync(IOpenDataFetcher fetcher, string datasetId, CancellationToken ct)
    {
        var bytes = await fetcher.GetAsync(fetcher.ApiBase + Uri.EscapeDataString(datasetId), ct);
        var root = JsonNode.Parse(bytes) as JsonObject;
        return root?["result"] as JsonObject ?? throw new UploadRuleException($"政府資料開放平臺沒有回傳資料集 {datasetId} 的資訊。");
    }

    /// <summary>找出要的 CSV 檔、下載、轉成表格；每年一個檔案的資料集合併成一份。</summary>
    internal static async Task<(TypedTable Table, List<string> Files)> DownloadTableAsync(IOpenDataFetcher fetcher, OpenDataSource src, JsonObject meta, CancellationToken ct)
    {
        var dist = (meta["distribution"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(d => (Desc: d["resourceDescription"]?.GetValue<string>()?.Trim() ?? "",
                          Format: d["resourceFormat"]?.GetValue<string>()?.Trim().ToUpperInvariant() ?? "",
                          Url: d["resourceDownloadUrl"]?.GetValue<string>() ?? ""))
            .Where(d => Uri.TryCreate(d.Url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")
            .Where(d => src.Resource is null || Regex.IsMatch(d.Desc, src.Resource))
            .ToList();
        var matches = dist.Where(d => d.Format == "CSV").ToList();
        // 備用：同一份資料的 JSON 檔（有些機關的 CSV 下載網址會擋程式或暫時壞掉）
        var jsons = dist.Where(d => d.Format == "JSON").ToList();
        if (matches.Count == 0 && jsons.Count == 0) throw new UploadRuleException("平臺上找不到這份資料的 CSV 檔，可能已經改版或下架。");

        if (src.MergeByYear)
        {
            // 同一年有好幾個（例如修正版）時，用平臺上排在後面的
            matches = matches.Select((d, i) => (d, i, Year: OpenDataCatalog.YearOf(d.Desc)))
                .Where(x => x.Year is not null).GroupBy(x => x.Year).Select(g => g.MaxBy(x => x.i).d).ToList();
            if (matches.Count == 0) throw new UploadRuleException("平臺上的檔案名稱看不出年度，無法合併。");
        }
        else if (matches.Count > 0) matches = [matches[0]];

        var tables = new List<TypedTable>();
        var files = new List<string>();
        if (matches.Count == 0)
        {
            tables.Add(await JsonTableAsync(fetcher, jsons[0].Url, ct));
            files.Add(jsons[0].Desc + "（JSON）");
        }
        foreach (var m in matches)
        {
            try
            {
                var bytes = await fetcher.GetAsync(m.Url, ct);
                var raw = TabularFileReader.ReadCsv(bytes);
                tables.Add(UploadTable.Build(raw, GuessHeaderRow(raw), null));
                files.Add(m.Desc);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException && !src.MergeByYear
                && jsons.FirstOrDefault(j => j.Desc == m.Desc) is { Url.Length: > 0 } json)
            {
                tables.Add(await JsonTableAsync(fetcher, json.Url, ct));
                files.Add(json.Desc + "（JSON）");
            }
        }
        return (Merge(tables, src.DedupeBy), files);
    }

    /// <summary>JSON 檔轉成表格：物件陣列，或外層物件裡的第一個物件陣列；欄位取所有物件的聯集。</summary>
    private static async Task<TypedTable> JsonTableAsync(IOpenDataFetcher fetcher, string url, CancellationToken ct) =>
        JsonTable(await fetcher.GetAsync(url, ct));

    internal static TypedTable JsonTable(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var node = JsonNode.Parse(text);
        var array = node as JsonArray ?? (node as JsonObject)?.Select(p => p.Value).OfType<JsonArray>().FirstOrDefault(a => a.Any(x => x is JsonObject))
            ?? throw new UploadRuleException("JSON 檔裡找不到資料表。");
        var objects = array.OfType<JsonObject>().ToList();
        var header = new List<string>();
        foreach (var o in objects)
            foreach (var (k, _) in o)
                if (!header.Contains(k)) header.Add(k);
        var rows = new List<IReadOnlyList<string?>> { header.Cast<string?>().ToList() };
        rows.AddRange(objects.Select(o => (IReadOnlyList<string?>)header.Select(h => o[h] switch
        {
            null => null,
            JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
            var other => other.ToJsonString(),
        }).ToList()));
        return UploadTable.Build(new RawTable(rows, [], null, "UTF-8", null), 1, null);
    }

    /// <summary>多個檔案合成一份：欄位取聯集（依第一次出現的順序），少的欄位補空白；可依某個欄位去掉重複的列。</summary>
    internal static TypedTable Merge(IReadOnlyList<TypedTable> tables, string? dedupeBy)
    {
        if (tables.Count == 1 && dedupeBy is null) return tables[0];
        var columns = new List<InferredColumn>();
        foreach (var c in tables.SelectMany(t => t.Columns))
            if (columns.All(x => x.Name != c.Name)) columns.Add(c);
        var rows = new List<JsonObject>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in tables.SelectMany(t => t.Rows))
        {
            var o = new JsonObject();
            foreach (var c in columns) o[c.Name] = r[c.Name]?.DeepClone();
            var key = dedupeBy is not null && o[dedupeBy] is { } k ? k.ToJsonString() : null;
            if (key is not null && index.TryGetValue(key, out var at)) rows[at] = o;
            else
            {
                if (key is not null) index[key] = rows.Count;
                rows.Add(o);
            }
        }
        return new TypedTable(columns, rows, tables.SelectMany(t => t.Warnings).Distinct().ToList());
    }

    private static string DownloadError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            "資料來源找不到這份資料（可能已經下架或改了編號）。",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden } =>
            "資料來源的網站拒絕這次下載（403），可能是網站的防火牆擋了這台伺服器的網路。可以稍後再試、換一個網路環境，或經過公司的內部鏡像站下載（設定 OpenData:MirrorBase）。",
        HttpRequestException { StatusCode: not null } h =>
            $"資料來源的網站回應錯誤（{(int)h.StatusCode!}），請稍後再試。",
        HttpRequestException or TaskCanceledException or TimeoutException =>
            "連不到資料來源的網站（這台伺服器可能不能上網）。請在可以上網的環境下載後，用「匯出離線包」帶過來。（" + ex.Message + "）",
        UploadRuleException or UnsupportedFileException => ex.Message,
        JsonException or InvalidDataException => "資料來源回傳的格式看不懂，可能暫時有問題，請稍後再試。",
        _ => ex.Message,
    };

    // ───────────── 離線包：匯出與匯入 ─────────────

    /// <summary>把選好的公開資料集打包成 zip（manifest.json + 每份資料一個 JSON 檔）。資料庫連線型的不能打包。</summary>
    public async Task<(byte[] Bytes, string FileName)> ExportOfflinePackAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        RequireAdmin();
        var items = new List<OfflinePackItem>();
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var n = 0;
            foreach (var id in ids.Distinct())
            {
                var ds = await store.GetAsync(id, ct) ?? throw new KeyNotFoundException($"找不到資料集「{id}」。");
                if (ds.Visibility != UploadVisibility.Everyone) throw new UploadRuleException($"「{ds.Name}」不是公開資料集，不能放進離線包。");
                if (ds.Database is not null) throw new UploadRuleException($"「{ds.Name}」是資料庫連線，不能放進離線包。");
                var rows = await store.ReadRowsAsync(ds.Id, ct);
                var file = $"data/{++n:000}.json";
                var entry = zip.CreateEntry(file, CompressionLevel.Optimal);
                await using (var s = entry.Open())
                await using (var w = new Utf8JsonWriter(s))
                {
                    w.WriteStartArray();
                    foreach (var r in rows) r.WriteTo(w);
                    w.WriteEndArray();
                }
                items.Add(new(file, ds.Name, ds.TableName, ds.Description, ds.Columns, rows.Count, ds.FileName, ds.OpenData));
            }
            if (items.Count == 0) throw new UploadRuleException("請至少選一份公開資料集。");
            var manifest = new OfflinePackManifest(PackVersion, DateTimeOffset.UtcNow, user.DisplayName, items);
            var m = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
            await using var ms2 = m.Open();
            await JsonSerializer.SerializeAsync(ms2, manifest, FusionJson.Options, ct);
        }
        logger.LogInformation("{User} 匯出離線包（{Count} 份公開資料集）", user.DisplayName, items.Count);
        return (ms.ToArray(), $"fusionbi-public-data-{DateTime.Now:yyyyMMdd-HHmm}.zip");
    }

    /// <summary>
    /// 匯入離線包：每份資料建立或更新成公開資料集。
    /// 找同一份的方式：政府開放資料用代碼（Key），其他用資料表名稱 + 名稱都相同的公開資料集。
    /// </summary>
    public async Task<IReadOnlyList<OpenDataResult>> ImportOfflinePackAsync(byte[] bytes, CancellationToken ct)
    {
        RequireAdmin();
        var g = (await settingsStore.GetAsync(ct)).General;
        if (bytes.LongLength > Math.Max(g.UploadMaxFileMb, 200) * 1024L * 1024 * 4)
            throw new UploadRuleException("離線包太大。請分成幾個比較小的離線包匯入。");
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new UploadRuleException("這不是離線包（zip 檔）。請選擇用「匯出離線包」產生的檔案。"); }
        using var _ = zip;
        var mEntry = zip.GetEntry(ManifestName) ?? throw new UploadRuleException("離線包裡沒有 manifest.json，請確認是用「匯出離線包」產生的檔案。");
        OfflinePackManifest manifest;
        await using (var s = mEntry.Open())
            manifest = await JsonSerializer.DeserializeAsync<OfflinePackManifest>(s, FusionJson.Options, ct)
                ?? throw new UploadRuleException("離線包的 manifest.json 是空的。");
        if (manifest.Version > PackVersion) throw new UploadRuleException("這個離線包是新版 FusionBI 產生的，請先更新這台伺服器。");

        var maxRows = g.MaxRowsPerDataset;
        var results = new List<OpenDataResult>();
        foreach (var item in manifest.Datasets)
        {
            var key = item.OpenData?.Key ?? item.TableName;
            try
            {
                if (item.File.Contains("..") || !item.File.StartsWith("data/", StringComparison.Ordinal)) throw new UploadRuleException("檔案路徑不正確。");
                var entry = zip.GetEntry(item.File) ?? throw new UploadRuleException($"離線包裡少了 {item.File}。");
                if (entry.Length > 1024L * 1024 * 1024) throw new UploadRuleException("資料太大。");
                List<JsonObject> rows;
                await using (var s = entry.Open())
                    rows = (await JsonNode.ParseAsync(s, cancellationToken: ct) as JsonArray ?? []).OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()).ToList();
                if (rows.Count > maxRows) throw new UploadRuleException($"有 {rows.Count:N0} 列，超過上限 {maxRows:N0} 列（可以在「設定 → 一般」調整）。");
                var columns = item.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Name))
                    .Select(c => new InferredColumn(c.Name, c.Name, UploadTable.Types.Contains(c.Type) ? c.Type : "string", 0, 0)).ToList();
                if (columns.Count == 0) throw new UploadRuleException("沒有欄位。");
                // 只留清單裡的欄位，避免帶進奇怪的資料
                var clean = rows.Select(r => { var o = new JsonObject(); foreach (var c in columns) o[c.Name] = r[c.Name]?.DeepClone(); return o; }).ToList();
                var (ds, created) = await SavePublicAsync(item.OpenData?.Key, item.Name, item.TableName, item.Description, columns, clean,
                    item.SourceFileName ?? "離線包", item.OpenData, ct);
                results.Add(new(key, item.Name, true, ds.Id, ds.RowCount, created, null));
            }
            catch (Exception ex) when (ex is UploadRuleException or JsonException or InvalidDataException)
            {
                results.Add(new(key, item.Name, false, null, 0, false, ex is JsonException ? "資料格式不正確。" : ex.Message));
            }
        }
        logger.LogInformation("{User} 匯入離線包：{Ok}/{All} 份成功", user.DisplayName, results.Count(r => r.Ok), results.Count);
        return results;
    }

    /// <summary>建立或更新一份公開資料集（系統管理員擁有、所有人都能用）。</summary>
    private async Task<(UploadedDataset Dataset, bool Created)> SavePublicAsync(
        string? openDataKey, string name, string tableName, string? description,
        IReadOnlyList<InferredColumn> columns, List<JsonObject> rows, string fileName, OpenDataInfo? info, CancellationToken ct)
    {
        var all = await store.ListAsync(ct);
        var safeTable = TableNameFor(tableName, name, fileName);
        var ds = openDataKey is not null
            ? all.FirstOrDefault(d => d.OpenData?.Key == openDataKey && d.Database is null)
            : all.FirstOrDefault(d => d.Visibility == UploadVisibility.Everyone && d.Database is null && d.OpenData is null && d.TableName == safeTable && d.Name == name);
        var created = ds is null;
        ds ??= new UploadedDataset
        {
            Id = NewId(all), Name = name.Trim(), TableName = safeTable, Description = description,
            OwnerId = Me, OwnerName = user.DisplayName ?? "系統", Visibility = UploadVisibility.Everyone,
        };
        // 更新時保留管理員自己改過的名稱、資料表名稱與說明
        ds.Columns = columns.Select(c => new UploadColumn { Name = c.Name, Type = c.Type }).ToList();
        ds.RowCount = rows.Count;
        ds.FileName = fileName;
        ds.Sheet = null;
        ds.SourceBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(rows)); // 管理員不受配額限制，這裡只是顯示大小
        ds.SampleRows = rows.Take(3).Select(r => (JsonObject)r.DeepClone()).ToList();
        ds.OpenData = info;
        ds.Visibility = UploadVisibility.Everyone;
        ds.SharedWith = [];
        ds.UpdatedAt = DateTimeOffset.UtcNow;
        ds.UpdatedBy = user.DisplayName;
        await store.WriteRowsAsync(ds.Id, rows, ct);
        await store.SaveAsync(ds, ct);
        return (ds, created);
    }

    /// <summary>
    /// 一鍵清除公開資料集（測試匯入離線包用）：openDataOnly = 只刪下載的政府 / 國際公開資料，否則刪全部公開資料集。
    /// 資料庫連線型的不算公開資料集，不會被刪。回傳刪掉的份數。
    /// </summary>
    public async Task<int> ClearPublicAsync(bool openDataOnly, CancellationToken ct)
    {
        RequireAdmin();
        var targets = (await store.ListAsync(ct))
            .Where(d => d.Visibility == UploadVisibility.Everyone && d.Database is null && (!openDataOnly || d.OpenData is not null))
            .ToList();
        foreach (var d in targets) await store.DeleteAsync(d.Id, ct);
        logger.LogInformation("{User} 清除公開資料集：{Count} 份（{Scope}）", user.DisplayName, targets.Count, openDataOnly ? "只有下載的公開資料" : "全部");
        return targets.Count;
    }

    private void RequireAdmin()
    {
        if (!IsAdminOrSystem) throw new UploadAccessException("只有系統管理員可以管理公開資料集。");
    }
}
