using System.Text.RegularExpressions;

namespace FusionBI.Domain.Settings;

/// <summary>
/// 品牌設定：網站名稱與圖示。每家公司可以換成自己的名稱和 logo，不用改程式。
/// 顯示在標題列、登入頁、瀏覽器分頁與常駐畫面。
/// </summary>
public sealed class BrandingSettings
{
    public const string DefaultName = "FusionBI";

    /// <summary>網站名稱（最多 40 字）。</summary>
    public string Name { get; set; } = DefaultName;

    /// <summary>圖示：內建圖示的代號（見 <see cref="BrandingRules.PresetIcons"/>），或 "custom" 用上傳的 logo。</summary>
    public string Icon { get; set; } = "bars";

    /// <summary>上傳的 logo（data URL：PNG / JPEG / WebP / SVG，最多約 200 KB）。只在 Icon = "custom" 時使用。</summary>
    public string? CustomLogo { get; set; }

    /// <summary>上傳 logo 的版本（每次換圖更新），讓瀏覽器重新抓圖。</summary>
    public string? LogoVersion { get; set; }
}

public static partial class BrandingRules
{
    /// <summary>內建圖示：bars 長條圖、fusion 融合圓、layers 資料層、trend 趨勢線、donut 環圈、nodes 節點網。</summary>
    public static readonly string[] PresetIcons = ["bars", "fusion", "layers", "trend", "donut", "nodes"];

    public const string Custom = "custom";
    public const int MaxNameLength = 40;
    /// <summary>data URL 的長度上限（base64 約 200 KB 的圖）。</summary>
    public const int MaxLogoLength = 280_000;

    [GeneratedRegex(@"^data:image/(png|jpeg|webp|svg\+xml);base64,[A-Za-z0-9+/]+={0,2}$")]
    private static partial Regex LogoPattern();

    public static string Normalize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? BrandingSettings.DefaultName : Regex.Replace(name.Trim(), @"\s+", " ");

    public static List<string> Validate(BrandingSettings b)
    {
        var errors = new List<string>();
        var name = Normalize(b.Name);
        if (name.Length > MaxNameLength) errors.Add($"網站名稱最多 {MaxNameLength} 個字。");
        if (name.Any(char.IsControl)) errors.Add("網站名稱不能有控制字元。");
        if (b.Icon != Custom && !PresetIcons.Contains(b.Icon)) errors.Add($"不認得的圖示「{b.Icon}」。");
        if (b.Icon == Custom && string.IsNullOrEmpty(b.CustomLogo)) errors.Add("選了「上傳 logo」，但還沒有上傳圖片。");
        if (!string.IsNullOrEmpty(b.CustomLogo))
        {
            if (b.CustomLogo.Length > MaxLogoLength) errors.Add("logo 圖片太大，請用 200 KB 以下的圖片。");
            else if (!LogoPattern().IsMatch(b.CustomLogo)) errors.Add("logo 只支援 PNG、JPEG、WebP、SVG 圖片。");
        }
        return errors;
    }

    /// <summary>把 data URL 拆成 (content type, bytes)；格式不對回傳 null。</summary>
    public static (string ContentType, byte[] Bytes)? Decode(string? dataUrl)
    {
        if (string.IsNullOrEmpty(dataUrl) || !LogoPattern().IsMatch(dataUrl)) return null;
        var comma = dataUrl.IndexOf(',');
        var type = dataUrl[5..dataUrl.IndexOf(';')];
        try { return (type, Convert.FromBase64String(dataUrl[(comma + 1)..])); }
        catch (FormatException) { return null; }
    }
}
