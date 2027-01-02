using System.Text.RegularExpressions;

namespace FusionBI.Application.Uploads;

/// <summary>公開資料從哪裡下載、怎麼轉成表格。</summary>
public enum OpenDataKind
{
    /// <summary>臺灣政府資料開放平臺：先查資料集 API 找到最新的 CSV。</summary>
    DataGovTw,
    /// <summary>世界銀行 Indicators API（v2，JSON）：Code = 指標代碼。</summary>
    WorldBank,
    /// <summary>IMF DataMapper API（世界經濟展望 WEO 的主要指標，含台灣與預測值）：Code = 指標代碼。</summary>
    ImfDataMapper,
    /// <summary>歐洲央行歐元參考匯率（歷史資料 zip 裡的 CSV），轉成「日期、幣別、匯率」。</summary>
    EcbRates,
}

/// <summary>
/// 內建的常用公開資料。
/// </summary>
/// <param name="Key">代碼，也是建議的資料表名稱。</param>
/// <param name="DatasetId">政府資料開放平臺的資料集編號（DataGovTw 才用）。</param>
/// <param name="Resource">要哪一個檔案：資源說明符合這個規則的 CSV；null = 第一個 CSV（DataGovTw 才用）。</param>
/// <param name="MergeByYear">同一個資料集每年一個檔案（例如辦公日曆表）：全部合併成一份，同一年有修正版時用最後一個。</param>
/// <param name="DedupeBy">合併後依這個欄位去掉重複的列（保留後面的）。</param>
/// <param name="Code">國際來源的指標代碼。</param>
/// <param name="License">授權與引用方式（畫面上顯示，也會帶進離線包）。</param>
/// <param name="YmdDateColumn">寫成 20250101 的日期欄位：轉成日期型別，報表才能依日期篩選與分組。</param>
public sealed record OpenDataSource(
    string Key, string Name, string Provider, string Description, string DatasetId, string Category,
    string? Resource = null, bool MergeByYear = false, string? DedupeBy = null,
    OpenDataKind Kind = OpenDataKind.DataGovTw, string? Code = null, string License = OpenDataCatalog.GovTwLicense,
    string? YmdDateColumn = null)
{
    public string PageUrl => Kind switch
    {
        OpenDataKind.WorldBank => $"https://data.worldbank.org/indicator/{Code}",
        OpenDataKind.ImfDataMapper => $"https://www.imf.org/external/datamapper/{Code}",
        OpenDataKind.EcbRates => "https://www.ecb.europa.eu/stats/policy_and_exchange_rates/euro_reference_exchange_rates/html/index.en.html",
        _ => $"https://data.gov.tw/dataset/{DatasetId}",
    };
}

public static class OpenDataCatalog
{
    public const string GovTwLicense = "政府資料開放授權條款－第 1 版（使用時請標示提供機關）";
    private const string WorldBankLicense = "CC BY 4.0（使用時請標示「資料來源：World Bank」）";
    private const string ImfLicense = "IMF 資料使用條款（使用時請標示「資料來源：IMF World Economic Outlook」）";
    private const string EcbLicense = "可自由使用，請標示「資料來源：European Central Bank」；參考匯率僅供參考，不建議用於實際交易";

    /// <summary>世界銀行下載哪些國家：台灣主要的貿易夥伴與鄰近國家，加上全球合計（世界銀行沒有台灣的資料）。</summary>
    public const string WorldBankCountries = "USA;CHN;JPN;KOR;HKG;SGP;VNM;THA;MYS;IDN;PHL;IND;AUS;NZL;DEU;GBR;FRA;ITA;NLD;CAN;MEX;BRA;WLD";

    /// <summary>世界銀行從哪一年開始。</summary>
    public const int WorldBankFromYear = 2000;

    /// <summary>歐洲央行匯率從哪一天開始（整份歷史很大，報表通常用近幾年）。</summary>
    public static readonly DateOnly EcbFrom = new(2015, 1, 1);

