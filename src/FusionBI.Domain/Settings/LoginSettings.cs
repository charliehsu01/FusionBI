using System.Text.RegularExpressions;
using FusionBI.Domain.Sources;

namespace FusionBI.Domain.Settings;

/// <summary>一般員工用哪一種方式登入。系統管理員一律用帳號密碼登入（不受這個設定影響）。</summary>
public enum LoginMethod
{
    /// <summary>FusionBI 本機帳號密碼。</summary>
    Local,
    /// <summary>Microsoft Entra ID（Azure AD）。</summary>
    EntraId,
    /// <summary>公司自己的登入中心（導到公司登入頁，拿 token 呼叫驗證 API 取得身分）。</summary>
    CompanySso,
}

/// <summary>「設定 → 登入方式」。</summary>
public sealed class LoginSettings
{
    public LoginMethod Method { get; set; } = LoginMethod.Local;

    /// <summary>使用單一登入時，一般員工仍可用帳號密碼登入（系統管理員一律可以）。</summary>
    public bool AllowMemberPassword { get; set; }

    /// <summary>打開登入頁時直接轉到單一登入頁（系統管理員用 /login?local=1 進入帳號密碼登入）。</summary>
    public bool AutoRedirect { get; set; }

    /// <summary>
    /// 舊版設定沒有「登入方式」：有啟用 Entra ID 就當作 Entra ID，並照舊允許帳號密碼登入。
    /// </summary>
    public static LoginSettings Effective(AppSettings s) => s.Login ?? (s.EntraId.Enabled
        ? new LoginSettings { Method = LoginMethod.EntraId, AllowMemberPassword = true }
        : new LoginSettings());

    /// <summary>一般員工能不能用帳號密碼登入。</summary>
    public bool MembersMayUsePassword => Method == LoginMethod.Local || AllowMemberPassword;
}

/// <summary>公司登入中心導回 FusionBI 時，token 放在哪裡。</summary>
public enum SsoTokenSource
{
    /// <summary>登入中心寫在共用上層網域的 cookie（例如 .company.com）。</summary>
    Cookie,
    /// <summary>導回網址的參數（?token=…），或用表單 POST 回來的欄位。</summary>
    Query,
}

public enum SsoHttpMethod { Get, Post }

public enum SsoBodyFormat { Json, Form }

/// <summary>
/// 公司內部登入（自訂 token 驗證）：
/// 1. 導到公司登入頁（帶上 FusionBI 的回傳網址）。
/// 2. 登入中心把 token 放在 cookie 或導回網址的參數。
/// 3. FusionBI 後端用 token 呼叫驗證 API，從回傳的 JSON 取出帳號、姓名、email。
/// 網址、標頭與內容可以寫 {token}（這次的 token）、{ip}（使用者 IP）與 ${環境變數}。
/// </summary>
public sealed class CompanySsoSettings
{
    /// <summary>公司登入頁，例如 https://sso.company.com/login。</summary>
    public string LoginUrl { get; set; } = "";

    /// <summary>帶給登入頁的回傳網址參數名稱（例如 returnUrl、redirect_uri、service）；留空 = 不帶。</summary>
    public string ReturnUrlParameter { get; set; } = "returnUrl";

    /// <summary>選填：固定的回傳網址（反向代理改變了網址時使用）；留空則依目前網址自動產生。</summary>
    public string CallbackUrl { get; set; } = "";

    public SsoTokenSource TokenSource { get; set; } = SsoTokenSource.Cookie;

    /// <summary>cookie 名稱或參數名稱。</summary>
    public string TokenName { get; set; } = "SSO_TOKEN";

    /// <summary>驗證 API，例如 https://sso.company.com/api/validate?token={token}。</summary>
    public string ValidateUrl { get; set; } = "";

    public SsoHttpMethod ValidateMethod { get; set; } = SsoHttpMethod.Get;

