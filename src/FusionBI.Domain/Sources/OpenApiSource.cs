using System.Text.RegularExpressions;

namespace FusionBI.Domain.Sources;

/// <summary>
/// REST API（OpenAPI / Swagger）資料來源：讀對方的規格檔，管理員勾選要開放的 GET 端點，每個端點是一個資料集。
/// 只會呼叫 GET、只連規格裡（或管理員指定）的伺服器；驗證用的金鑰加密存檔、畫面上遮罩。
/// </summary>
public sealed class OpenApiSourceSettings
{
    public const int DefaultMaxRows = 100_000;
    public const int MaxMaxRows = 1_000_000;
    /// <summary>上傳的規格檔大小上限（字元）。</summary>
    public const int MaxSpecLength = 5_000_000;

    /// <summary>規格檔網址，例如 https://erp.company.local/swagger/v1/swagger.json（要回傳 JSON）。</summary>
    public string? SpecUrl { get; set; }

    /// <summary>上傳的規格檔內容（JSON；YAML 由前端先轉成 JSON）。有值時優先使用，不再讀網址。</summary>
    public string? SpecText { get; set; }

    /// <summary>API 的伺服器網址（選填）：覆寫規格裡的 servers，例如測試機換正式機。</summary>
    public string? BaseUrl { get; set; }

    public OpenApiAuth Auth { get; set; } = new();

    /// <summary>每次最多取回的列數（含分頁合計）。</summary>
    public int MaxRows { get; set; } = DefaultMaxRows;

    /// <summary>開放給報表使用的端點。</summary>
    public List<OpenApiOperation> Operations { get; set; } = [];
}

public enum OpenApiAuthType
{
    None,
    /// <summary>API Key：放在標頭（例如 X-Api-Key）或網址參數（例如 api_key）。</summary>
    ApiKey,
    /// <summary>Authorization: Bearer {token}</summary>
    Bearer,
    /// <summary>Authorization: Basic {帳號:密碼}</summary>
    Basic,
}

public enum OpenApiKeyLocation
{
    Header,
    Query,
}

public sealed class OpenApiAuth
{
    public OpenApiAuthType Type { get; set; } = OpenApiAuthType.None;
    /// <summary>API Key 放的位置。</summary>
    public OpenApiKeyLocation In { get; set; } = OpenApiKeyLocation.Header;
    /// <summary>API Key 的標頭或參數名稱，例如 X-Api-Key、api_key。</summary>
    public string? Name { get; set; } = "X-Api-Key";
    /// <summary>Basic 驗證的帳號。</summary>
    public string? Username { get; set; }
    /// <summary>API Key / Bearer token / Basic 密碼：存檔時加密、畫面上遮罩；也可以寫 ${環境變數名稱}。</summary>
    public string? Secret { get; set; }
}

public enum OpenApiPagingType
{
    None,
    /// <summary>頁碼：page=1、2、3…（每頁筆數參數選填）。</summary>
    Page,
    /// <summary>位移：offset=0、100、200…（搭配 limit）。</summary>
    Offset,
    /// <summary>游標：回應裡有下一頁的 cursor，下一次帶在參數上。</summary>
    Cursor,
}

/// <summary>開放的一個端點（一定是 GET）。</summary>
public sealed class OpenApiOperation
{
    /// <summary>識別碼（報表引用）：小寫英數與 _，例如 list_orders。</summary>
    public string Key { get; set; } = "";
    /// <summary>端點路徑（規格裡的寫法），例如 /api/orders/{id}。</summary>
    public string Path { get; set; } = "";
    /// <summary>顯示名稱（選填）。</summary>
    public string? Label { get; set; }
    public string? Description { get; set; }
    /// <summary>資料在回應裡的位置（JSON Pointer，例如 /data/items）；留空 = 自動找。</summary>
    public string? DataPath { get; set; }
    public OpenApiPaging Paging { get; set; } = new();
}

public sealed class OpenApiPaging
{
    public OpenApiPagingType Type { get; set; } = OpenApiPagingType.None;
    /// <summary>Page：頁碼參數（page）；Offset：位移參數（offset）；Cursor：游標參數（cursor）。</summary>
    public string? Param { get; set; }
    /// <summary>每頁筆數的參數（例如 pageSize、limit），選填。</summary>
    public string? SizeParam { get; set; }
    /// <summary>每頁筆數。</summary>
    public int PageSize { get; set; } = 100;
    /// <summary>Page：第一頁的頁碼（通常是 1，有些 API 從 0 開始）。</summary>
    public int StartAt { get; set; } = 1;
    /// <summary>Cursor：下一頁游標在回應裡的位置（JSON Pointer，例如 /next_cursor、/meta/next）。</summary>
    public string? NextPath { get; set; }
    /// <summary>最多讀幾頁（避免無限迴圈）。</summary>
    public int MaxPages { get; set; } = 50;
}

