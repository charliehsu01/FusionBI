using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Domain.Settings;

namespace FusionBI.Infrastructure.Auth;

/// <summary>從 Entra ID ID token 取得的登入者身分。</summary>
public sealed record EntraIdentity(string TenantId, string ObjectId, string Username, string? Email, string DisplayName);

/// <summary>Entra ID 登入失敗（訊息會顯示在登入頁）。</summary>
public class EntraLoginException(string message) : Exception(message);

/// <summary>
/// Microsoft Entra ID 的 OpenID Connect 授權碼流程（+ PKCE），只使用 .NET 內建元件：
/// 1. 讀取租用戶的 OpenID 設定（discovery）與簽章金鑰（JWKS），各自快取。
/// 2. 組出授權網址，讓瀏覽器到 Microsoft 登入。
/// 3. 回呼時用授權碼 + client secret + PKCE verifier 換取 ID token。
/// 4. 驗證 ID token：RS256 簽章、issuer、audience、有效期限、nonce、租用戶。
/// 設定在管理頁修改後立即生效（每次登入都讀最新設定），不需重啟。
/// </summary>
public sealed class EntraIdClient(IHttpClientFactory httpFactory, TimeProvider clock)
{
    private sealed record Metadata(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string JwksUri, DateTimeOffset FetchedAt);
    private sealed record KeySet(IReadOnlyList<JsonObject> Keys, DateTimeOffset FetchedAt);

    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<string, Metadata> _metadata = new();
    private readonly ConcurrentDictionary<string, KeySet> _keys = new();

    private HttpClient Http => httpFactory.CreateClient("entra");

    /// <summary>「測試設定」：確認租用戶存在、可以取得登入設定與簽章金鑰。</summary>
    public async Task<string> TestAsync(EntraIdSettings s, CancellationToken ct)
    {
        var meta = await GetMetadataAsync(s, ct, force: true);
        var keys = await GetKeysAsync(meta, ct, force: true);
        return $"已連到租用戶，取得 {keys.Count} 把簽章金鑰。Issuer：{meta.Issuer}";
    }

