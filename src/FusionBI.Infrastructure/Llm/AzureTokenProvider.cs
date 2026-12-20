using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Llm;

/// <summary>
/// 取得呼叫 Azure 模型用的 Microsoft Entra ID 存取權杖（不依賴 Azure.Identity 套件）。依序嘗試：
///   1. 服務主體：設定或環境變數（AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET）的租用戶、用戶端識別碼與密碼；
///   2. 受控識別（App Service / Functions：IDENTITY_ENDPOINT；Azure VM：IMDS）。
/// 權杖快取到到期前 5 分鐘。
/// </summary>
public sealed class AzureTokenProvider(IHttpClientFactory httpFactory, ILogger<AzureTokenProvider> logger)
{
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> _cache = new();

    public async Task<string> GetTokenAsync(AzureFoundrySettings s, CancellationToken ct)
    {
        var scope = s.EffectiveTokenScope;
        var tenant = FirstNonEmpty(s.TenantId, Environment.GetEnvironmentVariable("AZURE_TENANT_ID"));
        var clientId = FirstNonEmpty(s.ClientId, Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"));
        var secret = FirstNonEmpty(s.ClientSecret, Environment.GetEnvironmentVariable("AZURE_CLIENT_SECRET"));

        var key = $"{tenant}|{clientId}|{scope}|{(secret is null ? "mi" : "sp")}";
        if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
            return cached.Token;

        var http = httpFactory.CreateClient("llm");
        var (token, expires) = tenant is not null && clientId is not null && secret is not null
            ? await ClientCredentialsAsync(http, tenant, clientId, secret, scope, ct)
            : await ManagedIdentityAsync(http, clientId, scope, ct);
        _cache[key] = (token, expires);
        return token;
    }

    private static async Task<(string, DateTimeOffset)> ClientCredentialsAsync(
        HttpClient http, string tenant, string clientId, string secret, string scope, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
                ["scope"] = scope,
            }),
        };
        using var resp = await http.SendAsync(req, ct);
        var json = await ReadJsonAsync(resp, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var desc = json?["error_description"]?.ToString()?.Split('\n')[0] ?? $"HTTP {(int)resp.StatusCode}";
            throw new LlmProviderException("Microsoft Entra ID 取得權杖失敗（服務主體）：" + desc);
        }
        return Parse(json, "expires_in");
    }

    private async Task<(string, DateTimeOffset)> ManagedIdentityAsync(HttpClient http, string? clientId, string scope, CancellationToken ct)
    {
        var resource = scope.EndsWith("/.default", StringComparison.Ordinal) ? scope[..^"/.default".Length] : scope;
        var endpoint = Environment.GetEnvironmentVariable("IDENTITY_ENDPOINT");
        var header = Environment.GetEnvironmentVariable("IDENTITY_HEADER");
        HttpRequestMessage req;
        if (!string.IsNullOrEmpty(endpoint) && !string.IsNullOrEmpty(header))
        {
            // App Service / Azure Functions
            var url = $"{endpoint}?resource={Uri.EscapeDataString(resource)}&api-version=2019-08-01" +
                      (clientId is null ? "" : $"&client_id={Uri.EscapeDataString(clientId)}");
            req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("X-IDENTITY-HEADER", header);
        }
        else
        {
            // Azure VM / VM 擴展集：IMDS
            var url = $"http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource={Uri.EscapeDataString(resource)}" +
                      (clientId is null ? "" : $"&client_id={Uri.EscapeDataString(clientId)}");
            req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("Metadata", "true");
        }

        try
        {
            using (req)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var resp = await http.SendAsync(req, timeout.Token);
                var json = await ReadJsonAsync(resp, ct);
                if (!resp.IsSuccessStatusCode)
                    throw new LlmProviderException($"受控識別回應 HTTP {(int)resp.StatusCode}：{json?["error_description"] ?? json?["message"]}");
                return Parse(json, "expires_on");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "受控識別無法使用");
            throw new LlmProviderException(
                "無法取得 Microsoft Entra ID 權杖：沒有設定服務主體，這台主機也沒有 Azure 受控識別。" +
                "請在 AI 模型設定填入租用戶識別碼、用戶端識別碼與用戶端密碼（或設定環境變數 AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET），或改用 API 金鑰。");
        }
    }

    private static (string, DateTimeOffset) Parse(JsonObject? json, string expiryField)
    {
        var token = json?["access_token"]?.ToString() ?? throw new LlmProviderException("Microsoft Entra ID 回應中沒有 access_token。");
        var raw = json[expiryField]?.ToString() ?? json["expires_in"]?.ToString();
        DateTimeOffset expires = DateTimeOffset.UtcNow.AddMinutes(50);
        if (long.TryParse(raw, out var n))
            expires = expiryField == "expires_on" && n > 1_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(n) : DateTimeOffset.UtcNow.AddSeconds(n);
        return (token, expires);
    }

    private static async Task<JsonObject?> ReadJsonAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var text = await resp.Content.ReadAsStringAsync(ct);
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
