using System.Text.Json.Nodes;
using FusionBI.Domain.Uploads;

namespace FusionBI.Application.Uploads;

/// <summary>
/// 目前是誰在操作。API 請求一定有登入的使用者；沒有使用者（例如單元測試、背景工作）時視為系統，不做資料集權限限制。
/// </summary>
public interface IUserContext
{
    string? UserId { get; }
    string? DisplayName { get; }
    bool IsAdmin { get; }

    /// <summary>看得到全部工具（系統管理員、工具管理員）；其他人依角色限制</summary>
    bool SeesAllTools => IsAdmin;

    /// <summary>報表管理員：可以在 Copilot 切換系統管理員允許的模型</summary>
    bool IsReportAdmin => false;

    /// <summary>這次請求在 Copilot 選的模型（LlmModels.Id）；沒選 = 預設模型</summary>
    string? RequestedModel => null;
}

/// <summary>上傳資料集的存放：說明存在後台資料庫，資料存成壓縮檔。</summary>
public interface IUploadStore
{
    Task<IReadOnlyList<UploadedDataset>> ListAsync(CancellationToken ct);
    Task<UploadedDataset?> GetAsync(string id, CancellationToken ct);
    Task SaveAsync(UploadedDataset dataset, CancellationToken ct);
    Task DeleteAsync(string id, CancellationToken ct);

    Task<List<JsonObject>> ReadRowsAsync(string id, CancellationToken ct);
    Task WriteRowsAsync(string id, IReadOnlyList<JsonObject> rows, CancellationToken ct);

    /// <summary>預覽時先暫存上傳的檔案（確定匯入時再讀），回傳代號。</summary>
    Task<string> SaveTempAsync(byte[] bytes, string fileName, CancellationToken ct);
    Task<(byte[] Bytes, string FileName)?> ReadTempAsync(string token, CancellationToken ct);
    Task DeleteTempAsync(string token, CancellationToken ct);
}

public sealed class UploadAccessException(string message) : Exception(message);

/// <summary>上傳的內容不符規則（太大、超過配額、沒有欄位…），訊息直接給使用者看。</summary>
public sealed class UploadRuleException(string message) : Exception(message);

/// <summary>個人資料庫連線的密碼：加密存放，和資料集說明分開（說明會傳到前端，密碼永遠不會）。</summary>
public interface IUploadSecretStore
{
    Task<string?> GetAsync(string datasetId, CancellationToken ct);
    /// <summary>null = 刪除。</summary>
    Task SaveAsync(string datasetId, string? secret, CancellationToken ct);
}

/// <summary>執行個人資料庫連線（沿用公司資料庫連線的驅動、唯讀檢查與列數上限）。</summary>
public interface IPersonalDatabaseClient
{
    Task<IReadOnlyList<FusionBI.Application.Abstractions.DatabaseObject>> ListObjectsAsync(FusionBI.Domain.Sources.DatabaseSourceSettings settings, CancellationToken ct);
    Task<FusionBI.Application.Abstractions.DatabasePreview> PreviewAsync(FusionBI.Domain.Sources.DatabaseSourceSettings settings, int maxRows, CancellationToken ct);
    Task<IReadOnlyList<JsonObject>> FetchAsync(FusionBI.Domain.Sources.DatabaseSourceSettings settings, CancellationToken ct);
}