    /// <summary>呼叫驗證 API 時帶的標頭（例如 Authorization: Bearer {token}、X-Api-Key: ${SSO_KEY}）。機密值加密儲存。</summary>
    public List<SecretPair> ValidateHeaders { get; set; } = [];

    /// <summary>POST 的內容，例如 {"token":"{token}","appId":"fusionbi"}。</summary>
    public string ValidateBody { get; set; } = "";

    public SsoBodyFormat BodyFormat { get; set; } = SsoBodyFormat.Json;

    /// <summary>選填：判斷成功的欄位（例如 code、success、data.valid）；留空 = HTTP 2xx 就算成功。</summary>
    public string SuccessField { get; set; } = "";

    /// <summary>成功時 SuccessField 的值（例如 0、true、OK）。</summary>
    public string SuccessValue { get; set; } = "";

    /// <summary>選填：失敗時的錯誤訊息欄位（例如 message），會顯示在登入頁。</summary>
    public string MessageField { get; set; } = "";

    /// <summary>帳號欄位（必填，例如 data.empNo、userId）：同一個人每次登入都要一樣。</summary>
    public string UserIdField { get; set; } = "";

    public string DisplayNameField { get; set; } = "";

    public string EmailField { get; set; } = "";

    /// <summary>第一次登入時自動建立「一般員工」帳號；關閉時只有管理員事先建立的帳號（帳號名稱 = 公司帳號）能登入。</summary>
    public bool AutoCreateUsers { get; set; } = true;

    public string ButtonText { get; set; } = "使用公司帳號登入";

