using FusionBI.Application.Users;
using FusionBI.Domain.Users;

namespace FusionBI.UnitTests;

public class UserTests
{
    private sealed class MemoryUsers : IUserStore
    {
        public List<AppUser> Users { get; } = [];
        public Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AppUser>>(Users.Select(Copy).ToList());
        public Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct)
        {
            Users.Clear();
            Users.AddRange(users.Select(Copy));
            return Task.CompletedTask;
        }
        private static AppUser Copy(AppUser u) => new()
        {
            Id = u.Id, Username = u.Username, DisplayName = u.DisplayName, Role = u.Role, PasswordHash = u.PasswordHash,
            Disabled = u.Disabled, CreatedAt = u.CreatedAt, LastLoginAt = u.LastLoginAt, SecurityStamp = u.SecurityStamp,
            MustChangePassword = u.MustChangePassword,
        };
    }

    private static (UserService Service, MemoryUsers Store) Create()
    {
        var store = new MemoryUsers();
        return (new UserService(store, TimeProvider.System), store);
    }

    [Fact]
    public void Password_hash_verifies_and_is_salted()
    {
        var a = PasswordHasher.Hash("correct horse");
        var b = PasswordHasher.Hash("correct horse");
        Assert.True(a != b);
        Assert.True(PasswordHasher.Verify("correct horse", a));
        Assert.False(PasswordHasher.Verify("wrong", a));
        Assert.False(PasswordHasher.Verify("x", "not-a-hash"));
        Assert.False(a.Contains("correct horse"));
    }

    [Fact]
    public async Task First_user_becomes_admin_and_setup_is_one_time()
    {
        var (svc, store) = Create();
        Assert.True(await svc.NeedsSetupAsync(default));
        var admin = await svc.SetupAsync(new SetupRequest("admin", "系統管理員", "password123"), default);
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.False(await svc.NeedsSetupAsync(default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.SetupAsync(new SetupRequest("evil", "", "password123"), default));
        Assert.Single(store.Users);
    }

    [Fact]
    public async Task Login_checks_password_disabled_and_lockout()
    {
        var (svc, _) = Create();
        await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        var amy = await svc.CreateAsync(new CreateUserRequest("amy", "Amy", "amy-pass-1", UserRole.Member), default);

        Assert.NotNull((await svc.LoginAsync(new LoginRequest("AMY", "amy-pass-1"), default)).User);
        Assert.Null((await svc.LoginAsync(new LoginRequest("amy", "nope"), default)).User);
        Assert.Null((await svc.LoginAsync(new LoginRequest("ghost", "whatever1"), default)).User);

        var adminId = (await svc.ListAsync(default)).First(u => u.Role == UserRole.Admin).Id;
        await svc.UpdateAsync(amy.Id, new UpdateUserRequest(null, null, true, null), adminId, default);
        Assert.Contains("停用", (await svc.LoginAsync(new LoginRequest("amy", "amy-pass-1"), default)).Error);

        for (var i = 0; i < 5; i++) await svc.LoginAsync(new LoginRequest("admin", "bad-password"), default);
        var locked = await svc.LoginAsync(new LoginRequest("admin", "password123"), default);
        Assert.Null(locked.User);
        Assert.Contains("次數過多", locked.Error);
    }

    [Fact]
    public async Task Last_admin_cannot_be_demoted_disabled_or_deleted()
    {
        var (svc, _) = Create();
        var admin = await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        var bob = await svc.CreateAsync(new CreateUserRequest("bob", "", "bob-pass-1", UserRole.Member), default);

        await Assert.ThrowsAsync<UserRuleException>(() => svc.UpdateAsync(admin.Id, new UpdateUserRequest(null, UserRole.Member, null, null), bob.Id, default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.DeleteAsync(admin.Id, bob.Id, default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.DeleteAsync(admin.Id, admin.Id, default));

        // 有第二位管理員後就可以調整
        await svc.UpdateAsync(bob.Id, new UpdateUserRequest(null, UserRole.Admin, null, null), admin.Id, default);
        await svc.UpdateAsync(admin.Id, new UpdateUserRequest(null, UserRole.Member, null, null), bob.Id, default);
        Assert.Equal(UserRole.Member, (await svc.FindAsync(admin.Id, default))!.Role);
    }

    [Fact]
    public async Task Role_or_password_change_rotates_security_stamp()
    {
        var (svc, _) = Create();
        var admin = await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        var amy = await svc.CreateAsync(new CreateUserRequest("amy", "", "amy-pass-1", UserRole.Member), default);
        var before = amy.SecurityStamp;
        var after = await svc.UpdateAsync(amy.Id, new UpdateUserRequest(null, UserRole.Admin, null, null), admin.Id, default);
        Assert.True(before != after.SecurityStamp);

        await Assert.ThrowsAsync<UserRuleException>(() => svc.ChangePasswordAsync(amy.Id, new ChangePasswordRequest("wrong", "new-pass-123"), default));
        await svc.ChangePasswordAsync(amy.Id, new ChangePasswordRequest("amy-pass-1", "new-pass-123"), default);
        Assert.NotNull((await svc.LoginAsync(new LoginRequest("amy", "new-pass-123"), default)).User);
    }

    [Fact]
    public async Task Default_admin_is_created_once_and_must_change_password()
    {
        var (svc, store) = Create();
        Assert.True(await svc.EnsureDefaultAdminAsync("admin", "FusionBI@admin", default));
        Assert.False(await svc.EnsureDefaultAdminAsync("admin", "FusionBI@admin", default));
        var admin = Assert.Single(store.Users);
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.True(admin.MustChangePassword);

        var login = await svc.LoginAsync(new LoginRequest("admin", "FusionBI@admin"), default);
        Assert.True(login.User!.MustChangePassword);
        await Assert.ThrowsAsync<UserRuleException>(() => svc.ChangePasswordAsync(admin.Id, new ChangePasswordRequest("FusionBI@admin", "FusionBI@admin"), default));
        await svc.ChangePasswordAsync(admin.Id, new ChangePasswordRequest("FusionBI@admin", "my-new-pass-1"), default);
        Assert.False((await svc.FindAsync(admin.Id, default))!.MustChangePassword);

        // 管理員建立的員工帳號也要先改密碼
        var amy = await svc.CreateAsync(new CreateUserRequest("amy", "", "amy-pass-1", UserRole.Member), default);
        Assert.True(amy.MustChangePassword);
    }

    [Fact]
    public async Task Open_login_creates_member_on_first_login_but_checks_existing_passwords()
    {
        var (svc, store) = Create();
        await svc.EnsureDefaultAdminAsync("admin", "FusionBI@admin", default);

        // 關閉時：不存在的帳號無法登入
        Assert.Null((await svc.LoginAsync(new LoginRequest("bob", "bob-pass-1"), default, openLogin: false)).User);

        // 開放時：第一次登入自動建立一般員工
        var first = await svc.LoginAsync(new LoginRequest("bob", "bob-pass-1"), default, openLogin: true);
        Assert.Equal(UserRole.Member, first.User!.Role);
        Assert.False(first.User.MustChangePassword);
        Assert.Equal(2, store.Users.Count);

        // 之後要用同一組密碼；管理員帳號也不能被亂猜的密碼登入
        Assert.Null((await svc.LoginAsync(new LoginRequest("bob", "other-pass"), default, openLogin: true)).User);
        Assert.Null((await svc.LoginAsync(new LoginRequest("admin", "whatever1"), default, openLogin: true)).User);
        Assert.NotNull((await svc.LoginAsync(new LoginRequest("BOB", "bob-pass-1"), default, openLogin: true)).User);

        // 不合規則的帳號 / 太短的密碼仍會被擋
        Assert.Contains("密碼", (await svc.LoginAsync(new LoginRequest("carol", "123"), default, openLogin: true)).Error);
    }

    [Fact]
    public async Task Rejects_bad_usernames_duplicates_and_short_passwords()
    {
        var (svc, _) = Create();
        await svc.SetupAsync(new SetupRequest("admin", "", "password123"), default);
        await Assert.ThrowsAsync<UserRuleException>(() => svc.CreateAsync(new CreateUserRequest("a b", "", "password123", UserRole.Member), default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.CreateAsync(new CreateUserRequest("ADMIN", "", "password123", UserRole.Member), default));
        await Assert.ThrowsAsync<UserRuleException>(() => svc.CreateAsync(new CreateUserRequest("carol", "", "short", UserRole.Member), default));
    }
}
