using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FusionBI.Domain.Users;

namespace FusionBI.Application.Users;

public interface IUserStore
{
    Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct);
    Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct);
}

/// <summary>回給前端的使用者資訊（不含密碼雜湊）。</summary>
public sealed record UserInfo(string Id, string Username, string DisplayName, UserRole Role, bool Disabled, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt, bool MustChangePassword, string? ExternalProvider, string? Email, bool HasPassword = true)
{
    public static UserInfo From(AppUser u) => new(u.Id, u.Username, u.DisplayName, u.Role, u.Disabled, u.CreatedAt, u.LastLoginAt, u.MustChangePassword, u.ExternalProvider, u.Email, !string.IsNullOrEmpty(u.PasswordHash));
}

/// <summary>預設管理員帳密（啟動時決定，可用 FUSIONBI_ADMIN_USERNAME / FUSIONBI_ADMIN_PASSWORD 覆寫）。</summary>
public sealed record DefaultAdmin(string Username, string Password);

/// <summary>外部登入（Entra ID 等）驗證過的身分。</summary>
public sealed record ExternalIdentity(string Provider, string ExternalId, string Username, string? Email, string DisplayName);

public sealed record LoginRequest(string Username, string Password);
public sealed record SetupRequest(string Username, string DisplayName, string Password);
public sealed record CreateUserRequest(string Username, string DisplayName, string Password, UserRole Role);
public sealed record UpdateUserRequest(string? DisplayName, UserRole? Role, bool? Disabled, string? NewPassword);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>帳號規則錯誤（顯示給使用者）。</summary>
public sealed class UserRuleException(string message) : Exception(message);

