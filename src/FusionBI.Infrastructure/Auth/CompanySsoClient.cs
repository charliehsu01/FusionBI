using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Common;
using FusionBI.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Auth;

/// <summary>公司登入中心回傳的身分。</summary>
public sealed record CompanyIdentity(string UserId, string DisplayName, string? Email);

/// <summary>公司內部登入失敗（訊息會顯示在登入頁）。</summary>
public sealed class CompanySsoException(string message) : Exception(message);

/// <summary>驗證 API 的原始結果（給管理員「測試」時看）。</summary>
public sealed record CompanySsoProbe(
    bool Ok, string Message, int? StatusCode, string? ContentType, string? Body, bool BodyTruncated,
    CompanyIdentity? Identity, IReadOnlyList<SsoFieldValue> Values, long ElapsedMs);

/// <summary>回應中一個有值的欄位：路徑與值（測試時列出來，讓管理員直接選）。</summary>
public sealed record SsoFieldValue(string Path, string Value);

/// <summary>
/// 用 token 呼叫公司的驗證 API，從回傳的 JSON 取出帳號、姓名、email。
/// 網址、標頭、內容裡的 {token} / {ip} 依位置做正確的跳脫（網址 → URL 編碼、JSON → JSON 字串、表單 → 表單編碼），
/// ${環境變數} 在送出前展開。只由後端呼叫，token 不會經過其他地方。
/// </summary>
public sealed class CompanySsoClient(IHttpClientFactory httpFactory, ILogger<CompanySsoClient> log)
{
    public const string HttpClientName = "company-sso";
    private const int MaxBody = 256 * 1024;

    /// <summary>登入：成功回傳身分，失敗丟 <see cref="CompanySsoException"/>（訊息給使用者看）。</summary>
    public async Task<CompanyIdentity> ValidateAsync(CompanySsoSettings s, string token, string? ip, CancellationToken ct)
    {
        var r = await ProbeAsync(s, token, ip, ct);
        if (!r.Ok || r.Identity is null)
        {
            log.LogWarning("公司內部登入失敗：{Message}（HTTP {Status}）", r.Message, r.StatusCode);
            throw new CompanySsoException(r.Message);
        }
        return r.Identity;
    }

    /// <summary>呼叫驗證 API 並解析；不丟例外，結果與原始回應一起回傳。</summary>
    public async Task<CompanySsoProbe> ProbeAsync(CompanySsoSettings s, string token, string? ip, CancellationToken ct)
    {
        var started = Environment.TickCount64;
        long Elapsed() => Environment.TickCount64 - started;
        if (string.IsNullOrWhiteSpace(token))
            return new(false, "沒有拿到 token。", null, null, null, false, null, [], 0);
        if (token.Length > 16_384 || token.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return new(false, "token 格式不正確。", null, null, null, false, null, [], 0);

        HttpRequestMessage req;
        try
        {
            req = BuildRequest(s, token, ip ?? "");
        }
        catch (Exception e) when (e is UriFormatException or FormatException or InvalidOperationException or ArgumentException)
        {
            return new(false, $"驗證 API 設定有誤：{e.Message}", null, null, null, false, null, [], 0);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(s.TimeoutSeconds, 3, 120)));
        HttpResponseMessage res;
        try
        {
            res = await httpFactory.CreateClient(HttpClientName).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, $"驗證 API 超過 {s.TimeoutSeconds} 秒沒有回應。", null, null, null, false, null, [], Elapsed());
        }
        catch (HttpRequestException e)
        {
            return new(false, $"連不到驗證 API：{e.Message}", null, null, null, false, null, [], Elapsed());
        }
        finally
        {
            req.Dispose();
        }

