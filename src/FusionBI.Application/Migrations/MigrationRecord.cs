using System.Text.Json.Nodes;

namespace FusionBI.Application.Migrations;

public static class MigrationStatus
{
    public const string Draft = "draft";
    /// <summary>已產生報表，但還有需要確認或沒轉過來的項目。</summary>
    public const string Review = "review";
    public const string Done = "done";
}

/// <summary>一次轉移：上傳的工作簿解析出的清單，加上管理員設定的對應與轉換結果。不保存工作簿檔案本身。</summary>
public sealed class MigrationRecord
{
    public string Id { get; set; } = "";
    public string WorkbookName { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? CreatedById { get; set; }
    public string? CreatedByName { get; set; }
    public string Status { get; set; } = MigrationStatus.Draft;
    /// <summary>用內建的測試工作簿建立的練習紀錄（資料表對應到範例資料）。</summary>
    public bool IsSample { get; set; }
    /// <summary>精靈目前在第幾步（畫面用）。</summary>
    public int Step { get; set; } = 2;

    public TableauManifest Manifest { get; set; } = new();
    public List<TableMapping> Tables { get; set; } = [];
    public List<CalcMapping> Calcs { get; set; } = [];
    /// <summary>要轉移的儀表板名稱。</summary>
    public List<string> Dashboards { get; set; } = [];
    /// <summary>沒有放在任何儀表板的工作表，另外放成一頁。</summary>
    public bool IncludeLooseSheets { get; set; } = true;
    /// <summary>管理員給 AI 的補充說明（業務規則、欄位意義），AI 轉換計算欄位時參考。</summary>
    public string? AiNotes { get; set; }

    /// <summary>上傳了截圖的儀表板名稱（截圖本身另外存）。</summary>
    public List<string> Screenshots { get; set; } = [];
    /// <summary>儀表板名稱 → 產生的報表頁面 id。</summary>
    public Dictionary<string, string> PageIds { get; set; } = [];
    /// <summary>AI 依截圖調整版面前的頁面（頁面 id → 頁面 JSON），可以還原。</summary>
    public Dictionary<string, string> LayoutBackups { get; set; } = [];
    /// <summary>AI 調整版面的說明（頁面 id → 說明）。</summary>
    public Dictionary<string, string> LayoutNotes { get; set; } = [];
    /// <summary>管理員上次請 AI 調整這一頁時輸入的文字（頁面 id → 文字）。</summary>
    public Dictionary<string, string> LayoutInstructions { get; set; } = [];
    /// <summary>產生報表時的設定（對應、計算欄位、儀表板）：之後改了設定才需要重新產生。</summary>
    public string? GeneratedFingerprint { get; set; }

    /// <summary>產生報表之後，又改了資料表對應、計算欄位或儀表板（要重新產生才會反映）。</summary>
    public bool SettingsChanged => ReportId is not null && GeneratedFingerprint is not null && GeneratedFingerprint != Fingerprint();

    /// <summary>會影響產生結果的設定。</summary>
    public string Fingerprint() => System.Text.Json.JsonSerializer.Serialize(new
    {
        Tables = Tables.Select(t => new { t.Datasource, t.Table, t.Source, t.Tool, t.Args, t.DataPath, Columns = t.Columns.OrderBy(c => c.Key, StringComparer.Ordinal) }),
        Calcs = Calcs.Select(c => new { c.Datasource, c.Name, c.Status, c.Sql, c.Aggregate }),
        Dashboards,
        IncludeLooseSheets,
    });

    public string? ReportId { get; set; }
    public string? ReportTitle { get; set; }
    public DateTimeOffset? GeneratedAt { get; set; }
    public List<MigrationIssue> Issues { get; set; } = [];
}

/// <summary>Tableau 的一張資料表對應到 FusionBI 的哪個資料集。</summary>
public sealed class TableMapping
{
    public string Datasource { get; set; } = "";
    public string Table { get; set; } = "";
    /// <summary>資料來源連線 id；null = 還沒對應。</summary>
    public string? Source { get; set; }
    /// <summary>資料集（資料目錄的 fetchTool）。</summary>
    public string? Tool { get; set; }
    public JsonObject? Args { get; set; }
    public string? DataPath { get; set; }
    /// <summary>顯示用：資料集名稱。</summary>
    public string? DatasetLabel { get; set; }
    /// <summary>Tableau 的欄位（資料庫名稱）→ 資料集的欄位；空字串 = 找不到。</summary>
    public Dictionary<string, string> Columns { get; set; } = [];
    /// <summary>系統依名稱自動對應的。</summary>
    public bool Suggested { get; set; }
}

public sealed class CalcMapping
{
    public string Datasource { get; set; } = "";
    public string Name { get; set; } = "";
    public string Caption { get; set; } = "";
    public string Formula { get; set; } = "";
    public string Status { get; set; } = CalcStatus.Rule;
    public string? Sql { get; set; }
    public bool Aggregate { get; set; }
    public string? Note { get; set; }
    /// <summary>AI 轉換的結果管理員確認過。</summary>
    public bool Confirmed { get; set; }
    /// <summary>用哪個模型轉換的（AI 轉換時記下來）。</summary>
    public string? Model { get; set; }
}

/// <param name="Kind">table、calc、sheet、dashboard、action、security、object</param>
/// <param name="Severity">todo：沒轉過來要另外處理；check：轉過來了，請確認</param>
public sealed record MigrationIssue(string Kind, string Item, string Detail, string Severity = "todo");

/// <summary>轉移紀錄清單用的摘要。</summary>
public sealed record MigrationSummary(
    string Id, string WorkbookName, string FileName, string Status, int Step,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? CreatedByName,
    string? ReportId, string? ReportTitle, int Dashboards, int Worksheets, int Issues, bool IsSample = false);

/// <summary>原儀表板的截圖（縮小過的 PNG / JPEG）。</summary>
public sealed record MigrationScreenshot(string MediaType, string Base64)
{
    public byte[] Bytes() => Convert.FromBase64String(Base64);
}

public interface IMigrationStore
{
    Task<IReadOnlyList<MigrationRecord>> ListAsync(CancellationToken ct);
    Task<MigrationRecord?> GetAsync(string id, CancellationToken ct);
    Task SaveAsync(MigrationRecord record, CancellationToken ct);
    Task<bool> DeleteAsync(string id, CancellationToken ct);
    Task<MigrationScreenshot?> GetScreenshotAsync(string id, int index, CancellationToken ct);
    Task SaveScreenshotAsync(string id, int index, MigrationScreenshot image, CancellationToken ct);
    Task<bool> DeleteScreenshotAsync(string id, int index, CancellationToken ct);
}
