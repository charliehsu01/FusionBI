using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FusionBI.Domain.Settings;

/// <summary>
/// 「設定 → 嵌入」：讓其他系統用 iframe 嵌入報表。
/// 流程：其他系統的後端用 API 金鑰呼叫 POST /api/embed/token 取得短效 token →
/// iframe 打開 /embed/{報表}?token=… → FusionBI 換成只能看這份報表的嵌入連線，之後可以一直開著、持續更新。
/// </summary>
public sealed class EmbedSettings
{
    /// <summary>嵌入連線閒置多久失效（分鐘）；有操作或自動更新就延長。</summary>
    public int IdleMinutes { get; set; } = 480;

    /// <summary>嵌入連線最長時間（小時），到了就要從原系統重新開啟；0 = 不限制。</summary>
    public int MaxHours { get; set; }

    /// <summary>選填：使用者瀏覽器看到的 FusionBI 網址（例如 https://bi.company.com）。其他系統經由內部網址呼叫時，回傳的嵌入網址用這個。</summary>
    public string PublicBaseUrl { get; set; } = "";

    public List<EmbedApp> Apps { get; set; } = [];
}

/// <summary>可以嵌入報表的一個外部系統。可以嵌入全部報表；用哪一份由 iframe 的網址決定。</summary>
public sealed class EmbedApp
{
    /// <summary>內建系統：管理員在報表「發佈」視窗產生帶 token 的網址用（第一次使用時自動建立，沒有 API 金鑰）。</summary>
    public const string PublishId = "publish";

    public string Id { get; set; } = "";

    /// <summary>顯示名稱，例如「ERP 系統」。</summary>
    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>API 金鑰的 SHA-256（金鑰本身只在產生時顯示一次，不儲存）。</summary>
    public string KeyHash { get; set; } = "";

    /// <summary>金鑰的開頭幾個字，讓管理員認得是哪一把。</summary>
    public string KeyPrefix { get; set; } = "";

    /// <summary>
    /// 可以來換 token 的位址（對方系統後端的 IP、IP 範圍如 10.0.0.0/24，或主機名稱如 erp.company.com）；
    /// 留空 = 不限制（只看金鑰）。
    /// </summary>
    public List<string> AllowedCallers { get; set; } = [];

    /// <summary>換到 token 後多久內要打開 iframe（秒）；token 只能用一次。</summary>
    public int TokenSeconds { get; set; } = 60;

    /// <summary>進階（選填）：允許用 iframe 嵌入的網站，例如 https://erp.company.com；留空 = 不限制。</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static partial class EmbedKeys
{
    /// <summary>產生新的 API 金鑰：回傳金鑰（只給管理員看一次）、雜湊與開頭。</summary>
    public static (string Key, string Hash, string Prefix) Generate()
    {
        var key = "fbk_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (key, Hash(key), key[..10]);
    }

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>比對金鑰（固定時間比較，不會因為比對速度洩漏資訊）。</summary>
    public static bool Matches(EmbedApp app, string key) =>
        app.KeyHash.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(app.KeyHash), Encoding.ASCII.GetBytes(Hash(key)));

    public static List<string> Validate(EmbedSettings s)
    {
        var errors = new List<string>();
        if (s.IdleMinutes is < 5 or > 43200) errors.Add("閒置失效時間要在 5 分鐘～30 天之間。");
        if (s.MaxHours is < 0 or > 8760) errors.Add("最長時間要在 0（不限制）～8760 小時之間。");
        if (s.PublicBaseUrl.Length > 0 && !IsWebUrl(s.PublicBaseUrl))
            errors.Add("FusionBI 對外網址要是完整網址，例如 https://bi.company.com。");
        return errors;
    }

    public static List<string> Validate(EmbedApp app)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(app.Name)) errors.Add("請填寫系統名稱。");
        else if (app.Name.Length > 60) errors.Add("系統名稱最多 60 個字。");
        if (app.TokenSeconds is < 10 or > 600) errors.Add("token 有效時間要在 10～600 秒之間。");
        foreach (var c in app.AllowedCallers)
            if (!CallerAddress.IsValid(c))
                errors.Add($"「{c}」不是位址：可以填 IP（10.0.0.5）、IP 範圍（10.0.0.0/24）或主機名稱（erp.company.com），不要加 http:// 或路徑。");
        if (app.AllowedCallers.Count > 50) errors.Add("可以換 token 的位址最多 50 個。");
        foreach (var o in app.AllowedOrigins)
            if (!OriginPattern().IsMatch(o))
                errors.Add($"「{o}」不是網站位址：只填到網域（和連接埠），例如 https://erp.company.com 或 http://localhost:8080，後面不要加路徑。");
        if (app.AllowedOrigins.Count > 20) errors.Add("允許的網站最多 20 個。");
        return errors;
    }

    private static bool IsWebUrl(string v) =>
        Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

    [GeneratedRegex(@"^https?://[A-Za-z0-9.\-]+(:\d{1,5})?$")]
    private static partial Regex OriginPattern();
}

/// <summary>「可以來換 token 的位址」：IP、IP 範圍（CIDR）或主機名稱。</summary>
public static partial class CallerAddress
{
    public static bool IsValid(string entry)
    {
        entry = entry.Trim();
        if (TryCidr(entry, out _, out _)) return true;
        if (System.Net.IPAddress.TryParse(entry, out _)) return true;
        return HostPattern().IsMatch(entry);
    }

    public static bool IsHostName(string entry) => !System.Net.IPAddress.TryParse(entry, out _) && !TryCidr(entry, out _, out _);

    /// <summary>位址是否符合 IP 或 IP 範圍（主機名稱要先解析成 IP，見 Matches 的 resolved）。</summary>
    public static bool Matches(string entry, System.Net.IPAddress caller, IEnumerable<System.Net.IPAddress>? resolved = null)
    {
        caller = Normalize(caller);
        entry = entry.Trim();
        if (TryCidr(entry, out var net, out var bits)) return InRange(caller, Normalize(net), bits);
        if (System.Net.IPAddress.TryParse(entry, out var ip)) return Normalize(ip).Equals(caller);
        return resolved?.Any(r => Normalize(r).Equals(caller)) == true;
    }

    /// <summary>IPv4 對應的 IPv6（::ffff:10.0.0.5）當成 IPv4 比對。</summary>
    public static System.Net.IPAddress Normalize(System.Net.IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    private static bool TryCidr(string entry, out System.Net.IPAddress net, out int bits)
    {
        net = System.Net.IPAddress.None;
        bits = 0;
        var slash = entry.IndexOf('/');
        if (slash <= 0 || !System.Net.IPAddress.TryParse(entry[..slash], out var n) || !int.TryParse(entry[(slash + 1)..], out bits)) return false;
        net = n;
        var max = n.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        return bits >= 0 && bits <= max;
    }

    private static bool InRange(System.Net.IPAddress ip, System.Net.IPAddress net, int bits)
    {
        if (ip.AddressFamily != net.AddressFamily) return false;
        var a = ip.GetAddressBytes();
        var b = net.GetAddressBytes();
        for (var i = 0; i < a.Length && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (byte)(0xFF << (8 - bits));
            if ((a[i] & mask) != (b[i] & mask)) return false;
        }
        return true;
    }

    [GeneratedRegex(@"^(?=.{1,253}$)[A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*$")]
    private static partial Regex HostPattern();
}