        using (res)
        {
            var status = (int)res.StatusCode;
            var contentType = res.Content.Headers.ContentType?.MediaType;
            var (body, truncated) = await ReadBodyAsync(res, cts.Token);
            JsonNode? json = null;
            try { json = body.Length == 0 ? null : JsonNode.Parse(body); } catch (JsonException) { }
            var fields = json is null ? [] : Paths(json).Take(200)
                .Select(path => new SsoFieldValue(path, Text(Find(json, path)) is { } v && v.Length > 300 ? v[..300] + "…" : Text(Find(json, path)) ?? ""))
                .ToList();

            CompanySsoProbe Fail(string msg) => new(false, msg, status, contentType, body, truncated, null, fields, Elapsed());
            string? Detail() => s.MessageField.Length > 0 && json is not null ? Text(Find(json, s.MessageField)) : null;

            if (!res.IsSuccessStatusCode)
                return Fail(Detail() is { Length: > 0 } d ? $"登入中心拒絕：{d}" : $"驗證 API 回傳 HTTP {status}（token 可能已過期，請重新登入）。");
            if (json is null)
                return Fail(truncated ? "驗證 API 的回應太大，無法解析。" : "驗證 API 回傳的不是 JSON，無法取得身分資訊。");

            if (s.SuccessField.Length > 0)
            {
                var actual = Text(Find(json, s.SuccessField));
                if (!string.Equals(actual, s.SuccessValue, StringComparison.OrdinalIgnoreCase))
                    return Fail(Detail() is { Length: > 0 } d
                        ? $"登入中心拒絕：{d}"
                        : actual is null ? $"回應裡找不到成功欄位「{s.SuccessField}」。" : $"登入未通過（{s.SuccessField} = {actual}，成功應為 {s.SuccessValue}）。");
            }

            if (s.UserIdField.Length == 0)
                return Fail("驗證 API 有回應。請從下方的欄位中選一個當作帳號欄位。");
            var id = Text(Find(json, s.UserIdField))?.Trim();
            if (string.IsNullOrEmpty(id))
                return Fail($"回應裡找不到帳號欄位「{s.UserIdField}」。");
            if (id.Length > 200)
                return Fail("帳號欄位的值太長。");
            var name = (s.DisplayNameField.Length > 0 ? Text(Find(json, s.DisplayNameField))?.Trim() : null) is { Length: > 0 } n ? n : id;
            var email = s.EmailField.Length > 0 ? Text(Find(json, s.EmailField))?.Trim() : null;
            var identity = new CompanyIdentity(id, name.Length > 200 ? name[..200] : name, string.IsNullOrEmpty(email) ? null : email);
            return new(true, $"驗證成功：帳號 {identity.UserId}、姓名 {identity.DisplayName}{(identity.Email is null ? "" : $"、email {identity.Email}")}。",
                status, contentType, body, truncated, identity, fields, Elapsed());
        }
    }

    // ── 組出請求 ──

    public static HttpRequestMessage BuildRequest(CompanySsoSettings s, string token, string ip)
    {
        var url = Fill(EnvExpander.Expand(s.ValidateUrl) ?? "", token, ip, Uri.EscapeDataString);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && s.AllowHttp)))
            throw new InvalidOperationException("驗證 API 網址必須是 https://（公司內網可以勾選「允許使用 http」）。");

        var req = new HttpRequestMessage(s.ValidateMethod == SsoHttpMethod.Post ? HttpMethod.Post : HttpMethod.Get, uri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var h in s.ValidateHeaders)
        {
            var value = Fill(EnvExpander.Expand(h.Value) ?? "", token, ip, v => v);
            if (value.IndexOfAny(['\r', '\n']) >= 0) throw new InvalidOperationException($"標頭「{h.Name}」的值不能換行。");
            req.Headers.Remove(h.Name);
            if (!req.Headers.TryAddWithoutValidation(h.Name, value))
                throw new InvalidOperationException($"標頭「{h.Name}」不能在這裡設定。");
        }
        if (s.ValidateMethod == SsoHttpMethod.Post)
        {
            var template = EnvExpander.Expand(s.ValidateBody) ?? "";
            req.Content = s.BodyFormat == SsoBodyFormat.Form
                ? new StringContent(Fill(template, token, ip, Uri.EscapeDataString), Encoding.UTF8, "application/x-www-form-urlencoded")
                : new StringContent(Fill(template, token, ip, JsonInner), Encoding.UTF8, "application/json");
        }
        return req;
    }

    /// <summary>JSON 字串內容的跳脫（不含外層引號，{token} 寫在引號裡）。</summary>
    private static string JsonInner(string v) => JsonSerializer.Serialize(v)[1..^1];

    private static string Fill(string template, string token, string ip, Func<string, string> escape) =>
        template.Replace("{token}", escape(token), StringComparison.Ordinal).Replace("{ip}", escape(ip), StringComparison.Ordinal);

    private static async Task<(string Body, bool Truncated)> ReadBodyAsync(HttpResponseMessage res, CancellationToken ct)
    {
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxBody + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }
        var truncated = read > MaxBody;
        return (Encoding.UTF8.GetString(buffer, 0, Math.Min(read, MaxBody)), truncated);
    }

    // ── JSON 欄位 ──

    /// <summary>依 a.b.0.c 取值；物件的欄位名稱不分大小寫。</summary>
    public static JsonNode? Find(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
        {
            node = node switch
            {
                JsonObject o => o.TryGetPropertyValue(part, out var v) ? v
                    : o.FirstOrDefault(kv => string.Equals(kv.Key, part, StringComparison.OrdinalIgnoreCase)).Value,
                JsonArray a when int.TryParse(part, out var i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>字串、數字、布林轉成文字；物件 / 陣列 / null 回傳 null。</summary>
    public static string? Text(JsonNode? node) => node is JsonValue v
        ? v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        }
        : null;

    /// <summary>回應裡所有「有值」的欄位路徑（讓管理員選帳號欄位）。</summary>
    public static IEnumerable<string> Paths(JsonNode node, string prefix = "", int depth = 0)
    {
        if (depth > 6) yield break;
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                    if (v is not null)
                        foreach (var p in Paths(v, prefix.Length == 0 ? k : $"{prefix}.{k}", depth + 1)) yield return p;
                break;
            case JsonArray a:
                for (var i = 0; i < Math.Min(a.Count, 3); i++)
                    if (a[i] is { } v)
                        foreach (var p in Paths(v, prefix.Length == 0 ? $"{i}" : $"{prefix}.{i}", depth + 1)) yield return p;
                break;
            case JsonValue when prefix.Length > 0:
                yield return prefix;
                break;
        }
    }
}
