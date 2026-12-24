using System.Text.RegularExpressions;

namespace FusionBI.Domain.Reports;

/// <summary>
/// 複製報表：產生不會和現有報表重複的識別碼與預設名稱。
/// 識別碼的格式和 SpecValidator 一致（小寫英數、_、-，最多 64 字）。
/// </summary>
public static partial class ReportCopies
{
    public const int MaxTitleLength = 200;

    [GeneratedRegex("-copy(-[0-9]+)?$")]
    private static partial Regex CopySuffix();

    /// <summary>「原名（副本）」：原名已經是副本時不重複加。</summary>
    public static string DefaultTitle(string title)
    {
        var t = string.IsNullOrWhiteSpace(title) ? "報表" : title.Trim();
        return t.EndsWith("（副本）", StringComparison.Ordinal) ? t : t + "（副本）";
    }

    /// <summary>
    /// 新識別碼：sales-overview → sales-overview-copy → sales-overview-copy-2 …（已經是副本的話接著編號）。
    /// exists 用來檢查識別碼是否已被使用。
    /// </summary>
    public static async Task<string> NewIdAsync(string sourceId, Func<string, Task<bool>> exists)
    {
        var baseId = CopySuffix().Replace(sourceId.Trim().ToLowerInvariant(), "");
        baseId = Regex.Replace(baseId, "[^a-z0-9_-]+", "-").Trim('-', '_');
        if (baseId.Length == 0 || !char.IsAsciiLetterOrDigit(baseId[0])) baseId = "report";
        for (var n = 1; n < 1000; n++)
        {
            var suffix = n == 1 ? "-copy" : $"-copy-{n}";
            var head = baseId.Length + suffix.Length > 64 ? baseId[..(64 - suffix.Length)].TrimEnd('-', '_') : baseId;
            var id = head + suffix;
            if (!await exists(id)) return id;
        }
        return $"report-{Guid.NewGuid():N}"[..32];
    }
}
