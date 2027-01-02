using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Users;
using FusionBI.Domain.Sources;
using FusionBI.Domain.Uploads;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Uploads;

public sealed record UploadPreviewOptions(string? Sheet = null, int HeaderRow = 1, string? Encoding = null);

/// <summary>預覽結果：前端讓使用者確認標題列、欄名、型別後再匯入。</summary>
public sealed record UploadPreview(
    string Token, string FileName, long Bytes,
    IReadOnlyList<string> Sheets, string? Sheet, string? Encoding, string? Delimiter, int HeaderRow,
    IReadOnlyList<InferredColumn> Columns, IReadOnlyList<JsonObject> Rows, int TotalRows,
    IReadOnlyList<string> Warnings, IReadOnlyList<IReadOnlyList<string?>> RawTop);

/// <summary>Mode：new（新資料集）、replace（取代既有資料）、append（附加到既有資料）。</summary>
public sealed record UploadCommit(
    string Token, string Mode = "new", string? TargetId = null,
    string? Name = null, string? TableName = null, string? Description = null,
    string? Sheet = null, int HeaderRow = 1, string? Encoding = null,
    IReadOnlyList<ColumnChoice>? Columns = null,
    UploadVisibility Visibility = UploadVisibility.Private, IReadOnlyList<string>? SharedWith = null);

public sealed record UploadUpdate(string? Name, string? TableName, string? Description, UploadVisibility? Visibility, IReadOnlyList<string>? SharedWith);

/// <summary>前端清單用：加上目前使用者能不能修改。</summary>
public sealed record UploadInfo(UploadedDataset Dataset, bool CanEdit, bool IsOwner);

public sealed record ShareTarget(string Id, string DisplayName, string Username);

public sealed record UploadQuota(long UsedBytes, long QuotaBytes, long MaxFileBytes);

