using System.Text.Json.Nodes;

namespace FusionBI.Domain.Uploads;

/// <summary>誰看得到上傳的資料集。</summary>
public enum UploadVisibility
{
    /// <summary>只有上傳的人（和管理員）。</summary>
    Private,
    /// <summary>上傳的人指定的使用者。</summary>
    Shared,
    /// <summary>全體使用者（只有管理員能設定）。</summary>
    Everyone,
}

/// <summary>上傳資料集的一個欄位。Type：string | number | date | boolean。</summary>
public sealed class UploadColumn
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "string";
}

/// <summary>
/// 使用者上傳的 CSV / Excel：資料本身存成壓縮 JSON 檔，這裡是說明與權限。
/// 在報表中的引用方式：dataset.source = "uploads"、dataset.tool = Id。
/// </summary>
public sealed class UploadedDataset
{
    /// <summary>穩定識別碼（報表 dataset.tool 引用它）。</summary>
    public string Id { get; set; } = "";
    /// <summary>顯示名稱，例如「業務目標 2027」。</summary>
    public string Name { get; set; } = "";
    /// <summary>加進報表時建議的資料表名稱（英數底線），例如 sales_target。</summary>
    public string TableName { get; set; } = "";
    public string? Description { get; set; }

    public string OwnerId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public UploadVisibility Visibility { get; set; } = UploadVisibility.Private;
    /// <summary>Visibility = Shared 時可以使用的使用者 id。</summary>
    public List<string> SharedWith { get; set; } = [];

    public List<UploadColumn> Columns { get; set; } = [];
    public int RowCount { get; set; }
    /// <summary>上傳的原始檔案大小總和（取代時重算、附加時累加），用來計算每人配額。</summary>
    public long SourceBytes { get; set; }
    /// <summary>最後一次上傳的檔名與工作表。</summary>
    public string FileName { get; set; } = "";
    public string? Sheet { get; set; }
    /// <summary>前幾列資料（目錄與 AI 參考用，不必讀整份檔案）。</summary>
    public List<JsonObject> SampleRows { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? UpdatedBy { get; set; }

    public bool CanView(string userId, bool isAdmin) =>
        isAdmin || OwnerId == userId || Visibility == UploadVisibility.Everyone
        || (Visibility == UploadVisibility.Shared && SharedWith.Contains(userId));

    /// <summary>改名、分享、更新資料、刪除：上傳的人或管理員。</summary>
    public bool CanEdit(string userId, bool isAdmin) => isAdmin || OwnerId == userId;
}

public static class UploadSource
{
    /// <summary>報表 dataset.source 用這個 id 引用上傳的資料集。</summary>
    public const string Id = "uploads";
    public const string Name = "自訂資料集（上傳的 CSV / Excel）";
}