    public async Task<string> BuildAuthorizeUrlAsync(EntraIdSettings s, string redirectUri, string state, string nonce, string codeVerifier, CancellationToken ct)
    {
        var meta = await GetMetadataAsync(s, ct);
        var query = new Dictionary<string, string>
        {
            ["client_id"] = s.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier))),
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        };
        return meta.AuthorizationEndpoint + (meta.AuthorizationEndpoint.Contains('?') ? "&" : "?")
            + string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
    }

    /// <summary>SPA 模式：給前端的授權與 token 端點（前端自己帶 PKCE 去換 ID token）。</summary>
    public async Task<(string AuthorizationEndpoint, string TokenEndpoint)> GetEndpointsAsync(EntraIdSettings s, CancellationToken ct)
    {
        var meta = await GetMetadataAsync(s, ct);
        return (meta.AuthorizationEndpoint, meta.TokenEndpoint);
    }

    /// <summary>SPA 模式：驗證前端交回來的 ID token（簽章、issuer、audience、有效期限、nonce）。</summary>
    public async Task<EntraIdentity> ValidateAsync(EntraIdSettings s, string idToken, string nonce, CancellationToken ct)
    {
        var meta = await GetMetadataAsync(s, ct);
        var keys = await GetKeysAsync(meta, ct);
        try
        {
            return ValidateIdToken(idToken, keys, meta.Issuer, s.ClientId, nonce, clock.GetUtcNow());
        }
        catch (UnknownKeyException)
        {
            keys = await GetKeysAsync(meta, ct, force: true);
            return ValidateIdToken(idToken, keys, meta.Issuer, s.ClientId, nonce, clock.GetUtcNow());
        }
    }

    /// <summary>用授權碼換 ID token，驗證後回傳身分。</summary>
    public async Task<EntraIdentity> RedeemAsync(EntraIdSettings s, string code, string redirectUri, string codeVerifier, string nonce, CancellationToken ct)
    {
        var meta = await GetMetadataAsync(s, ct);
        using var res = await Http.PostAsync(meta.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = s.ClientId,
            ["client_secret"] = s.ClientSecret ?? "",
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["scope"] = "openid profile email",
        }), ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        JsonNode? json;
        try { json = JsonNode.Parse(body); } catch (JsonException) { json = null; }
        if (!res.IsSuccessStatusCode)
        {
            var desc = json?["error_description"]?.GetValue<string>() ?? body;
            throw new EntraLoginException("Microsoft 拒絕了這次登入：" + FirstLine(desc));
        }
        var idToken = json?["id_token"]?.GetValue<string>() ?? throw new EntraLoginException("Microsoft 沒有回傳 ID token。");

        var keys = await GetKeysAsync(meta, ct);
        try
        {
            return ValidateIdToken(idToken, keys, meta.Issuer, s.ClientId, nonce, clock.GetUtcNow());
        }
        catch (UnknownKeyException)
        {
            // 簽章金鑰輪替：重新下載一次再驗證
            keys = await GetKeysAsync(meta, ct, force: true);
            return ValidateIdToken(idToken, keys, meta.Issuer, s.ClientId, nonce, clock.GetUtcNow());
        }
    }

    private sealed class UnknownKeyException() : EntraLoginException("找不到對應的簽章金鑰。");

    /// <summary>驗證 ID token（public static 以便單元測試）。格式錯誤一律回報為登入失敗，不外洩技術細節。</summary>
    public static EntraIdentity ValidateIdToken(string jwt, IReadOnlyList<JsonObject> keys, string issuer, string audience, string nonce, DateTimeOffset now)
    {
        try
        {
            return ValidateCore(jwt, keys, issuer, audience, nonce, now);
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or ArgumentException or CryptographicException or NullReferenceException)
        {
            throw new EntraLoginException("ID token 格式不正確，請重新登入。");
        }
    }

    private static EntraIdentity ValidateCore(string jwt, IReadOnlyList<JsonObject> keys, string issuer, string audience, string nonce, DateTimeOffset now)
    {
        var parts = jwt.Split('.');
        if (parts.Length != 3) throw new EntraLoginException("ID token 格式不正確。");

        var header = JsonNode.Parse(FromBase64Url(parts[0]))!.AsObject();
        if (header["alg"]?.GetValue<string>() != "RS256") throw new EntraLoginException("ID token 簽章演算法不支援。");
        var kid = header["kid"]?.GetValue<string>();
        var key = keys.FirstOrDefault(k => k["kid"]?.GetValue<string>() == kid && (k["kty"]?.GetValue<string>() ?? "RSA") == "RSA")
                  ?? throw new UnknownKeyException();

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = FromBase64Url(key["n"]!.GetValue<string>()),
            Exponent = FromBase64Url(key["e"]!.GetValue<string>()),
        });
        var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        if (!rsa.VerifyData(signed, FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new EntraLoginException("ID token 簽章驗證失敗。");

        var claims = JsonNode.Parse(FromBase64Url(parts[1]))!.AsObject();
        string? Str(string name) => claims[name] is JsonValue v && v.TryGetValue<string>(out var x) ? x : null;
        long? Num(string name) => claims[name] is JsonValue v && v.TryGetValue<long>(out var x) ? x : null;

        var tid = Str("tid") ?? "";
        // 多租用戶端點的 issuer 帶有 {tenantid} 佔位字
        var expectedIssuer = issuer.Replace("{tenantid}", tid, StringComparison.Ordinal);
        if (Str("iss") != expectedIssuer) throw new EntraLoginException("ID token 的發行者不符，請確認租用戶設定。");

        var audOk = claims["aud"] switch
        {
            JsonValue v when v.TryGetValue<string>(out var a) => a == audience,
            JsonArray arr => arr.Any(x => x?.GetValue<string>() == audience),
            _ => false,
        };
        if (!audOk) throw new EntraLoginException("ID token 的對象不符，請確認應用程式（用戶端）識別碼。");

        var skew = TimeSpan.FromMinutes(5);
        if (Num("exp") is not { } exp || DateTimeOffset.FromUnixTimeSeconds(exp) + skew < now)
            throw new EntraLoginException("登入已逾時，請重新登入。");
        if (Num("nbf") is { } nbf && DateTimeOffset.FromUnixTimeSeconds(nbf) - skew > now)
            throw new EntraLoginException("ID token 尚未生效，請確認伺服器時間正確。");
        if (Str("nonce") != nonce) throw new EntraLoginException("登入驗證碼不符，請重新登入。");

        var oid = Str("oid") ?? Str("sub") ?? throw new EntraLoginException("ID token 缺少使用者識別碼。");
        var email = Str("email");
        var username = Str("preferred_username") ?? email ?? oid;
        var name = Str("name") ?? username;
        return new EntraIdentity(tid, oid, username, email ?? (username.Contains('@') ? username : null), name);
    }

    private async Task<Metadata> GetMetadataAsync(EntraIdSettings s, CancellationToken ct, bool force = false)
    {
        if (!s.IsConfigured) throw new EntraLoginException("Entra ID 登入尚未設定完成，請聯絡系統管理員。");
        var url = $"{s.Authority.TrimEnd('/')}/{Uri.EscapeDataString(s.TenantId)}/v2.0/.well-known/openid-configuration";
        if (!force && _metadata.TryGetValue(url, out var cached) && clock.GetUtcNow() - cached.FetchedAt < CacheFor) return cached;

        JsonNode json;
        try
        {
            using var res = await Http.GetAsync(url, ct);
            if (!res.IsSuccessStatusCode)
                throw new EntraLoginException($"找不到租用戶「{s.TenantId}」的登入設定（HTTP {(int)res.StatusCode}），請確認目錄（租用戶）識別碼。");
            json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!;
        }
        catch (HttpRequestException e)
        {
            throw new EntraLoginException("連不到 Microsoft 登入服務：" + e.Message);
        }
        var meta = new Metadata(
            json["issuer"]!.GetValue<string>(),
            json["authorization_endpoint"]!.GetValue<string>(),
            json["token_endpoint"]!.GetValue<string>(),
            json["jwks_uri"]!.GetValue<string>(),
            clock.GetUtcNow());
        _metadata[url] = meta;
        return meta;
    }

    private async Task<IReadOnlyList<JsonObject>> GetKeysAsync(Metadata meta, CancellationToken ct, bool force = false)
    {
        if (!force && _keys.TryGetValue(meta.JwksUri, out var cached) && clock.GetUtcNow() - cached.FetchedAt < CacheFor) return cached.Keys;
        using var res = await Http.GetAsync(meta.JwksUri, ct);
        res.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!;
        var keys = json["keys"]!.AsArray().OfType<JsonObject>().ToList();
        _keys[meta.JwksUri] = new KeySet(keys, clock.GetUtcNow());
        return keys;
    }

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '='));
    }

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();
}
