namespace FusionBI.Application.Common;

/// <summary>
/// 這次請求使用者選的介面語言（zh-TW / zh-CN / en）。由 API 的中介層依 X-FusionBI-Lang 標頭或 ?lang= 設定，
/// 沿著 async 呼叫一路帶下去：後端訊息翻譯、AI 回答語言都看它。沒有設定時是繁體中文（原本的行為）。
/// </summary>
public static class UiLanguage
{
    public const string TraditionalChinese = "zh-TW";
    public const string SimplifiedChinese = "zh-CN";
    public const string English = "en";

    private static readonly AsyncLocal<string?> current = new();

    public static string Current
    {
        get => current.Value ?? TraditionalChinese;
        set => current.Value = Normalize(value);
    }

    /// <summary>把 zh-Hant、zh-hk、en-US 之類的寫法整理成三種之一；認不得就回繁體中文。</summary>
    public static string Normalize(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        if (v.Length == 0) return TraditionalChinese;
        if (v.StartsWith("en")) return English;
        if (v is "zh-cn" or "zh-sg" or "zh-hans" or "zh-hans-cn" or "cn" or "zh_cn") return SimplifiedChinese;
        if (v.StartsWith("zh-hans")) return SimplifiedChinese;
        return TraditionalChinese;
    }

    /// <summary>加在 AI 系統提示最後面的語言指示；繁體中文不用加（提示本身就是繁中）。</summary>
    public static string? AiInstruction(string language) => language switch
    {
        English => "\n\n## Response language\nThe user's interface is in English. Write every reply, explanation, question and summary in English. " +
                   "Report names, page names, visual titles, subtitles, descriptions and other text you create must also be in English. " +
                   "Keep data values, dataset names and field names exactly as they appear in the data (do not translate them in SQL).",
        SimplifiedChinese => "\n\n## 回复语言\n用户的界面是简体中文。所有回复、说明、提问与总结都用简体中文书写；你创建的报表名称、页面名称、视觉对象标题、副标题与说明也用简体中文。" +
                   "数据值、数据集名称与字段名称保持数据中的原样（SQL 里不要翻译）。",
        _ => null,
    };
}