public static partial class OpenApiSourceValidator
{
    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^/[^\\s?#]*$")]
    private static partial Regex PathPattern();

    [GeneratedRegex("^[A-Za-z0-9_.\\-\\[\\]]{1,64}$")]
    private static partial Regex ParamName();

    [GeneratedRegex("^[A-Za-z0-9!#$%&'*+.^_`|~-]{1,64}$")]
    private static partial Regex HeaderName();

    public static List<string> Validate(OpenApiSourceSettings? s)
    {
        var errors = new List<string>();
        if (s is null) return ["請填寫 REST API 的設定。"];
        if (string.IsNullOrWhiteSpace(s.SpecText) && string.IsNullOrWhiteSpace(s.SpecUrl))
            errors.Add("請填寫規格檔網址，或上傳規格檔。");
        if (!string.IsNullOrWhiteSpace(s.SpecUrl) && !IsHttpUrl(s.SpecUrl)) errors.Add("規格檔網址要是 http:// 或 https:// 開頭。");
        if (!string.IsNullOrWhiteSpace(s.BaseUrl) && !IsHttpUrl(s.BaseUrl)) errors.Add("API 伺服器網址要是 http:// 或 https:// 開頭。");
        if (s.SpecText?.Length > OpenApiSourceSettings.MaxSpecLength) errors.Add("規格檔太大（最多約 5 MB）。");
        if (s.MaxRows is < 1 or > OpenApiSourceSettings.MaxMaxRows) errors.Add($"每次最多取回列數要在 1 到 {OpenApiSourceSettings.MaxMaxRows:N0} 之間。");

        var a = s.Auth ?? new OpenApiAuth();
        if (a.Type == OpenApiAuthType.ApiKey)
        {
            if (string.IsNullOrWhiteSpace(a.Name)) errors.Add("請填寫 API Key 的名稱（例如 X-Api-Key）。");
            else if (a.In == OpenApiKeyLocation.Header ? !HeaderName().IsMatch(a.Name.Trim()) : !ParamName().IsMatch(a.Name.Trim()))
                errors.Add($"API Key 的名稱「{a.Name}」格式不對。");
        }
        if (a.Type == OpenApiAuthType.Basic && string.IsNullOrWhiteSpace(a.Username)) errors.Add("Basic 驗證請填寫帳號。");

        var keys = new HashSet<string>();
        foreach (var op in s.Operations)
        {
            var label = string.IsNullOrWhiteSpace(op.Key) ? op.Path : op.Key;
            if (!KeyPattern().IsMatch(op.Key ?? "")) errors.Add($"端點「{label}」的識別碼要用小寫英文開頭，只能有小寫英數與 _。");
            else if (!keys.Add(op.Key)) errors.Add($"識別碼「{op.Key}」重複了。");
            if (!PathPattern().IsMatch(op.Path ?? "")) errors.Add($"端點「{label}」的路徑格式不對（要用 / 開頭，不能有 ? 或 #）。");
            if (!string.IsNullOrWhiteSpace(op.DataPath) && !op.DataPath.StartsWith('/')) errors.Add($"端點「{label}」的資料位置要用 / 開頭（例如 /data/items）。");
            var p = op.Paging ?? new OpenApiPaging();
            if (p.Type != OpenApiPagingType.None)
            {
                if (string.IsNullOrWhiteSpace(p.Param) || !ParamName().IsMatch(p.Param.Trim())) errors.Add($"端點「{label}」的分頁參數名稱沒填或格式不對。");
                if (!string.IsNullOrWhiteSpace(p.SizeParam) && !ParamName().IsMatch(p.SizeParam.Trim())) errors.Add($"端點「{label}」的每頁筆數參數名稱格式不對。");
                if (p.PageSize is < 1 or > 10_000) errors.Add($"端點「{label}」的每頁筆數要在 1 到 10,000 之間。");
                if (p.MaxPages is < 1 or > 1000) errors.Add($"端點「{label}」最多頁數要在 1 到 1,000 之間。");
                if (p.Type == OpenApiPagingType.Cursor && (string.IsNullOrWhiteSpace(p.NextPath) || !p.NextPath.StartsWith('/')))
                    errors.Add($"端點「{label}」用游標分頁時，要填下一頁游標在回應裡的位置（例如 /next_cursor）。");
            }
        }
        return errors;
    }

    public static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(u.Host);

    /// <summary>從方法 + 路徑產生識別碼，例如 GET /api/v1/orders/{id} → orders_by_id。</summary>
    public static string SuggestKey(string? operationId, string path)
    {
        static string Clean(string s) => Regex.Replace(Regex.Replace(s, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
        var fromId = Clean(operationId ?? "");
        if (fromId.Length > 0 && char.IsAsciiLetterLower(fromId[0])) return fromId.Length > 64 ? fromId[..64] : fromId;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !Regex.IsMatch(p, "^(api|v\\d+)$", RegexOptions.IgnoreCase))
            .Select(p => p.StartsWith('{') ? "by_" + Clean(p) : Clean(p))
            .Where(p => p.Length > 0);
        var key = string.Join("_", parts);
        if (key.Length == 0 || !char.IsAsciiLetterLower(key[0])) key = "get_" + key;
        key = key.Trim('_');
        return key.Length > 64 ? key[..64] : key;
    }
}