    public static readonly IReadOnlyList<OpenDataSource> Sources =
    [
        // ── 臺灣經濟指標 ──
        new("economy_annual", "年度國內主要經濟指標", "勞動部（彙整主計總處等資料）",
            "每年的經濟成長率、每人國民所得、失業率、消費者物價與生產者物價年增率、基本工資、平均薪資等。",
            "130489", "臺灣經濟指標"),
        new("economy_monthly", "每月國內主要經濟指標", "勞動部（彙整主計總處等資料）",
            "近幾個月的經濟成長率、失業率、物價年增率、基本工資、平均薪資等。",
            "13228", "臺灣經濟指標"),

        // ── 國際：IMF 世界經濟展望（含台灣、含預測） ──
        new("imf_gdp_growth", "各國實質 GDP 成長率（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國每年的實質 GDP 成長率（%），來自 IMF 世界經濟展望（WEO），包含台灣；最近幾年與未來年度是 IMF 的估計與預測，每年 4 月、10 月更新。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "NGDP_RPCH", License: ImfLicense),
        new("imf_inflation", "各國通膨率（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國每年的平均消費者物價上漲率（%），包含台灣與 IMF 預測值。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "PCPIPCH", License: ImfLicense),
        new("imf_unemployment", "各國失業率（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國每年的失業率（%），包含台灣與 IMF 預測值；部分國家沒有資料。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "LUR", License: ImfLicense),
        new("imf_gdp_per_capita", "各國每人 GDP（IMF，美元，含預測）", "國際貨幣基金（IMF）",
            "各國每年的每人 GDP（現價美元），包含台灣與 IMF 預測值，可以比較各市場的消費力。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "NGDPDPC", License: ImfLicense),
        new("imf_gdp", "各國 GDP（IMF，十億美元，含預測）", "國際貨幣基金（IMF）",
            "各國每年的 GDP（現價，十億美元），包含台灣與 IMF 預測值，可以比較各市場的經濟規模。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "NGDPD", License: ImfLicense),
        new("imf_gdp_per_capita_ppp", "各國每人 GDP（IMF，購買力平價，含預測）", "國際貨幣基金（IMF）",
            "各國每年的每人 GDP（購買力平價，國際元），扣除各國物價差異後比較生活水準與實際購買力，包含台灣與 IMF 預測值。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "PPPPC", License: ImfLicense),
        new("imf_population", "各國人口（IMF，百萬人，含預測）", "國際貨幣基金（IMF）",
            "各國每年的人口數（百萬人），包含台灣與 IMF 預測值，可以計算每人的比率。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "LP", License: ImfLicense),
        new("imf_current_account", "各國經常帳餘額占 GDP（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國每年的經常帳餘額占 GDP 的百分比，正數代表順差，可以看各國對外貿易與資金的強弱，包含台灣與 IMF 預測值。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "BCA_NGDPD", License: ImfLicense),
        new("imf_government_debt", "各國政府債務占 GDP（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國一般政府債務總額占 GDP 的百分比，可以評估國家財政風險，包含台灣與 IMF 預測值。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "GGXWDG_NGDP", License: ImfLicense),
        new("imf_fiscal_balance", "各國政府財政餘額占 GDP（IMF，含預測）", "國際貨幣基金（IMF）",
            "各國一般政府收支餘額占 GDP 的百分比，負數代表赤字，包含台灣與 IMF 預測值。",
            "", "國際：IMF 世界經濟展望", Kind: OpenDataKind.ImfDataMapper, Code: "GGXCNL_NGDP", License: ImfLicense),

        // ── 國際：世界銀行（主要貿易夥伴，2000 年起） ──
        new("wb_population", "各國人口（世界銀行）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的年中人口數，2000 年起。世界銀行沒有台灣的資料。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "SP.POP.TOTL", License: WorldBankLicense),
        new("wb_gdp", "各國 GDP（世界銀行，現價美元）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的 GDP（現價美元），2000 年起。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "NY.GDP.MKTP.CD", License: WorldBankLicense),
        new("wb_gdp_per_capita", "各國每人 GDP（世界銀行，現價美元）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的每人 GDP（現價美元），2000 年起。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "NY.GDP.PCAP.CD", License: WorldBankLicense),
        new("wb_inflation", "各國通膨率（世界銀行）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的消費者物價年增率（%），2000 年起。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "FP.CPI.TOTL.ZG", License: WorldBankLicense),
        new("wb_unemployment", "各國失業率（世界銀行，ILO 估計）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的失業率（占勞動力 %，國際勞工組織估計），2000 年起。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "SL.UEM.TOTL.ZS", License: WorldBankLicense),
        new("wb_exports", "各國出口占 GDP（世界銀行）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的商品與服務出口占 GDP 的百分比，2000 年起，可以看各國對外貿易的依賴程度。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "NE.EXP.GNFS.ZS", License: WorldBankLicense),
        new("wb_fdi_inflows", "各國外人直接投資淨流入占 GDP（世界銀行）", "世界銀行（World Bank）",
            "主要貿易夥伴與全球合計的外人直接投資（FDI）淨流入占 GDP 的百分比，2000 年起，可以看資金流向與投資熱度。",
            "", "國際：世界銀行", Kind: OpenDataKind.WorldBank, Code: "BX.KLT.DINV.WD.GD.ZS", License: WorldBankLicense),

        // ── 匯率 ──
        new("usd_rate_daily", "新臺幣對美元收盤匯率（每日）", "中央銀行",
            "銀行間市場每一營業日新臺幣對美元的收盤匯率，可以把美元金額換算成新臺幣。",
            "7232", "金融與匯率", Resource: @"[\(（]日[\)）]"),
        new("usd_rate_monthly", "新臺幣對美元收盤匯率（月平均）", "中央銀行",
            "每月的新臺幣對美元平均匯率，適合月報換算。",
            "7232", "金融與匯率", Resource: "月平均"),
        new("ecb_euro_rates", "歐元參考匯率（歐洲央行，每日）", "歐洲央行（ECB）",
            "每個工作日 1 歐元可以兌換多少各國貨幣（美元、日圓、人民幣、韓元等約 30 種），2015 年起；搭配新臺幣對美元匯率，可以換算各幣別。",
            "", "金融與匯率", Kind: OpenDataKind.EcbRates, License: EcbLicense),

        // ── 人口與行政區 ──
        new("county_population", "各縣市土地面積、戶數、人口數與年齡結構", "國家發展委員會（資料來源：內政部）",
            "各縣市的土地面積、戶數、人口數、人口密度、年齡結構與扶養比，可以和業績資料依縣市合併，計算每人或每戶的比率。",
            "6326", "人口與行政區"),
        new("county_code", "縣市代碼", "財政部財政資訊中心",
            "縣市代碼與名稱對照，整理有縣市欄位的資料時可以統一名稱。",
            "32331", "人口與行政區"),
    ];

    public static OpenDataSource? Find(string key) => Sources.FirstOrDefault(s => s.Key == key);

    /// <summary>資源說明裡的民國年（例如「115年中華民國…」→ 115）。</summary>
    public static int? YearOf(string description) =>
        Regex.Match(description, @"^(\d{2,3})年") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// <summary>常見國家 / 地區的中文名稱（ISO 3 碼）；沒有的用來源的英文名稱。</summary>
    public static readonly IReadOnlyDictionary<string, string> ChineseNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["TWN"] = "台灣", ["USA"] = "美國", ["CHN"] = "中國大陸", ["JPN"] = "日本", ["KOR"] = "韓國", ["HKG"] = "香港", ["MAC"] = "澳門",
        ["SGP"] = "新加坡", ["VNM"] = "越南", ["THA"] = "泰國", ["MYS"] = "馬來西亞", ["IDN"] = "印尼", ["PHL"] = "菲律賓",
        ["IND"] = "印度", ["AUS"] = "澳洲", ["NZL"] = "紐西蘭", ["DEU"] = "德國", ["GBR"] = "英國", ["FRA"] = "法國",
        ["ITA"] = "義大利", ["NLD"] = "荷蘭", ["ESP"] = "西班牙", ["CHE"] = "瑞士", ["SWE"] = "瑞典", ["CAN"] = "加拿大",
        ["MEX"] = "墨西哥", ["BRA"] = "巴西", ["RUS"] = "俄羅斯", ["SAU"] = "沙烏地阿拉伯", ["ARE"] = "阿拉伯聯合大公國",
        ["TUR"] = "土耳其", ["ZAF"] = "南非", ["ISR"] = "以色列", ["POL"] = "波蘭", ["BEL"] = "比利時", ["AUT"] = "奧地利",
        ["IRL"] = "愛爾蘭", ["NOR"] = "挪威", ["DNK"] = "丹麥", ["FIN"] = "芬蘭", ["KHM"] = "柬埔寨", ["MMR"] = "緬甸",
        ["BGD"] = "孟加拉", ["PAK"] = "巴基斯坦", ["LKA"] = "斯里蘭卡", ["ARG"] = "阿根廷", ["CHL"] = "智利", ["EGY"] = "埃及",
        ["WLD"] = "全球",
    };

    /// <summary>歐洲央行匯率的幣別中文名稱。</summary>
    public static readonly IReadOnlyDictionary<string, string> CurrencyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = "美元", ["JPY"] = "日圓", ["CNY"] = "人民幣", ["KRW"] = "韓元", ["HKD"] = "港幣", ["SGD"] = "新加坡幣",
        ["GBP"] = "英鎊", ["CHF"] = "瑞士法郎", ["AUD"] = "澳幣", ["NZD"] = "紐西蘭幣", ["CAD"] = "加拿大幣", ["THB"] = "泰銖",
        ["MYR"] = "馬來西亞令吉", ["IDR"] = "印尼盾", ["PHP"] = "菲律賓披索", ["INR"] = "印度盧比", ["SEK"] = "瑞典克朗",
        ["NOK"] = "挪威克朗", ["DKK"] = "丹麥克朗", ["PLN"] = "波蘭茲羅提", ["CZK"] = "捷克克朗", ["HUF"] = "匈牙利福林",
        ["RON"] = "羅馬尼亞列伊", ["BGN"] = "保加利亞列弗", ["TRY"] = "土耳其里拉", ["ISK"] = "冰島克朗", ["ILS"] = "以色列新謝克爾",
        ["MXN"] = "墨西哥披索", ["BRL"] = "巴西雷亞爾", ["ZAR"] = "南非蘭特",
    };

    public static string CountryName(string code, string? fallback) =>
        ChineseNames.TryGetValue(code, out var zh) ? zh : string.IsNullOrWhiteSpace(fallback) ? code : fallback;
}
