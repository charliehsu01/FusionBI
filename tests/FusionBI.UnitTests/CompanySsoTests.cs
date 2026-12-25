using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Settings;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Auth;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class CompanySsoTests
{
    private static CompanySsoSettings Settings() => new()
    {
        LoginUrl = "https://sso.company.com/login",
        ValidateUrl = "https://sso.company.com/api/validate?token={token}",
        UserIdField = "data.empNo",
        DisplayNameField = "data.name",
        EmailField = "data.mail",
        SuccessField = "code",
        SuccessValue = "0",
        MessageField = "message",
    };

    [Fact]
    public void Validator_requires_urls_token_placeholder_and_fields()
    {
        Assert.Empty(CompanySsoValidator.Validate(Settings()));

        var bad = Settings();
        bad.ValidateUrl = "http://sso.company.com/api/validate"; // http、沒有 {token}
        bad.UserIdField = "";
        bad.TokenName = "bad name";
        var errors = string.Join("\n", CompanySsoValidator.Validate(bad));
        Assert.Contains("https", errors);
        Assert.Contains("{token}", errors);
        Assert.Contains("帳號欄位", errors);
        Assert.Contains("cookie / 參數名稱", errors);

        // 公司內網：勾選允許 http 後就可以用 http
        var intranet = Settings();
        intranet.LoginUrl = "http://sso.intra/login";
        intranet.ValidateUrl = "http://sso.intra/api/validate?token={token}";
        Assert.Equal(2, CompanySsoValidator.Validate(intranet).Count(e => e.Contains("允許使用 http")));
        intranet.AllowHttp = true;
        Assert.Empty(CompanySsoValidator.Validate(intranet));
        using (var req = CompanySsoClient.BuildRequest(intranet, "t", ""))
            Assert.Equal("http://sso.intra/api/validate?token=t", req.RequestUri!.AbsoluteUri);
        intranet.AllowHttp = false;
        Assert.Throws<InvalidOperationException>(() => CompanySsoClient.BuildRequest(intranet, "t", ""));
        // localhost 也一樣要勾選
        var local = Settings();
        local.ValidateUrl = "http://localhost:9830/api/validate?token={token}";
        Assert.Contains(CompanySsoValidator.Validate(local), e => e.Contains("允許使用 http"));
        local.AllowHttp = true;
        Assert.Empty(CompanySsoValidator.Validate(local));

        var json = Settings();
        json.ValidateUrl = "https://sso.company.com/api/validate";
        json.ValidateMethod = SsoHttpMethod.Post;
        json.ValidateBody = "{\"token\": {token}}"; // {token} 沒有引號：替換後不是 JSON
        Assert.Contains(CompanySsoValidator.Validate(json), e => e.Contains("JSON"));
        json.ValidateBody = "{\"token\":\"{token}\",\"app\":\"bi\"}";
        Assert.Empty(CompanySsoValidator.Validate(json));

        var header = Settings();
        header.ValidateUrl = "https://sso.company.com/api/me";
        header.ValidateHeaders = [new SecretPair { Name = "Authorization", Value = "Bearer {token}" }];
        Assert.Empty(CompanySsoValidator.Validate(header));

        var callback = Settings();
        callback.CallbackUrl = "https://bi.company.com/wrong";
        Assert.Contains(CompanySsoValidator.Validate(callback), e => e.Contains(CompanySsoValidator.CallbackPath));
    }

    [Fact]
    public async Task Token_is_escaped_for_each_place_it_is_used()
    {
        const string token = "a b&c\"d";
        var s = Settings();
        using (var get = CompanySsoClient.BuildRequest(s, token, "10.0.0.1"))
            Assert.Equal("https://sso.company.com/api/validate?token=a%20b%26c%22d", get.RequestUri!.AbsoluteUri);

        s.ValidateUrl = "https://sso.company.com/api/validate";
        s.ValidateMethod = SsoHttpMethod.Post;
        s.ValidateBody = "{\"token\":\"{token}\",\"ip\":\"{ip}\"}";
        s.ValidateHeaders = [new SecretPair { Name = "X-Api-Key", Value = "k1", Secret = true }];
        using (var post = CompanySsoClient.BuildRequest(s, token, "10.0.0.1"))
        {
            var body = JsonNode.Parse(await post.Content!.ReadAsStringAsync())!;
            Assert.Equal(token, body["token"]!.GetValue<string>());
            Assert.Equal("10.0.0.1", body["ip"]!.GetValue<string>());
            Assert.Equal("k1", post.Headers.GetValues("X-Api-Key").Single());
        }

        s.BodyFormat = SsoBodyFormat.Form;
        s.ValidateBody = "token={token}&app=bi";
        using var form = CompanySsoClient.BuildRequest(s, token, "");
        Assert.Equal("token=a%20b%26c%22d&app=bi", await form.Content!.ReadAsStringAsync());
        Assert.Equal("application/x-www-form-urlencoded", form.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public void Json_paths_find_values_case_insensitively()
    {
        var json = JsonNode.Parse("""{"Data":{"empNo":12345,"name":"王小明","groups":[{"id":"bi"}]},"ok":true}""")!;
        Assert.Equal("12345", CompanySsoClient.Text(CompanySsoClient.Find(json, "data.EmpNo")));
        Assert.Equal("bi", CompanySsoClient.Text(CompanySsoClient.Find(json, "data.groups.0.id")));
        Assert.Equal("true", CompanySsoClient.Text(CompanySsoClient.Find(json, "ok")));
        Assert.Null(CompanySsoClient.Find(json, "data.missing"));
        Assert.Null(CompanySsoClient.Text(CompanySsoClient.Find(json, "data"))); // 物件不是文字
        Assert.Equal("Data.empNo,Data.name,Data.groups.0.id,ok", string.Join(",", CompanySsoClient.Paths(json)));
    }

    [Fact]
    public async Task Probe_reads_identity_and_explains_failures()
    {
        var handler = new JsonHandler("""{"code":0,"data":{"empNo":"E001","name":"王小明","mail":"amy@company.com"}}""");
        var client = new CompanySsoClient(new FakeHttpFactory(handler), NullLogger<CompanySsoClient>.Instance);

        var ok = await client.ProbeAsync(Settings(), "tok", "1.2.3.4", CancellationToken.None);
        Assert.Equal((true, ok.Message), (ok.Ok, ok.Message));
        Assert.Equal(new CompanyIdentity("E001", "王小明", "amy@company.com"), ok.Identity);
        Assert.Equal("https://sso.company.com/api/validate?token=tok", handler.LastUri);
        Assert.Contains(new SsoFieldValue("data.empNo", "E001"), ok.Values);
        Assert.Contains(new SsoFieldValue("code", "0"), ok.Values);

        // 欄位還沒設定：一樣呼叫 API，列出所有欄位讓管理員選
        var blank = Settings();
        blank.UserIdField = "";
        blank.LoginUrl = "";
        Assert.Empty(CompanySsoValidator.Validate(blank, forTest: true));
        Assert.NotEmpty(CompanySsoValidator.Validate(blank));
        var first = await client.ProbeAsync(blank, "tok", null, CancellationToken.None);
        Assert.False(first.Ok);
        Assert.Contains("選一個當作帳號欄位", first.Message);
        Assert.Equal(4, first.Values.Count);

        handler.Body = """{"code":401,"message":"token 已過期"}""";
        var expired = await client.ProbeAsync(Settings(), "tok", null, CancellationToken.None);
        Assert.False(expired.Ok);
        Assert.Contains("token 已過期", expired.Message);

        handler.Body = """{"code":0,"data":{"name":"沒有帳號"}}""";
        Assert.Contains("data.empNo", (await client.ProbeAsync(Settings(), "tok", null, CancellationToken.None)).Message);

        handler.Body = "<html>login</html>";
        Assert.Contains("不是 JSON", (await client.ProbeAsync(Settings(), "tok", null, CancellationToken.None)).Message);

        handler.Status = HttpStatusCode.Unauthorized;
        handler.Body = "";
        Assert.Contains("HTTP 401", (await client.ProbeAsync(Settings(), "tok", null, CancellationToken.None)).Message);

        Assert.False((await client.ProbeAsync(Settings(), "", null, CancellationToken.None)).Ok);
        Assert.False((await client.ProbeAsync(Settings(), "a\nb", null, CancellationToken.None)).Ok);
        await Assert.ThrowsAsync<CompanySsoException>(() => client.ValidateAsync(Settings(), "", null, CancellationToken.None));
    }

    [Fact]
    public void Return_url_is_appended_or_substituted()
    {
        const string back = "https://bi.company.com/api/auth/sso/callback";
        Assert.Equal("https://sso/login?returnUrl=https%3A%2F%2Fbi.company.com%2Fapi%2Fauth%2Fsso%2Fcallback",
            CompanySsoUrls.WithReturnUrl("https://sso/login", "returnUrl", back));
        Assert.Equal("https://sso/login?app=bi&service=https%3A%2F%2Fbi.company.com%2Fapi%2Fauth%2Fsso%2Fcallback#x",
            CompanySsoUrls.WithReturnUrl("https://sso/login?app=bi#x", "service", back));
        Assert.Equal("https://sso/login/https%3A%2F%2Fbi.company.com%2Fapi%2Fauth%2Fsso%2Fcallback",
            CompanySsoUrls.WithReturnUrl("https://sso/login/{returnUrl}", "returnUrl", back));
        Assert.Equal("https://sso/login", CompanySsoUrls.WithReturnUrl("https://sso/login", "", back));
        Assert.Equal("https://sso/logout", CompanySsoUrls.WithReturnUrl("https://sso/logout", "returnUrl", back, appendWhenNoPlaceholder: false));
    }

    [Fact]
    public async Task Login_settings_migrate_and_require_configured_method()
    {
        // 舊版：沒有 Login，有啟用 Entra ID → 當作 Entra ID，帳號密碼照舊可用
        var legacy = new AppSettings { EntraId = new EntraIdSettings { Enabled = true } };
        var eff = LoginSettings.Effective(legacy);
        Assert.Equal(LoginMethod.EntraId, eff.Method);
        Assert.True(eff.MembersMayUsePassword);
        Assert.Equal(LoginMethod.Local, LoginSettings.Effective(new AppSettings()).Method);

        var store = new SettingsServiceTests.MemoryStore();
        var service = new SettingsService(store);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateLoginAsync(new LoginSettings { Method = LoginMethod.CompanySso }, CancellationToken.None));

        await service.UpdateCompanySsoAsync(Settings(), CancellationToken.None);
        await service.UpdateLoginAsync(new LoginSettings { Method = LoginMethod.CompanySso, AutoRedirect = true }, CancellationToken.None);
        Assert.Equal(LoginMethod.CompanySso, store.Value.Login!.Method);
        Assert.False(store.Value.Login.MembersMayUsePassword);
        Assert.False(store.Value.EntraId.Enabled);

        // 改回本機登入：自動轉址沒有意義，關掉
        await service.UpdateLoginAsync(new LoginSettings { Method = LoginMethod.Local, AutoRedirect = true }, CancellationToken.None);
        Assert.False(store.Value.Login!.AutoRedirect);
    }

    [Fact]
    public async Task Secret_headers_are_masked_and_kept()
    {
        var store = new SettingsServiceTests.MemoryStore();
        var service = new SettingsService(store);
        var s = Settings();
        s.ValidateHeaders = [new SecretPair { Name = "X-Api-Key", Value = "s3cret", Secret = true }, new SecretPair { Name = "X-App", Value = "bi" }];
        var saved = await service.UpdateCompanySsoAsync(s, CancellationToken.None);
        Assert.Equal(SettingsService.Mask, saved.ValidateHeaders[0].Value);
        Assert.Equal("bi", saved.ValidateHeaders[1].Value);
        Assert.Equal(SettingsService.Mask, (await service.GetMaskedAsync(CancellationToken.None)).CompanySso.ValidateHeaders[0].Value);

        // 前端送回遮罩 → 沿用原值
        saved.ButtonText = "  ";
        await service.UpdateCompanySsoAsync(saved, CancellationToken.None);
        Assert.Equal("s3cret", store.Value.CompanySso.ValidateHeaders[0].Value);
        Assert.Equal("使用公司帳號登入", store.Value.CompanySso.ButtonText);

        var invalid = Settings();
        invalid.LoginUrl = "";
        var e = await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateCompanySsoAsync(invalid, CancellationToken.None));
        Assert.Contains("公司登入頁", e.Message);
    }

    private sealed class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class JsonHandler(string body) : HttpMessageHandler
    {
        public string Body { get; set; } = body;
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUri = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") });
        }
    }
}
