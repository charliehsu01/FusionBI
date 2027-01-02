using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Uploads;
using FusionBI.Application.Users;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Uploads;
using FusionBI.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

/// <summary>政府開放資料下載、離線包匯出與匯入。</summary>
public class OpenDataTests
{
    static OpenDataTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private sealed class MemoryStore : IUploadStore
    {
        public readonly Dictionary<string, UploadedDataset> Meta = [];
        public readonly Dictionary<string, List<JsonObject>> Data = [];
        public Task<IReadOnlyList<UploadedDataset>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UploadedDataset>>(Meta.Values.ToList());
        public Task<UploadedDataset?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Meta.GetValueOrDefault(id));
        public Task SaveAsync(UploadedDataset d, CancellationToken ct) { Meta[d.Id] = d; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken ct) { Meta.Remove(id); Data.Remove(id); return Task.CompletedTask; }
        public Task<List<JsonObject>> ReadRowsAsync(string id, CancellationToken ct) => Task.FromResult(Data[id].Select(r => (JsonObject)r.DeepClone()).ToList());
        public Task WriteRowsAsync(string id, IReadOnlyList<JsonObject> rows, CancellationToken ct) { Data[id] = rows.ToList(); return Task.CompletedTask; }
        public Task<string> SaveTempAsync(byte[] b, string f, CancellationToken ct) => Task.FromResult("t");
        public Task<(byte[] Bytes, string FileName)?> ReadTempAsync(string t, CancellationToken ct) => Task.FromResult<(byte[], string)?>(null);
        public Task DeleteTempAsync(string t, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>假的政府資料開放平臺：資料集 API + 檔案。</summary>
    private sealed class FakeWeb : IOpenDataFetcher
    {
        public readonly Dictionary<string, byte[]> Files = [];
        public bool Offline;
        public readonly List<string> Requested = [];
        /// <summary>網址開頭符合就回傳（國際來源的網址有年份等參數）。</summary>
        public readonly List<(string Prefix, Func<string, byte[]> Body)> Prefixes = [];
        public string ApiBase => "https://od.test/api/";
        public Task<byte[]> GetAsync(string url, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("Name or service not known");
            Requested.Add(url);
            if (Files.TryGetValue(url, out var b)) return Task.FromResult(b);
            foreach (var (prefix, body) in Prefixes) if (url.StartsWith(prefix, StringComparison.Ordinal)) return Task.FromResult(body(url));
            throw new HttpRequestException("404 Not Found", null, System.Net.HttpStatusCode.NotFound);
        }
        public void Dataset(string id, params (string Desc, string Format, string Url, byte[] Body)[] dist)
        {
            var arr = new JsonArray(dist.Select(d => (JsonNode)new JsonObject
            {
                ["resourceDescription"] = d.Desc, ["resourceFormat"] = d.Format, ["resourceDownloadUrl"] = d.Url,
            }).ToArray());
            Files[ApiBase + id] = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["success"] = true, ["result"] = new JsonObject { ["datasetId"] = id, ["modifiedDate"] = "2026-07-15 11:29:25", ["distribution"] = arr },
            }.ToJsonString());
            foreach (var d in dist) Files[d.Url] = d.Body;
        }
    }

    private sealed class Who(string? id, bool admin) : IUserContext
    {
        public string? UserId { get; set; } = id;
        public string? DisplayName => UserId;
        public bool IsAdmin { get; set; } = admin;
    }

    private sealed class SettingsStore(AppSettings s) : ISettingsStore
    {
        public Task<AppSettings> GetAsync(CancellationToken ct) => Task.FromResult(s);
        public Task SaveAsync(AppSettings settings, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Users : IUserStore
    {
        public Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppUser>>([new AppUser { Id = "admin", Username = "admin" }]);
        public Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct) => Task.CompletedTask;
    }

    private static (UploadService Svc, MemoryStore Store, FakeWeb Web, Who Who) Make()
    {
        var store = new MemoryStore();
        var web = new FakeWeb();
        var who = new Who("admin", true);
        return (new UploadService(store, new SettingsStore(new AppSettings()), new Users(), who, NullLogger<UploadService>.Instance, web: web), store, web, who);
    }

    private static byte[] Utf8Bom(string s) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(s)];
    private static byte[] Big5(string s) => Encoding.GetEncoding(950).GetBytes(s);

    private static void SetupCalendar(FakeWeb web) => web.Dataset("14718",
        ("114年中華民國政府行政機關辦公日曆表", "CSV", "https://od.test/114.csv", Big5("西元日期,星期,是否放假,備註\r\n20250101,三,2,開國紀念日\r\n20250102,四,0,\r\n")),
        ("114年中華民國政府行政機關辦公日曆表_Google行事曆專用", "CSV", "https://od.test/114g.csv", Utf8Bom("Subject,Start Date\r\n開國紀念日,2025/1/1\r\n")),
        ("114年中華民國政府行政機關辦公日曆表(1141020更新)", "CSV", "https://od.test/114u.csv", Utf8Bom("西元日期,星期,是否放假,備註\r\n20250101,三,2,開國紀念日\r\n20250102,四,0,\r\n20251024,五,2,臺灣光復暨金門古寧頭大捷紀念日\r\n")),
        ("115年中華民國政府行政機關辦公日曆表", "CSV", "https://od.test/115.csv", Utf8Bom("西元日期,星期,是否放假,備註\r\n20260101,四,2,開國紀念日\r\n")));

    /// <summary>「每年一個檔案」的合併規則（內建清單目前沒有用到，保留給之後的資料）。</summary>
    private static readonly OpenDataSource YearlyCalendar = new("test_calendar", "辦公日曆表", "行政院人事行政總處", "", "14718", "測試",
        Resource: @"^\d+年中華民國政府行政機關辦公日曆表([\(（].*[\)）])?$", MergeByYear: true, DedupeBy: "西元日期", YmdDateColumn: "西元日期");

    [Fact]
    public async Task Yearly_files_merge_use_the_latest_revision_and_skip_other_formats()
    {
        var web = new FakeWeb();
        SetupCalendar(web);
        var meta = await UploadService.FetchMetaAsync(web, "14718", CancellationToken.None);
        var (table, files) = await UploadService.DownloadTableAsync(web, YearlyCalendar, meta, CancellationToken.None);
        table = UploadService.YmdToDate(table, "西元日期");
        Assert.Equal(new[] { "114年中華民國政府行政機關辦公日曆表(1141020更新)", "115年中華民國政府行政機關辦公日曆表" }, files.ToArray());
        Assert.Equal(4, table.Rows.Count);
        Assert.Contains(table.Rows, x => x["備註"]?.ToString() == "臺灣光復暨金門古寧頭大捷紀念日");
        Assert.Equal("date", table.Columns.Single(c => c.Name == "西元日期").Type);
        Assert.Equal("2025-01-01", table.Rows[0]["西元日期"]?.ToString());
        Assert.False(table.Columns.Any(c => c.Name == "Subject"));
    }

    [Fact]
    public void Calendar_is_not_in_the_built_in_list()
    {
        Assert.Null(OpenDataCatalog.Find("office_calendar"));
        Assert.True(OpenDataCatalog.Sources.Count(s => s.Kind == OpenDataKind.ImfDataMapper) >= 10);
    }

    [Fact]
    public async Task Big5_files_are_decoded_and_redownload_updates_the_same_dataset()
    {
        var (svc, store, web, _) = Make();
        web.Dataset("32331", ("縣市代碼", "CSV", "https://od.test/county.csv", Big5("代碼,縣市名稱\r\nA,臺北市\r\nB,臺中市\r\n")));
        var first = (await svc.DownloadOpenDataAsync(["county_code"], CancellationToken.None)).Single();
        Assert.True(first.Ok);
        Assert.Equal("臺北市", store.Data[first.DatasetId!][0]["縣市名稱"]?.ToString());

        // 管理員改了名稱；重新下載只更新資料，名稱保留
        store.Meta[first.DatasetId!].Name = "縣市代碼對照";
        web.Dataset("32331", ("縣市代碼", "CSV", "https://od.test/county.csv", Big5("代碼,縣市名稱\r\nA,臺北市\r\nB,臺中市\r\nC,基隆市\r\n")));
        var second = (await svc.DownloadOpenDataAsync(["county_code"], CancellationToken.None)).Single();
        Assert.Equal(first.DatasetId, second.DatasetId);
        Assert.False(second.Created);
        Assert.Single(store.Meta);
        Assert.Equal(3, store.Meta[first.DatasetId!].RowCount);
        Assert.Equal("縣市代碼對照", store.Meta[first.DatasetId!].Name);
    }

    [Fact]
    public async Task Picks_the_right_resource_and_reports_each_failure_separately()
    {
        var (svc, _, web, _) = Make();
        web.Dataset("7232",
            ("銀行間市場新台幣對美元收盤匯率(日)", "CSV", "https://od.test/d.csv", Utf8Bom("日期,NTD/USD\r\n2026/1/2,31.5\r\n")),
            ("銀行間市場新台幣對美元收盤匯率(月平均資料)", "CSV", "https://od.test/m.csv", Utf8Bom("日期,NTD/USD\r\n2026/1,31.4\r\n2026/2,31.6\r\n")));
        var results = await svc.DownloadOpenDataAsync(["usd_rate_daily", "usd_rate_monthly", "economy_annual"], CancellationToken.None);
        Assert.Equal(1, results[0].RowCount);
        Assert.Equal(2, results[1].RowCount);
        Assert.False(results[2].Ok); // 平臺上沒有這個資料集
        Assert.NotNull(results[2].Error);
    }

    [Fact]
    public async Task Offline_server_gets_a_clear_message()
    {
        var (svc, _, web, _) = Make();
        web.Offline = true;
        var r = (await svc.DownloadOpenDataAsync(["imf_gdp_growth"], CancellationToken.None)).Single();
        Assert.False(r.Ok);
        Assert.Contains("匯出離線包", r.Error);
    }

    [Fact]
    public async Task Offline_pack_round_trip_creates_then_updates_public_datasets()
    {
        // 可以上網的測試機：下載 + 一份管理員上傳的公開資料集
        var (svc, store, web, _) = Make();
        web.Dataset("32331", ("縣市代碼", "CSV", "https://od.test/county.csv", Big5("代碼,縣市名稱\r\nA,臺北市\r\nB,臺中市\r\nC,基隆市\r\nD,臺南市\r\n")));
        var cal = (await svc.DownloadOpenDataAsync(["county_code"], CancellationToken.None)).Single();
        store.Meta["u_manual"] = new UploadedDataset { Id = "u_manual", Name = "部門對照", TableName = "dept_map", OwnerId = "admin", Visibility = UploadVisibility.Everyone,
            Columns = [new UploadColumn { Name = "代碼" }, new UploadColumn { Name = "部門" }], FileName = "dept.xlsx" };
        store.Data["u_manual"] = [new JsonObject { ["代碼"] = "D1", ["部門"] = "業務部", ["不該帶走"] = "x" }];
        var (zip, name) = await svc.ExportOfflinePackAsync([cal.DatasetId!, "u_manual"], CancellationToken.None);
        Assert.True(name.EndsWith(".zip"));

        // 離線的正式機：匯入兩次，第二次是更新
        var (prod, prodStore, _, _) = Make();
        var first = await prod.ImportOfflinePackAsync(zip, CancellationToken.None);
        Assert.True(first.All(r => r.Ok));
        Assert.True(first.All(r => r.Created));
        Assert.Equal(2, prodStore.Meta.Count);
        var prodCal = prodStore.Meta.Values.Single(d => d.OpenData?.Key == "county_code");
        Assert.Equal(4, prodStore.Data[prodCal.Id].Count);
        Assert.Equal("財政部財政資訊中心", prodCal.OpenData!.Provider);
        var dept = prodStore.Meta.Values.Single(d => d.TableName == "dept_map");
        Assert.Null(prodStore.Data[dept.Id][0]["不該帶走"]);
        Assert.True(prodStore.Meta.Values.All(d => d.Visibility == UploadVisibility.Everyone));

        var second = await prod.ImportOfflinePackAsync(zip, CancellationToken.None);
        Assert.True(second.All(r => !r.Created));
        Assert.Equal(2, prodStore.Meta.Count);
    }

    [Fact]
    public async Task Only_admins_and_only_public_file_datasets()
    {
        var (svc, store, _, who) = Make();
        store.Meta["u_private"] = new UploadedDataset { Id = "u_private", Name = "私人", TableName = "p", OwnerId = "admin", Visibility = UploadVisibility.Private };
        store.Data["u_private"] = [];
        await Assert.ThrowsAsync<UploadRuleException>(() => svc.ExportOfflinePackAsync(["u_private"], CancellationToken.None));
        await Assert.ThrowsAsync<UploadRuleException>(() => svc.ImportOfflinePackAsync(Encoding.UTF8.GetBytes("not a zip"), CancellationToken.None));

        who.UserId = "amy"; who.IsAdmin = false;
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.OpenDataSourcesAsync(CancellationToken.None));
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.DownloadOpenDataAsync(["county_code"], CancellationToken.None));
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.ImportOfflinePackAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task World_bank_reads_all_pages_and_uses_chinese_country_names()
    {
        var (svc, store, web, _) = Make();
        web.Prefixes.Add(("https://api.worldbank.org/v2/country/", url =>
        {
            Assert.Contains("indicator/SP.POP.TOTL?format=json", url);
            var page = url.Contains("&page=2") ? 2 : 1;
            var items = page == 1
                ? "[{\"country\":{\"id\":\"US\",\"value\":\"United States\"},\"countryiso3code\":\"USA\",\"date\":\"2023\",\"value\":336755052},{\"country\":{\"id\":\"JP\",\"value\":\"Japan\"},\"countryiso3code\":\"JPN\",\"date\":\"2023\",\"value\":null}]"
                : "[{\"country\":{\"id\":\"JP\",\"value\":\"Japan\"},\"countryiso3code\":\"JPN\",\"date\":\"2022\",\"value\":125124989}]";
            return Encoding.UTF8.GetBytes($"[{{\"page\":{page},\"pages\":2,\"lastupdated\":\"2026-12-16\"}},{items}]");
        }));
        var r = (await svc.DownloadOpenDataAsync(["wb_population"], CancellationToken.None)).Single();
        Assert.True(r.Ok);
        Assert.Equal(2, r.RowCount); // 第 1 頁 1 筆（另一筆沒有數值跳過）+ 第 2 頁 1 筆
        var ds = store.Meta[r.DatasetId!];
        Assert.Equal("2026-12-16", ds.OpenData!.ModifiedDate);
        Assert.Contains("CC BY 4.0", ds.OpenData.License);
        var rows = store.Data[ds.Id];
        Assert.Equal("日本", rows[0]["國家"]?.ToString());
        Assert.Equal(2, web.Requested.Count);
    }

    [Fact]
    public async Task Imf_keeps_countries_including_taiwan_and_drops_regions()
    {
        var (svc, store, web, _) = Make();
        web.Files["https://www.imf.org/external/datamapper/api/v1/countries"] = Encoding.UTF8.GetBytes(
            "{\"countries\":{\"TWN\":{\"label\":\"Taiwan Province of China\"},\"USA\":{\"label\":\"United States\"},\"XYZ\":{\"label\":\"Somewhere\"}}}");
        web.Files["https://www.imf.org/external/datamapper/api/v1/NGDP_RPCH"] = Encoding.UTF8.GetBytes(
            "{\"values\":{\"NGDP_RPCH\":{\"TWN\":{\"2025\":4.5,\"2026\":2.9},\"USA\":{\"2025\":2.0},\"XYZ\":{\"2025\":1},\"APQ\":{\"2025\":4.1}}}}");
        var r = (await svc.DownloadOpenDataAsync(["imf_gdp_growth"], CancellationToken.None)).Single();
        Assert.True(r.Ok);
        var rows = store.Data[r.DatasetId!];
        Assert.Equal(4, rows.Count); // APQ 是區域，不在國家清單
        Assert.Contains(rows, x => x["國家"]?.ToString() == "台灣" && x["年"]?.GetValue<int>() == 2026);
        Assert.Contains(rows, x => x["國家"]?.ToString() == "Somewhere");
    }

    [Fact]
    public async Task Ecb_history_is_reshaped_to_date_currency_rate()
    {
        var (svc, store, web, _) = Make();
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            var e = zip.CreateEntry("eurofxref-hist.csv");
            using var w = new StreamWriter(e.Open());
            w.Write("Date,USD,JPY,RUB,\n2026-12-31,1.0412,162.5,N/A,\n2026-12-30,1.0398,161.9,N/A,\n2014-12-31,1.2141,145.2,72.3,\n");
        }
        web.Files["https://www.ecb.europa.eu/stats/eurofxref/eurofxref-hist.zip"] = ms.ToArray();
        var r = (await svc.DownloadOpenDataAsync(["ecb_euro_rates"], CancellationToken.None)).Single();
        Assert.True(r.Ok);
        var ds = store.Meta[r.DatasetId!];
        var rows = store.Data[ds.Id];
        Assert.Equal(4, rows.Count); // 2015 年以前不要、N/A 不要
        Assert.Equal("2026-12-30", rows[0]["日期"]?.ToString());
        Assert.Equal("日圓", rows[0]["幣別名稱"]?.ToString());
        Assert.Equal("2026-12-31", ds.OpenData!.ModifiedDate);
        Assert.Equal("date", ds.Columns.Single(c => c.Name == "日期").Type);
    }

    [Fact]
    public async Task Falls_back_to_the_json_file_when_the_csv_download_is_blocked()
    {
        var (svc, store, web, _) = Make();
        web.Dataset("130489",
            ("年度國內主要經濟指標", "CSV", "https://od.test/blocked.csv", Utf8Bom("x")),
            ("年度國內主要經濟指標", "JSON", "https://od.test/eco.json", Encoding.UTF8.GetBytes("[{\"年度\":\"2024\",\"經濟成長率\":\"4.59\"},{\"年度\":\"2025\",\"經濟成長率\":\"4.45\",\"失業率（百分比）\":\"3.36\"}]")));
        web.Files.Remove("https://od.test/blocked.csv"); // CSV 下載失敗
        var r = (await svc.DownloadOpenDataAsync(["economy_annual"], CancellationToken.None)).Single();
        Assert.True(r.Ok);
        Assert.Equal(2, r.RowCount);
        var ds = store.Meta[r.DatasetId!];
        Assert.Equal("number", ds.Columns.Single(c => c.Name == "經濟成長率").Type);
        Assert.True(ds.Columns.Any(c => c.Name == "失業率（百分比）"));
        Assert.Contains("JSON", ds.OpenData!.Files[0]);
    }

    [Fact]
    public async Task Browser_downloaded_imf_files_give_the_same_result_as_downloading()
    {
        var (svc, store, _, _) = Make();
        var links = await svc.OpenDataLinksAsync("imf_gdp_growth", CancellationToken.None);
        Assert.Equal(2, links.Count);
        Assert.True(links[1].Url.EndsWith("/NGDP_RPCH"));
        var countries = Encoding.UTF8.GetBytes("{\"countries\":{\"TWN\":{\"label\":\"Taiwan Province of China\"},\"USA\":{\"label\":\"United States\"}}}");
        var values = Encoding.UTF8.GetBytes("{\"values\":{\"NGDP_RPCH\":{\"TWN\":{\"2025\":4.5},\"USA\":{\"2025\":2.0},\"WEOWORLD\":{\"2025\":3.1}}}}");

        // 只上傳一個檔案：提示還缺哪一個
        var ex = await Assert.ThrowsAsync<UploadRuleException>(() => svc.ImportOpenDataFilesAsync("imf_gdp_growth", [new("NGDP_RPCH.json", values)], CancellationToken.None));
        Assert.Contains("國家清單", ex.Message);

        // 兩個都上傳（順序不拘）
        var r = await svc.ImportOpenDataFilesAsync("imf_gdp_growth", [new("NGDP_RPCH.json", values), new("countries.json", countries)], CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal(2, r.RowCount);
        var ds = store.Meta[r.DatasetId!];
        Assert.Equal("imf_gdp_growth", ds.OpenData!.Key);
        Assert.Contains("瀏覽器下載", ds.OpenData.Files[0]);
        Assert.Contains(store.Data[ds.Id], x => x["國家"]?.ToString() == "台灣");
    }

    [Fact]
    public async Task Browser_downloaded_csv_or_json_works_for_taiwan_datasets()
    {
        var (svc, store, web, _) = Make();
        web.Dataset("130489",
            ("年度國內主要經濟指標", "CSV", "https://od.test/eco.csv", Utf8Bom("x")),
            ("年度國內主要經濟指標", "JSON", "https://od.test/eco.json", Utf8Bom("x")));
        var links = await svc.OpenDataLinksAsync("economy_annual", CancellationToken.None);
        Assert.Equal(2, links.Count);
        var csv = await svc.ImportOpenDataFilesAsync("economy_annual", [new("A17000000J-030243-zbf", Utf8Bom("年度,經濟成長率\r\n2024,4.59\r\n2025,4.45\r\n"))], CancellationToken.None);
        Assert.Equal(2, csv.RowCount);
        var json = await svc.ImportOpenDataFilesAsync("economy_annual", [new("eco.json", Encoding.UTF8.GetBytes("[{\"年度\":\"2025\",\"經濟成長率\":\"4.45\"}]"))], CancellationToken.None);
        Assert.Equal(csv.DatasetId, json.DatasetId); // 更新同一份
        Assert.Equal(1, store.Data[json.DatasetId!].Count);

        // 連平臺都連不到：給資料集頁面
        web.Offline = true;
        var page = (await svc.OpenDataLinksAsync("economy_annual", CancellationToken.None)).Single();
        Assert.Equal("https://data.gov.tw/dataset/130489", page.Url);
    }

    [Fact]
    public async Task Clear_removes_public_datasets_only()
    {
        var (svc, store, web, who) = Make();
        web.Dataset("32331", ("縣市代碼", "CSV", "https://od.test/county.csv", Big5("代碼,縣市名稱\r\nA,臺北市\r\n")));
        await svc.DownloadOpenDataAsync(["county_code"], CancellationToken.None);
        store.Meta["u_pub"] = new UploadedDataset { Id = "u_pub", Name = "部門對照", TableName = "dept", OwnerId = "admin", Visibility = UploadVisibility.Everyone };
        store.Meta["u_mine"] = new UploadedDataset { Id = "u_mine", Name = "我的", TableName = "mine", OwnerId = "amy", Visibility = UploadVisibility.Private };

        Assert.Equal(1, await svc.ClearPublicAsync(openDataOnly: true, CancellationToken.None));
        Assert.True(store.Meta.ContainsKey("u_pub"));
        Assert.Equal(1, await svc.ClearPublicAsync(openDataOnly: false, CancellationToken.None));
        Assert.Equal(new[] { "u_mine" }, store.Meta.Keys.ToArray());

        who.UserId = "amy"; who.IsAdmin = false;
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.ClearPublicAsync(false, CancellationToken.None));
    }

    [Fact]
    public void Catalog_keys_are_unique_table_names()
    {
        Assert.Equal(OpenDataCatalog.Sources.Count, OpenDataCatalog.Sources.Select(s => s.Key).Distinct().Count());
        Assert.True(OpenDataCatalog.Sources.All(s => System.Text.RegularExpressions.Regex.IsMatch(s.Key, "^[a-z][a-z0-9_]*$")));
        Assert.Equal(115, OpenDataCatalog.YearOf("115年中華民國政府行政機關辦公日曆表"));
    }
}