/// <summary>
/// 自訂資料集：使用者上傳 CSV / Excel，預覽確認後匯入。
/// 權限：上傳的人與管理員可以修改；可以分享給指定使用者；只有管理員能設成公開資料集（所有人都能用）。
/// </summary>
public sealed partial class UploadService(
    IUploadStore store,
    ISettingsStore settingsStore,
    IUserStore userStore,
    IUserContext user,
    ILogger<UploadService> logger,
    IPersonalDatabaseClient? db = null,
    IUploadSecretStore? secrets = null,
    IOpenDataFetcher? web = null)
{
    private const int PreviewRows = 50;

    private string Me => user.UserId ?? "system";

    // ───────────── 上傳與匯入 ─────────────

    public async Task<UploadPreview> PreviewAsync(byte[] bytes, string fileName, UploadPreviewOptions options, CancellationToken ct)
    {
        await CheckFileSizeAsync(bytes.LongLength, ct);
        var token = await store.SaveTempAsync(bytes, fileName, ct);
        return await PreviewTokenAsync(token, options, ct);
    }

    /// <summary>換工作表、標題列或編碼時，用同一份暫存檔重新預覽。</summary>
    public async Task<UploadPreview> PreviewTokenAsync(string token, UploadPreviewOptions options, CancellationToken ct)
    {
        var (bytes, fileName) = await store.ReadTempAsync(token, ct) ?? throw new KeyNotFoundException("上傳的檔案已過期，請重新選擇檔案。");
        var raw = TabularFileReader.Read(bytes, fileName, options.Sheet, options.Encoding);
        var header = options.HeaderRow > 0 ? options.HeaderRow : GuessHeaderRow(raw);
        var table = UploadTable.Build(raw, header, null);
        return new UploadPreview(token, fileName, bytes.LongLength, raw.Sheets, raw.Sheet, raw.Encoding, raw.Delimiter, header,
            table.Columns, table.Rows.Take(PreviewRows).ToList(), table.Rows.Count, table.Warnings,
            raw.Rows.Take(10).ToList());
    }

    /// <summary>第一列通常就是標題；如果前面有報表標題、空白列，找第一個「大多數格子都有值」的列。</summary>
    internal static int GuessHeaderRow(RawTable raw)
    {
        var width = raw.Rows.Take(20).Select(r => r.Count(c => !string.IsNullOrWhiteSpace(c))).DefaultIfEmpty(0).Max();
        for (var i = 0; i < Math.Min(10, raw.Rows.Count); i++)
            if (raw.Rows[i].Count(c => !string.IsNullOrWhiteSpace(c)) >= Math.Max(1, width * 0.6)) return i + 1;
        return 1;
    }

    public async Task<UploadedDataset> CommitAsync(UploadCommit c, CancellationToken ct)
    {
        var (bytes, fileName) = await store.ReadTempAsync(c.Token, ct) ?? throw new KeyNotFoundException("上傳的檔案已過期，請重新選擇檔案。");
        var raw = TabularFileReader.Read(bytes, fileName, c.Sheet, c.Encoding);
        var table = UploadTable.Build(raw, c.HeaderRow, c.Columns);
        if (table.Columns.Count == 0) throw new UploadRuleException("沒有任何要匯入的欄位。");
        var settings = await settingsStore.GetAsync(ct);
        var maxRows = settings.General.MaxRowsPerDataset;

        UploadedDataset ds;
        List<JsonObject> rows;
        if (c.Mode is "replace" or "append")
        {
            ds = await RequireEditableAsync(c.TargetId ?? "", ct);
            if (ds.Database is not null) throw new UploadRuleException($"「{ds.Name}」是資料庫連線，不能用上傳的檔案取代或附加。");
            if (c.Mode == "append")
            {
                // 附加：欄位要對得上（多的欄位不匯入、少的補空白），型別沿用原本的
                var missing = table.Columns.Select(x => x.Name).Except(ds.Columns.Select(x => x.Name)).ToList();
                if (table.Columns.Count(x => ds.Columns.Any(o => o.Name == x.Name)) == 0)
                    throw new UploadRuleException($"新檔案的欄位和「{ds.Name}」完全對不上，無法附加。原本的欄位：{string.Join("、", ds.Columns.Select(x => x.Name))}。");
                var typed = UploadTable.Build(raw, c.HeaderRow, ds.Columns.Select(x => new ColumnChoice(x.Name, x.Name, x.Type)).ToList());
                rows = await store.ReadRowsAsync(ds.Id, ct);
                foreach (var r in typed.Rows)
                {
                    var o = new JsonObject();
                    foreach (var col in ds.Columns) o[col.Name] = r[col.Name]?.DeepClone();
                    rows.Add(o);
                }
                await CheckQuotaAsync(bytes.LongLength, ds.OwnerId, excludeId: null, ct);
                ds.SourceBytes += bytes.LongLength;
                if (missing.Count > 0) logger.LogInformation("附加到 {Id} 時略過欄位 {Cols}", ds.Id, string.Join(",", missing));
            }
            else
            {
                await CheckQuotaAsync(bytes.LongLength, ds.OwnerId, excludeId: ds.Id, ct);
                rows = table.Rows;
                ds.Columns = table.Columns.Select(x => new UploadColumn { Name = x.Name, Type = x.Type }).ToList();
                ds.SourceBytes = bytes.LongLength;
            }
        }
        else
        {
            await CheckQuotaAsync(bytes.LongLength, Me, excludeId: null, ct);
            rows = table.Rows;
            var existing = await store.ListAsync(ct);
            var name = string.IsNullOrWhiteSpace(c.Name) ? Path.GetFileNameWithoutExtension(fileName) : c.Name.Trim();
            ds = new UploadedDataset
            {
                Id = NewId(existing),
                Name = name,
                TableName = TableNameFor(c.TableName, name, fileName),
                Description = c.Description,
                OwnerId = Me,
                OwnerName = user.DisplayName ?? "系統",
                Columns = table.Columns.Select(x => new UploadColumn { Name = x.Name, Type = x.Type }).ToList(),
                SourceBytes = bytes.LongLength,
            };
            ApplySharing(ds, c.Visibility, c.SharedWith);
        }

        if (rows.Count > maxRows)
            throw new UploadRuleException($"資料有 {rows.Count:N0} 列，超過上限 {maxRows:N0} 列（管理員可在「設定 → 一般」調整）。");

        ds.RowCount = rows.Count;
        ds.FileName = fileName;
        ds.Sheet = raw.Sheet;
        ds.SampleRows = rows.Take(3).Select(r => (JsonObject)r.DeepClone()).ToList();
        ds.UpdatedAt = DateTimeOffset.UtcNow;
        ds.UpdatedBy = user.DisplayName;
        await store.WriteRowsAsync(ds.Id, rows, ct);
        await store.SaveAsync(ds, ct);
        await store.DeleteTempAsync(c.Token, ct);
        logger.LogInformation("{User} {Mode} 自訂資料集 {Id}（{Name}）{Rows} 列", user.DisplayName, c.Mode, ds.Id, ds.Name, rows.Count);
        return ds;
    }

    // ───────────── 管理 ─────────────

    public async Task<IReadOnlyList<UploadInfo>> ListAsync(CancellationToken ct) =>
        (await VisibleAsync(ct)).OrderByDescending(d => d.UpdatedAt)
            .Select(d => new UploadInfo(ForViewer(d), d.CanEdit(Me, IsAdminOrSystem), d.OwnerId == Me)).ToList();

    /// <summary>資料庫連線型的資料集：只有能修改的人（擁有者、管理員）看得到主機、帳號和查詢。</summary>
    private UploadedDataset ForViewer(UploadedDataset d)
    {
        if (d.Database is null || d.CanEdit(Me, IsAdminOrSystem)) return d;
        var copy = System.Text.Json.JsonSerializer.Deserialize<UploadedDataset>(System.Text.Json.JsonSerializer.Serialize(d))!;
        copy.Database = d.Database.Redacted();
        return copy;
    }

    public async Task<UploadedDataset> UpdateAsync(string id, UploadUpdate u, CancellationToken ct)
    {
        var ds = await RequireEditableAsync(id, ct);
        if (!string.IsNullOrWhiteSpace(u.Name)) ds.Name = u.Name.Trim();
        if (u.TableName is not null) ds.TableName = TableNameFor(u.TableName, ds.Name, ds.FileName);
        if (u.Description is not null) ds.Description = u.Description.Trim().Length == 0 ? null : u.Description.Trim();
        if (u.Visibility is { } v) ApplySharing(ds, v, u.SharedWith ?? ds.SharedWith);
        ds.UpdatedAt = DateTimeOffset.UtcNow;
        ds.UpdatedBy = user.DisplayName;
        await store.SaveAsync(ds, ct);
        return ds;
    }

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        var ds = await RequireEditableAsync(id, ct);
        await store.DeleteAsync(ds.Id, ct);
        if (ds.Database is not null && secrets is not null) await secrets.SaveAsync(ds.Id, null, ct);
        logger.LogInformation("{User} 刪除自訂資料集 {Id}（{Name}）", user.DisplayName, ds.Id, ds.Name);
    }

    /// <summary>報表執行時讀資料：沒有權限就丟出清楚的錯誤（顯示在那張圖上）。</summary>
    public async Task<IReadOnlyList<JsonObject>> LoadRowsAsync(string id, CancellationToken ct)
    {
        var ds = await store.GetAsync(id, ct) ?? throw new KeyNotFoundException($"找不到自訂資料集「{id}」，可能已被刪除。");
        if (!CanView(ds))
            throw new UploadAccessException($"沒有權限使用自訂資料集「{ds.Name}」（擁有者：{ds.OwnerName}）。請擁有者分享給你。");
        if (ds.Database is not null) return await DbFetchAsync(ds, ct);
        return await store.ReadRowsAsync(id, ct);
    }

    public async Task<UploadedDataset?> GetAsync(string id, CancellationToken ct) =>
        await store.GetAsync(id, ct) is { } ds && CanView(ds) ? ForViewer(ds) : null;

    public async Task<UploadQuota> QuotaAsync(CancellationToken ct)
    {
        var g = (await settingsStore.GetAsync(ct)).General;
        var used = (await store.ListAsync(ct)).Where(d => d.OwnerId == Me).Sum(d => d.SourceBytes);
        return new UploadQuota(used, g.UploadQuotaMbPerUser * 1024L * 1024, g.UploadMaxFileMb * 1024L * 1024);
    }

    /// <summary>可以分享的對象：啟用中的其他使用者。</summary>
    public async Task<IReadOnlyList<ShareTarget>> ShareTargetsAsync(CancellationToken ct) =>
        (await userStore.ListAsync(ct)).Where(u => !u.Disabled && u.Id != Me)
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCulture)
            .Select(u => new ShareTarget(u.Id, string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName, u.Username)).ToList();

    // ───────────── 目錄（給報表、AI、治理頁） ─────────────

    /// <summary>目前使用者看得到的自訂資料集，以一個資料來源的形式出現在目錄中。</summary>
    public async Task<SourceCatalog> CatalogAsync(CancellationToken ct)
    {
        var list = await VisibleAsync(ct);
        var datasets = list.OrderBy(d => d.Name, StringComparer.CurrentCulture).Select(d => new CatalogDataset(
            UploadSource.Id, d.Id, d.Name,
            (d.Description is { Length: > 0 } desc ? desc + "。" : "") + (d.Database is { } db
                ? $"個人資料庫連線（{(db.Engine == DatabaseEngine.Oracle ? "Oracle" : "SQL Server")}，即時查詢，上次約 {d.RowCount:N0} 列，擁有者：{d.OwnerName}）"
                : d.OpenData is { } od
                ? $"政府開放資料（{od.Provider}，平臺資料更新於 {od.ModifiedDate ?? "未知"}，{d.RowCount:N0} 列）"
                : $"上傳的 {Path.GetExtension(d.FileName).TrimStart('.').ToUpperInvariant()}（{d.RowCount:N0} 列，擁有者：{d.OwnerName}）"),
            d.Id, new JsonObject(), new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            d.Columns.Select(c => new CatalogField(c.Name, c.Type == "number" ? "number" : c.Type, null)).ToList(),
            d.SampleRows,
            FetchHint: $"不需要參數；加進報表時建議資料表名稱 {d.TableName}。",
            Group: d.Visibility == UploadVisibility.Everyone ? "公開資料集" : d.OwnerId == Me ? "我的資料" : "分享給我",
            SuggestedName: d.TableName)).ToList();
        return new SourceCatalog(UploadSource.Id, UploadSource.Name, DataSourceKind.Upload, datasets, FetchedAt: DateTimeOffset.UtcNow);
    }

    // ───────────── 內部 ─────────────

    private bool IsAdminOrSystem => user.UserId is null || user.IsAdmin;

    private bool CanView(UploadedDataset d) => d.CanView(Me, IsAdminOrSystem);

    private async Task<List<UploadedDataset>> VisibleAsync(CancellationToken ct) =>
        (await store.ListAsync(ct)).Where(CanView).ToList();

    private async Task<UploadedDataset> RequireEditableAsync(string id, CancellationToken ct)
    {
        var ds = await store.GetAsync(id, ct);
        if (ds is null || !CanView(ds)) throw new KeyNotFoundException("找不到這個自訂資料集。");
        if (!ds.CanEdit(Me, IsAdminOrSystem)) throw new UploadAccessException($"只有擁有者（{ds.OwnerName}）或管理員可以修改「{ds.Name}」。");
        return ds;
    }

    private void ApplySharing(UploadedDataset ds, UploadVisibility visibility, IReadOnlyList<string>? sharedWith)
    {
        if (visibility == UploadVisibility.Everyone && !IsAdminOrSystem)
            throw new UploadAccessException("只有管理員可以把資料集設成公開資料集。可以改成分享給指定的使用者。");
        ds.Visibility = visibility;
        ds.SharedWith = visibility == UploadVisibility.Shared ? (sharedWith ?? []).Where(x => !string.IsNullOrWhiteSpace(x) && x != ds.OwnerId).Distinct().ToList() : [];
        if (visibility == UploadVisibility.Shared && ds.SharedWith.Count == 0) ds.Visibility = UploadVisibility.Private;
    }

    private async Task CheckFileSizeAsync(long bytes, CancellationToken ct)
    {
        var g = (await settingsStore.GetAsync(ct)).General;
        if (bytes == 0) throw new UploadRuleException("檔案是空的。");
        if (bytes > g.UploadMaxFileMb * 1024L * 1024)
            throw new UploadRuleException($"檔案 {bytes / 1024.0 / 1024:0.#} MB，超過單檔上限 {g.UploadMaxFileMb} MB（管理員可在「設定 → 一般」調整）。");
    }

    private async Task CheckQuotaAsync(long adding, string ownerId, string? excludeId, CancellationToken ct)
    {
        var g = (await settingsStore.GetAsync(ct)).General;
        if (user.IsAdmin) return; // 管理員不受個人配額限制
        var used = (await store.ListAsync(ct)).Where(d => d.OwnerId == ownerId && d.Id != excludeId).Sum(d => d.SourceBytes);
        var quota = g.UploadQuotaMbPerUser * 1024L * 1024;
        if (used + adding > quota)
            throw new UploadRuleException($"超過個人上傳空間 {g.UploadQuotaMbPerUser} MB（已用 {used / 1024.0 / 1024:0.#} MB）。請先刪除不用的資料集，或請管理員調整上限。");
    }

    private static string NewId(IReadOnlyList<UploadedDataset> existing)
    {
        string id;
        do id = "u_" + Guid.NewGuid().ToString("N")[..10];
        while (existing.Any(d => d.Id == id));
        return id;
    }

    /// <summary>資料表名稱只能英數底線、開頭不是數字；中文名稱時用檔名或 upload_xxx。</summary>
    internal static string TableNameFor(string? wanted, string name, string fileName)
    {
        foreach (var candidate in new[] { wanted, name, Path.GetFileNameWithoutExtension(fileName) })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var s = NonIdentifier().Replace(candidate.Trim().ToLowerInvariant(), "_").Trim('_');
            s = MultiUnderscore().Replace(s, "_");
            if (s.Length == 0) continue;
            if (char.IsDigit(s[0])) s = "t_" + s;
            if (s.StartsWith("__", StringComparison.Ordinal)) s = s.TrimStart('_');
            return s.Length > 40 ? s[..40].TrimEnd('_') : s;
        }
        return "upload_" + Guid.NewGuid().ToString("N")[..6];
    }

    [GeneratedRegex("[^a-z0-9_]+")]
    private static partial Regex NonIdentifier();

    [GeneratedRegex("_{2,}")]
    private static partial Regex MultiUnderscore();
}