    /// <summary>選填：登出後轉到公司登出頁（否則公司登入中心仍登入著，下次會直接登入）。</summary>
    public string LogoutUrl { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// 允許 http:// 網址（公司內網的登入中心常沒有 https）。預設關閉：http 的 token 與身分資料是明文傳送，
    /// 只建議在公司內網使用。localhost 也一樣要勾選（一律由這個選項決定）。
    /// </summary>
    public bool AllowHttp { get; set; }

    public bool IsConfigured => LoginUrl.Length > 0 && ValidateUrl.Length > 0 && UserIdField.Length > 0 && TokenName.Length > 0;
}

/// <summary>公司內部登入設定檢查。</summary>
public static partial class CompanySsoValidator
{
    /// <param name="forTest">
    /// 測試驗證 API 時只檢查「呼叫得出去」需要的設定：登入頁網址與帳號欄位可以先不填，
    /// 管理員看完回應再選欄位。
    /// </param>
    public static List<string> Validate(CompanySsoSettings s, bool forTest = false)
    {
        var errors = new List<string>();
        void Url(string value, string label, bool required)
        {
            if (value.Length == 0) { if (required) errors.Add($"請填寫{label}。"); return; }
            if (value.Contains("${", StringComparison.Ordinal)) return; // 用環境變數指定，執行時才知道
            var sample = value.Replace("{token}", "x", StringComparison.Ordinal).Replace("{ip}", "x", StringComparison.Ordinal);
            if (!Uri.TryCreate(sample, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                errors.Add($"{label}必須是完整網址，例如 https://sso.company.com/…");
            else if (uri.Scheme == Uri.UriSchemeHttp && !s.AllowHttp)
                errors.Add($"{label}是 http://：請在 ③ 勾選「允許使用 http」，或改用 https://。");
        }
        Url(s.LoginUrl, "公司登入頁網址", !forTest);
        Url(s.ValidateUrl, "驗證 API 網址", true);
        Url(s.LogoutUrl, "登出網址", false);
        Url(s.CallbackUrl, "回傳網址", false);
        if (s.CallbackUrl.Length > 0 && !s.CallbackUrl.TrimEnd('/').EndsWith(CallbackPath, StringComparison.OrdinalIgnoreCase))
            errors.Add($"回傳網址結尾必須是 {CallbackPath}。");

        if (!NamePattern().IsMatch(s.TokenName))
            errors.Add("token 的 cookie / 參數名稱只能用英文、數字與 . _ -。");
        if (s.ReturnUrlParameter.Length > 0 && !NamePattern().IsMatch(s.ReturnUrlParameter))
            errors.Add("回傳網址參數名稱只能用英文、數字與 . _ -。");
        if (!s.ValidateUrl.Contains("{token}", StringComparison.Ordinal)
            && !s.ValidateBody.Contains("{token}", StringComparison.Ordinal)
            && !s.ValidateHeaders.Any(h => (h.Value ?? "").Contains("{token}", StringComparison.Ordinal)))
            errors.Add("驗證 API 要把 token 帶過去：請在網址、標頭或內容中寫 {token}。");
        if (s.ValidateMethod == SsoHttpMethod.Get && s.ValidateBody.Trim().Length > 0)
            errors.Add("GET 不能帶內容：請改成 POST，或把 {token} 寫在網址 / 標頭。");
        if (s.BodyFormat == SsoBodyFormat.Json && s.ValidateMethod == SsoHttpMethod.Post && s.ValidateBody.Trim().Length > 0)
        {
            try { System.Text.Json.JsonDocument.Parse(s.ValidateBody.Replace("{token}", "x", StringComparison.Ordinal).Replace("{ip}", "x", StringComparison.Ordinal)).Dispose(); }
            catch (System.Text.Json.JsonException) { errors.Add("POST 內容不是正確的 JSON（{token} 要放在引號裡，例如 \"token\":\"{token}\"）。"); }
        }
        foreach (var h in s.ValidateHeaders)
        {
            if (!HeaderPattern().IsMatch(h.Name)) errors.Add($"標頭名稱「{h.Name}」不正確。");
            if ((h.Value ?? "").IndexOfAny(['\r', '\n']) >= 0) errors.Add($"標頭「{h.Name}」的值不能換行。");
        }
        if (s.UserIdField.Length == 0 && !forTest) errors.Add("請填寫帳號欄位（驗證 API 回傳的 JSON 裡，哪個欄位是員工帳號）。");
        foreach (var (field, label) in new[] { (s.UserIdField, "帳號欄位"), (s.DisplayNameField, "姓名欄位"), (s.EmailField, "email 欄位"), (s.SuccessField, "成功欄位"), (s.MessageField, "訊息欄位") })
            if (field.Length > 0 && !PathPattern().IsMatch(field)) errors.Add($"{label}「{field}」格式不正確：用 . 分隔，例如 data.user.empNo 或 items.0.id。");
        if (s.TimeoutSeconds is < 3 or > 120) errors.Add("逾時秒數要在 3～120 之間。");
        return errors;
    }

    /// <summary>公司登入中心導回 FusionBI 的路徑。</summary>
    public const string CallbackPath = "/api/auth/sso/callback";

    [GeneratedRegex(@"^[A-Za-z0-9._\-]{1,100}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+.^_`|~\-]{1,100}$")]
    private static partial Regex HeaderPattern();

    [GeneratedRegex(@"^[^.\s]+(\.[^.\s]+)*$")]
    private static partial Regex PathPattern();
}

public static class CompanySsoUrls
{
    /// <summary>網址裡有 {returnUrl} 就替換；沒有就加上 ?參數=回傳網址。</summary>
    public static string WithReturnUrl(string url, string parameter, string returnUrl, bool appendWhenNoPlaceholder = true)
    {
        if (url.Contains("{returnUrl}", StringComparison.Ordinal))
            return url.Replace("{returnUrl}", Uri.EscapeDataString(returnUrl), StringComparison.Ordinal);
        if (!appendWhenNoPlaceholder || parameter.Length == 0) return url;
        var hash = url.IndexOf('#');
        var (head, tail) = hash < 0 ? (url, "") : (url[..hash], url[hash..]);
        return $"{head}{(head.Contains('?') ? "&" : "?")}{Uri.EscapeDataString(parameter)}={Uri.EscapeDataString(returnUrl)}{tail}";
    }
}
