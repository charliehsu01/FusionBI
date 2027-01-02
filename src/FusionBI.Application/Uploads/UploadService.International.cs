using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace FusionBI.Application.Uploads;

/// <summary>國際公開資料：世界銀行、IMF 世界經濟展望、歐洲央行匯率。都轉成「長格式」（一列一個國家 × 年份 / 一個日期 × 幣別），報表好篩選。</summary>
public sealed partial class UploadService
{
    private const string WorldBankApi = "https://api.worldbank.org/v2";
    private const string ImfApi = "https://www.imf.org/external/datamapper/api/v1";
    private const string EcbHistory = "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-hist.zip";

    internal static string WorldBankUrl(string indicator, int page = 1) =>
        $"{WorldBankApi}/country/{OpenDataCatalog.WorldBankCountries}/indicator/{Uri.EscapeDataString(indicator)}" +
        $"?format=json&per_page=20000&date={OpenDataCatalog.WorldBankFromYear}:{DateTime.UtcNow.Year}&page={page}";
    internal const string ImfCountriesUrl = ImfApi + "/countries";
    internal static string ImfUrl(string code) => $"{ImfApi}/{Uri.EscapeDataString(code)}";
    internal const string EcbHistoryUrl = EcbHistory;

    private static async Task<(TypedTable Table, List<string> Files, string? Modified)> DownloadInternationalAsync(
        IOpenDataFetcher fetcher, OpenDataSource src, CancellationToken ct) => src.Kind switch
    {
        OpenDataKind.WorldBank => await WorldBankAsync(fetcher, src, ct),
        OpenDataKind.ImfDataMapper => await ImfAsync(fetcher, src, ct),
        OpenDataKind.EcbRates => await EcbAsync(fetcher, ct),
        _ => throw new InvalidOperationException("不支援的資料來源。"),
    };

    private static readonly InferredColumn[] CountryYearColumns =
    [
        new("國家代碼", "國家代碼", "string", 0, 0), new("國家", "國家", "string", 0, 0),
        new("年", "年", "number", 0, 0), new("數值", "數值", "number", 0, 0),
    ];

    /// <summary>世界銀行：JSON 分頁，[ {page, pages, lastupdated}, [ {country, countryiso3code, date, value} ] ]。</summary>
    private static async Task<(TypedTable, List<string>, string?)> WorldBankAsync(IOpenDataFetcher fetcher, OpenDataSource src, CancellationToken ct)
    {
        var rows = new List<JsonObject>();
        string? updated = null;
        var indicator = src.Code!;
        for (var page = 1; page <= 50; page++)
        {
            var url = WorldBankUrl(indicator, page);
            var root = JsonNode.Parse(await fetcher.GetAsync(url, ct)) as JsonArray
                ?? throw new UploadRuleException("世界銀行回傳的資料格式不正確。");
            var meta = root.Count > 0 ? root[0] as JsonObject : null;
            if (meta?["message"] is JsonArray msg)
                throw new UploadRuleException("世界銀行回應：" + string.Join("；", msg.OfType<JsonObject>().Select(m => m["value"]?.ToString())));
            updated ??= meta?["lastupdated"]?.ToString();
            foreach (var item in (root.Count > 1 ? root[1] as JsonArray : null) ?? [])
            {
                if (item is not JsonObject o || o["value"] is not JsonValue v || !v.TryGetValue<double>(out var value)) continue;
                var code = o["countryiso3code"]?.ToString() is { Length: > 0 } iso ? iso : o["country"]?["id"]?.ToString() ?? "";
                if (!int.TryParse(o["date"]?.ToString(), out var year)) continue;
                rows.Add(new JsonObject
                {
                    ["國家代碼"] = code, ["國家"] = OpenDataCatalog.CountryName(code, o["country"]?["value"]?.ToString()),
                    ["年"] = year, ["數值"] = value,
                });
            }
            var pages = meta?["pages"]?.GetValue<int>() ?? 1;
            if (page >= pages) break;
        }
        rows = rows.OrderBy(r => r["國家代碼"]!.ToString(), StringComparer.Ordinal).ThenBy(r => r["年"]!.GetValue<int>()).ToList();
        return (new TypedTable(CountryYearColumns, rows, []), [$"World Bank {indicator}"], updated);
    }

