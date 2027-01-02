namespace FusionBI.Domain.Users;

/// <summary>
/// 角色：Admin 管理資料來源連線、AI 模型與使用者；Member（一般員工）用既有連線建立與檢視報表。
/// </summary>
public enum UserRole
{
    Admin,
    Member,
    /// <summary>工具管理員：一般員工的權限，加上管理角色、把使用者加進角色、定義角色能用哪些工具；看得到全部工具，但看不到連線設定與金鑰</summary>
    ToolAdmin,
    /// <summary>報表管理員：一般員工的權限，加上可以在 Copilot 切換系統管理員允許的 AI 模型</summary>
    ReportAdmin,
}

/// <summary>系統內建帳號。密碼只存 PBKDF2 雜湊，不存明文。</summary>
public sealed class AppUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Member;
    public string PasswordHash { get; set; } = "";
    public bool Disabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoginAt { get; set; }

    /// <summary>外部登入（目前只有 "entra"）；null 表示一般帳號密碼。</summary>
    public string? ExternalProvider { get; set; }

    /// <summary>外部帳號的穩定識別碼：Entra ID 為「租用戶 id:物件 id」。</summary>
    public string? ExternalId { get; set; }

    public string? Email { get; set; }

    /// <summary>預設帳號或管理員給的初始 / 重設密碼：登入後必須先改密碼。</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>密碼或角色變更時更新，用來讓舊的登入 cookie 失效。</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("n");
}
