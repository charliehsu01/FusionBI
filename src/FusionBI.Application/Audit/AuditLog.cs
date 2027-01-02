namespace FusionBI.Application.Audit;

/// <summary>
/// 平台上的一筆事件：誰、什麼時間、對什麼、做了什麼。
/// 只記 id 與名稱，不記資料內容、密碼或 token。
/// </summary>
/// <param name="Category">登入、報表、分享、發佈、資料、AI、使用者、權限、設定、轉移</param>
/// <param name="Action">例如「開啟報表」「修改分享」「發佈快照」</param>
/// <param name="TargetType">report、upload、source、user、migration…</param>
/// <param name="Model">AI 事件用的模型</param>
/// <param name="Detail">補充說明（例如設定的哪一塊、登入失敗的原因）</param>
public sealed record AuditEvent(
    DateTimeOffset At,
    string Category,
    string Action,
    string? TargetType = null,
    string? TargetId = null,
    string? UserId = null,
    string? UserName = null,
    string? Model = null,
    string? Detail = null);

public interface IAuditLog
{
    /// <summary>記一筆事件（先放進佇列，背景批次寫入，不會拖慢請求）。</summary>
    void Record(AuditEvent e);

    /// <summary>讀取這段期間（含頭尾，本地日期）的事件，包含還沒寫入的。</summary>
    Task<IReadOnlyList<AuditEvent>> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct);
}

/// <summary>事件紀錄保留的天數：過期的每天自動刪除。</summary>
public static class AuditRetention
{
    public const int Days = 180;
}

/// <summary>
/// 一個請求的事件補充資訊：請求一開始建立，處理過程中可以填上實際用的 AI 模型、新建立的目標 id，
/// 請求結束時由中介層一起記下來。
/// </summary>
public sealed class AuditScope
{
    private static readonly AsyncLocal<AuditScope?> CurrentScope = new();

    /// <summary>目前請求的補充資訊；不在請求裡（背景工作）是 null。</summary>
    public static AuditScope? Current
    {
        get => CurrentScope.Value;
        set => CurrentScope.Value = value;
    }

    /// <summary>實際用的 AI 模型（由 AI 用戶端建立時填上）。</summary>
    public string? Model { get; set; }
    /// <summary>請求建立的新目標（例如新上傳的資料集 id）。</summary>
    public string? TargetId { get; set; }
    /// <summary>覆蓋預設的動作名稱（例如 PUT 報表其實是「建立報表」）。</summary>
    public string? Action { get; set; }
    /// <summary>補充說明。</summary>
    public string? Detail { get; set; }
    /// <summary>這個請求已經自己記過（例如登入），中介層不用再記。</summary>
    public bool Handled { get; set; }
}