    /// <summary>IMF DataMapper：{ values: { 指標: { 國家: { 年: 數值 } } } }；只留國家（不含區域彙總）。</summary>
    private static async Task<(TypedTable, List<string>, string?)> ImfAsync(IOpenDataFetcher fetcher, OpenDataSource src, CancellationToken ct)
    {
        var code = src.Code!;
        var countries = (JsonNode.Parse(await fetcher.GetAsync(ImfCountriesUrl, ct))?["countries"] as JsonObject)
            ?? throw new UploadRuleException("IMF 回傳的國家清單格式不正確。");
        var data = (JsonNode.Parse(await fetcher.GetAsync(ImfUrl(code), ct))?["values"]?[code] as JsonObject)
            ?? throw new UploadRuleException($"IMF 沒有回傳指標 {code} 的資料。");
        var rows = new List<JsonObject>();
        foreach (var (country, years) in data.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!countries.ContainsKey(country) || years is not JsonObject ys) continue;
            var label = countries[country]?["label"]?.ToString();
            foreach (var (y, v) in ys)
            {
                if (!int.TryParse(y, out var year) || v is not JsonValue jv || !jv.TryGetValue<double>(out var value)) continue;
                rows.Add(new JsonObject { ["國家代碼"] = country, ["國家"] = OpenDataCatalog.CountryName(country, label), ["年"] = year, ["數值"] = value });
            }
        }
        return (new TypedTable(CountryYearColumns, rows, []), [$"IMF DataMapper {code}"], null);
    }

    /// <summary>歐洲央行：歷史 zip 裡一個寬表 CSV（Date, USD, JPY, …；沒有資料寫 N/A），轉成「日期、幣別、匯率」。</summary>
    private static async Task<(TypedTable, List<string>, string?)> EcbAsync(IOpenDataFetcher fetcher, CancellationToken ct)
    {
        var bytes = await fetcher.GetAsync(EcbHistory, ct);
        byte[] csv;
        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                ?? throw new UploadRuleException("歐洲央行的壓縮檔裡沒有 CSV。");
            await using var s = entry.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms, ct);
            csv = ms.ToArray();
        }
        var raw = TabularFileReader.ReadCsv(csv);
        if (raw.Rows.Count < 2) throw new UploadRuleException("歐洲央行的匯率檔是空的。");
        var header = raw.Rows[0].Select(h => h?.Trim() ?? "").ToList();
        var from = OpenDataCatalog.EcbFrom;
        var rows = new List<JsonObject>();
        string? latest = null;
        foreach (var r in raw.Rows.Skip(1))
        {
            if (r.Count == 0 || !DateOnly.TryParseExact(r[0]?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date < from) continue;
            var day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (latest is null || string.CompareOrdinal(day, latest) > 0) latest = day;
            for (var i = 1; i < Math.Min(header.Count, r.Count); i++)
            {
                var cur = header[i];
                if (cur.Length != 3 || !double.TryParse(r[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)) continue;
                rows.Add(new JsonObject
                {
                    ["日期"] = day, ["幣別"] = cur, ["幣別名稱"] = OpenDataCatalog.CurrencyNames.TryGetValue(cur, out var zh) ? zh : cur, ["匯率"] = rate,
                });
            }
        }
        rows = rows.OrderBy(x => x["日期"]!.ToString(), StringComparer.Ordinal).ThenBy(x => x["幣別"]!.ToString(), StringComparer.Ordinal).ToList();
        InferredColumn[] columns =
        [
            new("日期", "日期", "date", 0, 0), new("幣別", "幣別", "string", 0, 0),
            new("幣別名稱", "幣別名稱", "string", 0, 0), new("匯率", "匯率", "number", 0, 0),
        ];
        return (new TypedTable(columns, rows, []), ["ECB eurofxref-hist"], latest);
    }

    /// <summary>20250101 這種寫法的日期欄位轉成 2025-01-01（日期型別）。</summary>
    internal static TypedTable YmdToDate(TypedTable t, string column)
    {
        if (t.Columns.All(c => c.Name != column)) return t;
        foreach (var r in t.Rows)
        {
            var s = r[column]?.ToString()?.Trim();
            if (s is { Length: 8 } && DateOnly.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                r[column] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var cols = t.Columns.Select(c => c.Name == column ? c with { Type = "date" } : c).ToList();
        return t with { Columns = cols };
    }
}
