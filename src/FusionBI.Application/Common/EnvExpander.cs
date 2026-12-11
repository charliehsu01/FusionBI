using System.Text.RegularExpressions;

namespace FusionBI.Application.Common;

/// <summary>
/// 設定值中的 ${ENV_NAME} 會在使用時以環境變數取代，
/// 讓 API 金鑰、PAT 等敏感資料可以只放在環境變數或 .env（已被 .gitignore 排除），不寫進設定檔。
/// </summary>
public static partial class EnvExpander
{
    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Placeholder();

    public static string? Expand(string? value) =>
        string.IsNullOrEmpty(value) || !value.Contains("${", StringComparison.Ordinal)
            ? value
            : Placeholder().Replace(value, m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? "");

    /// <summary>值為空時改用指定的環境變數。</summary>
    public static string? ExpandOr(string? value, string envFallback)
    {
        var v = Expand(value);
        return string.IsNullOrWhiteSpace(v) ? Environment.GetEnvironmentVariable(envFallback) : v;
    }
}
