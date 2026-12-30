namespace FusionBI.Domain.Settings;

/// <summary>
/// 快照設定（「設定 → 快照」）：快照畫面的浮水印。
/// 舊版設定沒有這一段時用預設值。
/// </summary>
public sealed class SnapshotSettings
{
    public const string DefaultWatermark = "{site} · {time} · {user}";
    public const int DefaultWatermarkSize = 15;
    public const int MaxWatermarkLength = 80;
    public const int MinWatermarkSize = 10;
    public const int MaxWatermarkSize = 40;

    /// <summary>
    /// 浮水印文字（最多 80 字）。可用 {site} 網站名稱、{time} 快照時間、{user} 看的人、{report} 報表名稱；
    /// 空字串 = 不加浮水印；null = 沒設定過，用預設文字（<see cref="DefaultWatermark"/>）。
    /// </summary>
    public string? Watermark { get; set; }

    /// <summary>浮水印字的大小（像素，10–40）；null = 預設 15。</summary>
    public int? WatermarkSize { get; set; }

    public string EffectiveWatermark() => Watermark ?? DefaultWatermark;
    public int EffectiveWatermarkSize() => WatermarkSize ?? DefaultWatermarkSize;

    public static List<string> Validate(SnapshotSettings s)
    {
        var errors = new List<string>();
        var mark = s.Watermark ?? "";
        if (mark.Length > MaxWatermarkLength) errors.Add($"浮水印文字最多 {MaxWatermarkLength} 個字。");
        if (mark.Any(char.IsControl)) errors.Add("浮水印文字不能有換行或控制字元。");
        if (s.WatermarkSize is { } size && (size < MinWatermarkSize || size > MaxWatermarkSize))
            errors.Add($"浮水印字的大小要在 {MinWatermarkSize} 到 {MaxWatermarkSize} 之間。");
        return errors;
    }
}