/// <summary>PBKDF2-SHA256（.NET 內建，不需要額外套件）。格式：v1.{iterations}.{salt}.{hash}</summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"v1.{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('.');
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// 帳號管理與登入驗證。規則：
/// 第一次啟動沒有任何帳號時，由第一位使用者建立管理員；系統至少要保留一位啟用中的管理員；
/// 連續登入失敗 5 次鎖定 5 分鐘。
/// </summary>
public sealed partial class UserService(IUserStore store, TimeProvider clock)
{
    public const int MinPasswordLength = 8;
    /// <summary>
    /// 系統管理員也可以用單一登入，但至少要保留一位「有本機密碼、啟用中」的管理員：
    /// 單一登入設定錯了或外部服務壞掉時，還能從 /admin-login 用帳號密碼進來修正。
    /// </summary>
    public const string LastPasswordAdmin = "至少要保留一位可以用帳號密碼登入的系統管理員，單一登入出問題時才進得來。請先替其他管理員設定密碼。";
    private static bool IsPasswordAdmin(AppUser u) => u.Role == UserRole.Admin && !u.Disabled && !string.IsNullOrEmpty(u.PasswordHash);
    /// <summary>本機建立的系統管理員帳號不會自動和單一登入綁定（避免外部帳號名稱剛好相同就拿到管理員權限）。</summary>
    public const string LocalAdminNotLinked = "這是本機建立的系統管理員帳號，請用帳號密碼登入（為了安全，不會自動和單一登入的帳號綁定）。";
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Until)> _failures = new(StringComparer.OrdinalIgnoreCase);

    // 避免帳號不存在時回應較快而被拿來猜帳號
    private static readonly string DummyHash = PasswordHasher.Hash(Guid.NewGuid().ToString());

    [GeneratedRegex(@"^[A-Za-z0-9._@\-]{3,64}$")]
    private static partial Regex UsernamePattern();

    private (string Hash, bool Valid)? _demoCheck;

    /// <summary>
    /// Demo 模式登入頁用：預設管理員帳號仍存在、啟用中、而且密碼還是預設值時回傳帳密，否則回傳 null
    /// （密碼改過就不顯示，避免顯示錯的帳密）。結果依密碼雜湊快取，不會每次都做 PBKDF2。
    /// </summary>
    public async Task<DefaultAdmin?> DemoAccountAsync(DefaultAdmin admin, CancellationToken ct)
    {
        var user = (await store.ListAsync(ct)).FirstOrDefault(u => string.Equals(u.Username, admin.Username, StringComparison.OrdinalIgnoreCase));
        if (user is null || user.Disabled || user.Role != UserRole.Admin) return null;
        var cached = _demoCheck;
        if (cached is null || cached.Value.Hash != user.PasswordHash)
        {
            cached = (user.PasswordHash, PasswordHasher.Verify(admin.Password, user.PasswordHash));
            _demoCheck = cached;
        }
        return cached.Value.Valid ? admin with { Username = user.Username } : null;
    }

    public async Task<bool> NeedsSetupAsync(CancellationToken ct) => (await store.ListAsync(ct)).Count == 0;

    public async Task<IReadOnlyList<UserInfo>> ListAsync(CancellationToken ct) =>
        (await store.ListAsync(ct)).OrderBy(u => u.Role).ThenBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(UserInfo.From).ToList();

    public async Task<AppUser?> FindAsync(string id, CancellationToken ct) =>
        (await store.ListAsync(ct)).FirstOrDefault(u => u.Id == id);

    /// <summary>
    /// 驗證帳密；成功回傳使用者，失敗回傳 null 與原因。
    /// openLogin = true 時，不存在的帳號會自動建立成一般員工（密碼就是這次輸入的密碼）。
    /// </summary>
    public async Task<(AppUser? User, string? Error)> LoginAsync(LoginRequest req, CancellationToken ct, bool openLogin = false)
    {
        var name = (req.Username ?? "").Trim();
        var now = clock.GetUtcNow();
        if (_failures.TryGetValue(name, out var f) && f.Count >= MaxFailures && f.Until > now)
            return (null, $"登入失敗次數過多，請在 {Math.Ceiling((f.Until - now).TotalMinutes)} 分鐘後再試。");

        await _gate.WaitAsync(ct);
        try
        {
            var users = (await store.ListAsync(ct)).ToList();
            var user = users.FirstOrDefault(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase));

            if (user is null && openLogin)
            {
                // 開放登入：第一次用這個帳號登入，直接建立一般員工帳號
                AppUser created;
                try
                {
                    created = NewUser(users, name, name, req.Password ?? "", UserRole.Member);
                }
                catch (UserRuleException e)
                {
                    return (null, e.Message);
                }
                created.LastLoginAt = now;
                users.Add(created);
                await store.SaveAllAsync(users, ct);
                return (created, null);
            }

            var ok = PasswordHasher.Verify(req.Password ?? "", user?.PasswordHash ?? DummyHash) && user is not null;

            if (!ok)
            {
                _failures.AddOrUpdate(name, _ => (1, now + LockoutDuration), (_, old) => (old.Until > now ? old.Count + 1 : 1, now + LockoutDuration));
                return (null, "帳號或密碼不正確。");
            }
            if (user!.Disabled) return (null, "這個帳號已被停用，請聯絡系統管理員。");

            _failures.TryRemove(name, out _);
            user.LastLoginAt = now;
            await store.SaveAllAsync(users, ct);
            return (user, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 啟動時呼叫：還沒有任何帳號時建立預設管理員（第一次登入必須修改密碼）。
    /// 回傳是否有建立。
    /// </summary>
    public async Task<bool> EnsureDefaultAdminAsync(string username, string password, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var users = (await store.ListAsync(ct)).ToList();
            if (users.Count > 0) return false;
            var admin = NewUser(users, username, "系統管理員", password, UserRole.Admin);
            admin.MustChangePassword = true;
            users.Add(admin);
            await store.SaveAllAsync(users, ct);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 外部登入（Entra ID），只開放給一般員工；**系統管理員一律用帳號密碼登入**。依序對應：
    /// 1. 已經綁定這個外部帳號的使用者；
    /// 2. 管理員事先建立、帳號名稱等於登入者 email / UPN 的一般員工帳號（第一次登入時自動綁定）；
    /// 3. 允許自動建立時，建立「一般員工」帳號（沒有本機密碼，只能用 Entra ID 登入）。
    /// 已經綁定的帳號被設成系統管理員後，也可以繼續用單一登入；但本機建立的管理員帳號不會被自動綁定。
    /// </summary>
    public async Task<(AppUser? User, string? Error)> ExternalLoginAsync(ExternalIdentity id, bool autoCreate, string allowedDomains, CancellationToken ct)
    {
        var domains = allowedDomains.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mail = id.Email ?? id.Username;
        if (domains.Length > 0 && !domains.Any(d => mail.EndsWith("@" + d.TrimStart('@'), StringComparison.OrdinalIgnoreCase)))
            return (null, $"「{mail}」不在允許登入的網域內，請聯絡系統管理員。");

        await _gate.WaitAsync(ct);
        try
        {
            var users = (await store.ListAsync(ct)).ToList();
            var user = users.FirstOrDefault(u => u.ExternalProvider == id.Provider && u.ExternalId == id.ExternalId);

            if (user is null)
            {
                var name = id.Username.Trim();
                user = users.FirstOrDefault(u => u.ExternalId is null && string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase));
                if (user is { Role: UserRole.Admin })
                    return (null, LocalAdminNotLinked);
                if (user is not null)
                {
                    user.ExternalProvider = id.Provider;
                    user.ExternalId = id.ExternalId;
                }
            }

            if (user is null)
            {
                if (!autoCreate)
                    return (null, $"帳號「{id.Username}」尚未開通，請聯絡系統管理員在「設定 → 使用者」建立這個帳號。");
                var username = id.Username.Trim();
                if (!UsernamePattern().IsMatch(username) || users.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
                    username = $"{id.Provider}-{Guid.NewGuid():n}"[..24];
                user = new AppUser
                {
                    Username = username,
                    DisplayName = id.DisplayName,
                    Role = UserRole.Member,
                    PasswordHash = "", // 沒有本機密碼：只能用外部登入
                    ExternalProvider = id.Provider,
                    ExternalId = id.ExternalId,
                    CreatedAt = clock.GetUtcNow(),
                };
                users.Add(user);
            }

            if (user.Disabled) return (null, "這個帳號已被停用，請聯絡系統管理員。");
            // 改用單一登入的一般員工：管理員當初給的初始密碼用不到了，直接作廢，也就不用「待改密碼」。
            // 系統管理員保留密碼（單一登入壞掉時要能從 /admin-login 進來），用帳號密碼登入時才要改。
            if (user.MustChangePassword && user.Role != UserRole.Admin)
            {
                user.PasswordHash = "";
                user.MustChangePassword = false;
            }
            user.Email = id.Email ?? user.Email;
            if (string.IsNullOrWhiteSpace(user.DisplayName) || user.DisplayName == user.Username) user.DisplayName = id.DisplayName;
            user.LastLoginAt = clock.GetUtcNow();
            await store.SaveAllAsync(users, ct);
            return (user, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>第一次啟動：建立第一位管理員（只有在沒有任何帳號時允許）。</summary>
    public Task<AppUser> SetupAsync(SetupRequest req, CancellationToken ct) => MutateAsync(users =>
    {
        if (users.Count > 0) throw new UserRuleException("系統已經有管理員，請直接登入。");
        var u = NewUser(users, req.Username, req.DisplayName, req.Password, UserRole.Admin);
        users.Add(u);
        return u;
    }, ct);

    public Task<AppUser> CreateAsync(CreateUserRequest req, CancellationToken ct) => MutateAsync(users =>
    {
        var u = NewUser(users, req.Username, req.DisplayName, req.Password, req.Role);
        u.MustChangePassword = true; // 管理員給的初始密碼，員工第一次登入要改成自己的
        users.Add(u);
        return u;
    }, ct);

    /// <summary>
    /// 匯入名單時一次建立多個一般員工帳號：產生初始密碼（第一次登入要改）。帳號格式不對或已存在的略過並回傳原因。
    /// </summary>
    public async Task<(IReadOnlyList<(AppUser User, string Password)> Created, IReadOnlyList<string> Errors)> CreateManyAsync(
        IEnumerable<(string Username, string DisplayName)> people, CancellationToken ct)
    {
        var created = new List<(AppUser, string)>();
        var errors = new List<string>();
        await MutateAsync(users =>
        {
            foreach (var (username, displayName) in people)
            {
                var name = (username ?? "").Trim();
                if (!UsernamePattern().IsMatch(name)) { errors.Add($"「{name}」不是有效的帳號（3–64 個英文字母、數字或 . _ @ -），沒有建立。"); continue; }
                if (users.Any(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase))) continue;
                var password = InitialPassword();
                var u = NewUser(users, name, displayName, password, UserRole.Member);
                u.MustChangePassword = true;
                if (name.Contains('@')) u.Email = name;
                users.Add(u);
                created.Add((u, password));
            }
            return users.FirstOrDefault()!;
        }, ct);
        return (created, errors);
    }

    private static string InitialPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return string.Create(14, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)];
        });
    }

    public Task<AppUser> UpdateAsync(string id, UpdateUserRequest req, string actingUserId, CancellationToken ct) => MutateAsync(users =>
    {
        var u = users.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("找不到這個使用者。");
        var demote = req.Role is { } newRole && newRole != UserRole.Admin && u.Role == UserRole.Admin;
        var disable = req.Disabled is true && !u.Disabled;

        if ((demote || disable) && u.Role == UserRole.Admin && users.Count(x => x.Role == UserRole.Admin && !x.Disabled) <= 1)
            throw new UserRuleException("系統至少需要一位啟用中的管理員，請先把其他人設為管理員。");
        if (id == actingUserId && (demote || disable))
            throw new UserRuleException("不能停用自己或移除自己的管理員權限，請由其他管理員操作。");
        if ((demote || disable) && IsPasswordAdmin(u) && !users.Any(x => x.Id != u.Id && IsPasswordAdmin(x)))
            throw new UserRuleException(LastPasswordAdmin);

        if (req.DisplayName is not null) u.DisplayName = req.DisplayName.Trim();
        if (req.Role is { } role && role != u.Role) { u.Role = role; u.SecurityStamp = NewStamp(); }
        if (req.Disabled is { } d && d != u.Disabled) { u.Disabled = d; u.SecurityStamp = NewStamp(); }
        if (!string.IsNullOrEmpty(req.NewPassword))
        {
            CheckPassword(req.NewPassword);
            u.PasswordHash = PasswordHasher.Hash(req.NewPassword);
            u.SecurityStamp = NewStamp();
            u.MustChangePassword = id != actingUserId;
        }
        return u;
    }, ct);

    public Task<AppUser> DeleteAsync(string id, string actingUserId, CancellationToken ct) => MutateAsync(users =>
    {
        var u = users.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("找不到這個使用者。");
        if (id == actingUserId) throw new UserRuleException("不能刪除自己的帳號。");
        if (u.Role == UserRole.Admin && !users.Any(x => x.Role == UserRole.Admin && !x.Disabled && x.Id != id))
            throw new UserRuleException("系統至少需要一位啟用中的管理員。");
        if (IsPasswordAdmin(u) && !users.Any(x => x.Id != u.Id && IsPasswordAdmin(x)))
            throw new UserRuleException(LastPasswordAdmin);
        users.Remove(u);
        return u;
    }, ct);

    public Task<AppUser> ChangePasswordAsync(string id, ChangePasswordRequest req, CancellationToken ct) => MutateAsync(users =>
    {
        var u = users.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("找不到這個使用者。");
        if (!PasswordHasher.Verify(req.CurrentPassword ?? "", u.PasswordHash)) throw new UserRuleException("目前的密碼不正確。");
        CheckPassword(req.NewPassword);
        if (req.NewPassword == req.CurrentPassword) throw new UserRuleException("新密碼不能和目前的密碼相同。");
        u.MustChangePassword = false;
        u.PasswordHash = PasswordHasher.Hash(req.NewPassword);
        u.SecurityStamp = NewStamp();
        return u;
    }, ct);

    private async Task<AppUser> MutateAsync(Func<List<AppUser>, AppUser> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var users = (await store.ListAsync(ct)).ToList();
            var result = change(users);
            await store.SaveAllAsync(users, ct);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private AppUser NewUser(List<AppUser> users, string username, string displayName, string password, UserRole role)
    {
        var name = (username ?? "").Trim();
        if (!UsernamePattern().IsMatch(name))
            throw new UserRuleException("帳號需為 3–64 個英文字母、數字或 . _ @ - 符號。");
        if (users.Any(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase)))
            throw new UserRuleException($"帳號「{name}」已經存在。");
        CheckPassword(password);
        return new AppUser
        {
            Username = name,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            Role = role,
            PasswordHash = PasswordHasher.Hash(password),
            CreatedAt = clock.GetUtcNow(),
        };
    }

    private static void CheckPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            throw new UserRuleException($"密碼至少需要 {MinPasswordLength} 個字元。");
    }

    private static string NewStamp() => Guid.NewGuid().ToString("n");
}
