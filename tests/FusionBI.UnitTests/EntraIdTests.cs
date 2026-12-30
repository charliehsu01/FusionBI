using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Users;
using FusionBI.Domain.Users;
using FusionBI.Infrastructure.Auth;

namespace FusionBI.UnitTests;

public class EntraIdTests
{
    private const string Issuer = "https://login.example/tid-1/v2.0";
    private const string ClientId = "client-123";

    private static (RSA Key, JsonObject Jwk) NewKey(string kid)
    {
        var rsa = RSA.Create(2048);
        var p = rsa.ExportParameters(false);
        var jwk = new JsonObject
        {
            ["kty"] = "RSA", ["kid"] = kid,
            ["n"] = EntraIdClient.Base64Url(p.Modulus!), ["e"] = EntraIdClient.Base64Url(p.Exponent!),
        };
        return (rsa, jwk);
    }

    private static string Token(RSA key, string kid, JsonObject claims)
    {
        var header = new JsonObject { ["alg"] = "RS256", ["kid"] = kid, ["typ"] = "JWT" };
        var h = EntraIdClient.Base64Url(Encoding.UTF8.GetBytes(header.ToJsonString()));
        var c = EntraIdClient.Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString()));
        var sig = key.SignData(Encoding.ASCII.GetBytes(h + "." + c), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{h}.{c}.{EntraIdClient.Base64Url(sig)}";
    }

    private static JsonObject Claims(DateTimeOffset now, string nonce = "n-1") => new()
    {
        ["iss"] = Issuer, ["aud"] = ClientId, ["tid"] = "tid-1", ["oid"] = "oid-9",
        ["preferred_username"] = "amy@contoso.com", ["name"] = "陳小美", ["nonce"] = nonce,
        ["exp"] = now.AddMinutes(30).ToUnixTimeSeconds(), ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(),
    };

    [Fact]
    public void Valid_token_returns_identity()
    {
        var now = DateTimeOffset.UtcNow;
        var (key, jwk) = NewKey("k1");
        var id = EntraIdClient.ValidateIdToken(Token(key, "k1", Claims(now)), [jwk], Issuer, ClientId, "n-1", now);
        Assert.Equal("oid-9", id.ObjectId);
        Assert.Equal("tid-1", id.TenantId);
        Assert.Equal("amy@contoso.com", id.Username);
        Assert.Equal("amy@contoso.com", id.Email);
        Assert.Equal("陳小美", id.DisplayName);
    }

    [Fact]
    public void Rejects_tampered_wrong_audience_issuer_nonce_expired_and_unknown_key()
    {
        var now = DateTimeOffset.UtcNow;
        var (key, jwk) = NewKey("k1");
        var (other, _) = NewKey("k1");

        // 被別的金鑰簽（偽造）
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(other, "k1", Claims(now)), [jwk], Issuer, ClientId, "n-1", now));
        // 內容被竄改
        var good = Token(key, "k1", Claims(now)).Split('.');
        var forged = Claims(now); forged["oid"] = "attacker";
        var tampered = $"{good[0]}.{EntraIdClient.Base64Url(Encoding.UTF8.GetBytes(forged.ToJsonString()))}.{good[2]}";
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(tampered, [jwk], Issuer, ClientId, "n-1", now));
        // audience / issuer / nonce / 過期
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(key, "k1", Claims(now)), [jwk], Issuer, "other-app", "n-1", now));
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(key, "k1", Claims(now)), [jwk], "https://evil/v2.0", ClientId, "n-1", now));
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(key, "k1", Claims(now)), [jwk], Issuer, ClientId, "n-2", now));
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(key, "k1", Claims(now)), [jwk], Issuer, ClientId, "n-1", now.AddHours(2)));
        // 亂填的字串
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken("a.b.c", [jwk], Issuer, ClientId, "n-1", now));
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken("not-a-jwt", [jwk], Issuer, ClientId, "n-1", now));
        // 找不到金鑰
        Assert.ThrowsAny<EntraLoginException>(() => EntraIdClient.ValidateIdToken(Token(key, "k9", Claims(now)), [jwk], Issuer, ClientId, "n-1", now));
    }

    private sealed class MemoryUsers : IUserStore
    {
        public List<AppUser> Users { get; } = [];
        public Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AppUser>>(Application.Common.FusionJson.Deserialize<List<AppUser>>(Application.Common.FusionJson.Serialize(Users))!);
        public Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct)
        {
            Users.Clear();
            Users.AddRange(Application.Common.FusionJson.Deserialize<List<AppUser>>(Application.Common.FusionJson.Serialize(users))!);
            return Task.CompletedTask;
        }
    }

    private static ExternalIdentity Amy => new("entra", "tid-1:oid-9", "amy@contoso.com", "amy@contoso.com", "陳小美");

    [Fact]
    public async Task External_login_auto_creates_member_and_reuses_it()
    {
        var store = new MemoryUsers();
        var svc = new UserService(store, TimeProvider.System);
        var (first, _) = await svc.ExternalLoginAsync(Amy, autoCreate: true, "", default);
        Assert.Equal(UserRole.Member, first!.Role);
        Assert.Equal("entra", first.ExternalProvider);
        Assert.Equal("", first.PasswordHash); // 沒有本機密碼

        var (again, _) = await svc.ExternalLoginAsync(Amy, autoCreate: true, "", default);
        Assert.Equal(first.Id, again!.Id);
        Assert.Single(store.Users);

        // 外部帳號不能用空密碼走一般登入
        Assert.Null((await svc.LoginAsync(new LoginRequest("amy@contoso.com", ""), default)).User);
    }

    [Fact]
    public async Task Sso_users_can_be_admins_but_local_admins_are_not_auto_linked()
    {
        var store = new MemoryUsers();
        var svc = new UserService(store, TimeProvider.System);
        var admin = await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);

        // 本機建立、帳號名稱等於 email 的管理員：不會被自動綁定，要用帳號密碼登入
        await svc.CreateAsync(new CreateUserRequest("amy@contoso.com", "Amy", "temp-pass-1", UserRole.Admin), default);
        Assert.Contains("帳號密碼登入", (await svc.ExternalLoginAsync(Amy, autoCreate: true, "", default)).Error);
        Assert.Null(store.Users.Single(u => u.Username == "amy@contoso.com").ExternalId);

        // SSO 自動建立的帳號（沒有本機密碼）可以直接升為管理員，之後繼續用 SSO 登入
        var bobId = new ExternalIdentity("entra", "tid-1:oid-b", "bob@contoso.com", "bob@contoso.com", "Bob");
        var (bob, _) = await svc.ExternalLoginAsync(bobId, autoCreate: true, "", default);
        await svc.UpdateAsync(bob!.Id, new UpdateUserRequest(null, UserRole.Admin, null, null), admin.Id, default);
        var (again, error) = await svc.ExternalLoginAsync(bobId, autoCreate: true, "", default);
        Assert.Null(error);
        Assert.Equal(UserRole.Admin, again!.Role);
        // 沒有本機密碼，不能用空密碼走帳號密碼登入；畫面上也不會提供「修改密碼」
        Assert.Null((await svc.LoginAsync(new LoginRequest("bob@contoso.com", ""), default)).User);
        Assert.False(UserInfo.From(again).HasPassword);
        Assert.True(UserInfo.From(admin).HasPassword);
    }

    [Fact]
    public async Task Keeps_at_least_one_admin_who_can_sign_in_with_a_password()
    {
        var store = new MemoryUsers();
        var svc = new UserService(store, TimeProvider.System);
        var admin = await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        var bobId = new ExternalIdentity("entra", "tid-1:oid-b", "bob@contoso.com", "bob@contoso.com", "Bob");
        var (bob, _) = await svc.ExternalLoginAsync(bobId, autoCreate: true, "", default);
        await svc.UpdateAsync(bob!.Id, new UpdateUserRequest(null, UserRole.Admin, null, null), admin.Id, default);

        // bob（只有 SSO）不能把唯一有密碼的管理員降級或刪除
        await Assert.ThrowsAsync<UserRuleException>(() => svc.UpdateAsync(admin.Id, new UpdateUserRequest(null, UserRole.Member, null, null), bob.Id, default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.DeleteAsync(admin.Id, bob.Id, default));
        // bob 設了密碼之後就可以
        await svc.UpdateAsync(bob.Id, new UpdateUserRequest(null, null, null, "bob-pass-12"), admin.Id, default);
        await svc.UpdateAsync(admin.Id, new UpdateUserRequest(null, UserRole.Member, null, null), bob.Id, default);
    }

    [Fact]
    public async Task Sso_login_retires_unused_initial_password_for_members()
    {
        var store = new MemoryUsers();
        var svc = new UserService(store, TimeProvider.System);
        await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        // 管理員事先建立的員工帳號（初始密碼、待改密碼），之後改用 Entra 登入
        await svc.CreateAsync(new CreateUserRequest("amy@contoso.com", "Amy", "temp-pass-1", UserRole.Member), default);
        var (amy, _) = await svc.ExternalLoginAsync(Amy, autoCreate: true, "", default);
        Assert.False(amy!.MustChangePassword);
        Assert.False(UserInfo.From(amy).HasPassword);
        // 初始密碼已作廢
        Assert.Null((await svc.LoginAsync(new LoginRequest("amy@contoso.com", "temp-pass-1"), default)).User);
    }

    [Fact]
    public async Task External_login_links_pre_created_member_and_respects_rules()
    {
        var store = new MemoryUsers();
        var svc = new UserService(store, TimeProvider.System);
        var admin = await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        // 管理員事先用 email 建立員工帳號
        var pre = await svc.CreateAsync(new CreateUserRequest("amy@contoso.com", "Amy", "temp-pass-1", UserRole.Member), default);

        var (linked, _) = await svc.ExternalLoginAsync(Amy, autoCreate: false, "", default);
        Assert.Equal(pre.Id, linked!.Id);
        Assert.Equal("entra", linked.ExternalProvider);

        // 沒開自動建立 → 陌生人進不來；網域限制
        var stranger = new ExternalIdentity("entra", "tid-1:oid-x", "bob@contoso.com", "bob@contoso.com", "Bob");
        Assert.Contains("尚未開通", (await svc.ExternalLoginAsync(stranger, autoCreate: false, "", default)).Error);
        var outsider = new ExternalIdentity("entra", "tid-1:oid-y", "eve@gmail.com", "eve@gmail.com", "Eve");
        Assert.Contains("網域", (await svc.ExternalLoginAsync(outsider, autoCreate: true, "contoso.com", default)).Error);

        // 停用後不能登入
        await svc.UpdateAsync(pre.Id, new UpdateUserRequest(null, null, true, null), admin.Id, default);
        Assert.Contains("停用", (await svc.ExternalLoginAsync(Amy, autoCreate: true, "", default)).Error);
    }
}
