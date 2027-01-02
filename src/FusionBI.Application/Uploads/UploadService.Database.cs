using System.Data.Common;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Domain.Sources;
using FusionBI.Domain.Uploads;
using Microsoft.Extensions.Logging;

namespace FusionBI.Application.Uploads;

/// <summary>
/// 個人資料庫連線的輸入。Password 留空 = 沿用已存的密碼：編輯時是這個資料集的（Id），新增時可以用 From 指定自己另一個資料庫資料集的連線。
/// </summary>
public sealed record PersonalDbInput(
    DatabaseEngine Engine, string Host, int? Port, string? Database, string User, string? Password, string? Options,
    string? Table = null, string? Sql = null, string? From = null)
{
    public PersonalDatabase ToModel() => new()
    {
        Engine = Engine, Host = Host.Trim(), Port = Port, Database = string.IsNullOrWhiteSpace(Database) ? null : Database.Trim(),
        User = User?.Trim() ?? "", Options = string.IsNullOrWhiteSpace(Options) ? null : Options.Trim(),
        Table = string.IsNullOrWhiteSpace(Table) ? null : Table.Trim(), Sql = string.IsNullOrWhiteSpace(Sql) ? null : Sql.Trim().TrimEnd(';').TrimEnd(),
    };
}

public sealed record PersonalDbCreate(
    PersonalDbInput Connection, string? Name, string? TableName, string? Description,
    UploadVisibility Visibility = UploadVisibility.Private, IReadOnlyList<string>? SharedWith = null);

/// <summary>我可以沿用的連線（自己其他的資料庫資料集）。</summary>
public sealed record PersonalDbConnectionChoice(string DatasetId, string DatasetName, DatabaseEngine Engine, string Host, int? Port, string? Database, string User, string? Options);

public sealed partial class UploadService
{
    private const int DbPreviewRows = 100;

    /// <summary>管理員有沒有開放個人資料庫連線。</summary>
    public async Task<bool> DbAllowedAsync(CancellationToken ct) => (await settingsStore.GetAsync(ct)).General.AllowPersonalDatabases;

    /// <summary>測試連線並列出資料表 / 檢視表（不用先選資料表）。</summary>
    public async Task<IReadOnlyList<DatabaseObject>> DbObjectsAsync(PersonalDbInput input, string? datasetId, CancellationToken ct)
    {
        var (model, password) = await ResolveConnectionAsync(input, datasetId, connectionOnly: true, ct);
        return await Guard(() => Db.ListObjectsAsync(model.ToSettings(password, 1), ct));
    }

    /// <summary>預覽選好的資料表或查詢（前 100 列）。</summary>
    public async Task<DatabasePreview> DbPreviewAsync(PersonalDbInput input, string? datasetId, CancellationToken ct)
    {
        var (model, password) = await ResolveConnectionAsync(input, datasetId, connectionOnly: false, ct);
        return await Guard(() => Db.PreviewAsync(model.ToSettings(password, DbPreviewRows), DbPreviewRows, ct));
    }

    /// <summary>自己其他的資料庫資料集的連線：新增時可以直接沿用，不用再輸入密碼。</summary>
    public async Task<IReadOnlyList<PersonalDbConnectionChoice>> DbConnectionsAsync(CancellationToken ct)
    {
        var seen = new List<PersonalDatabase>();
        var list = new List<PersonalDbConnectionChoice>();
        foreach (var d in (await store.ListAsync(ct)).Where(d => d.OwnerId == Me && d.Database is not null).OrderByDescending(d => d.UpdatedAt))
        {
            if (seen.Any(s => s.SameConnection(d.Database!))) continue;
            seen.Add(d.Database!);
            var x = d.Database!;
            list.Add(new(d.Id, d.Name, x.Engine, x.Host, x.Port, x.Database, x.User, x.Options));
        }
        return list;
    }

    public async Task<UploadedDataset> DbCreateAsync(PersonalDbCreate c, CancellationToken ct)
    {
        var (model, password) = await ResolveConnectionAsync(c.Connection, null, connectionOnly: false, ct);
        // 先實際查一次：連得上、查得到，才建立資料集
        var max = await MaxRowsAsync(ct);
        var rows = await Guard(() => Db.FetchAsync(model.ToSettings(password, max), ct));
        var existing = await store.ListAsync(ct);
        var name = string.IsNullOrWhiteSpace(c.Name) ? model.Table ?? "資料庫查詢" : c.Name.Trim();
        var ds = new UploadedDataset
        {
            Id = NewId(existing),
            Name = name,
            TableName = TableNameFor(c.TableName, name, model.Table?.Split('.').Last() ?? "query"),
            Description = string.IsNullOrWhiteSpace(c.Description) ? null : c.Description.Trim(),
            OwnerId = Me,
            OwnerName = user.DisplayName ?? "系統",
            FileName = "",
        };
        model.HasPassword = !string.IsNullOrEmpty(password);
        ds.Database = model;
        ApplySharing(ds, c.Visibility, c.SharedWith);
        Describe(ds, rows);
        await Secrets.SaveAsync(ds.Id, password, ct);
        await store.SaveAsync(ds, ct);
        logger.LogInformation("{User} 建立資料庫連線資料集 {Id}（{Name}）：{Engine} {Host}", user.DisplayName, ds.Id, ds.Name, model.Engine, model.Host);
        return ds;
    }

    /// <summary>修改連線或查詢（擁有者或管理員）。密碼留空 = 沿用；連線換了主機或帳號就要重新輸入密碼。</summary>
    public async Task<UploadedDataset> DbUpdateAsync(string id, PersonalDbInput input, CancellationToken ct)
    {
        var ds = await RequireEditableAsync(id, ct);
        if (ds.Database is null) throw new UploadRuleException("這個資料集是上傳的檔案，不是資料庫連線。");
        var (model, password) = await ResolveConnectionAsync(input with { From = null }, ds.Id, connectionOnly: false, ct);
        var max = await MaxRowsAsync(ct);
        var rows = await Guard(() => Db.FetchAsync(model.ToSettings(password, max), ct));
        model.HasPassword = !string.IsNullOrEmpty(password);
        ds.Database = model;
        Describe(ds, rows);
        ds.UpdatedAt = DateTimeOffset.UtcNow;
        ds.UpdatedBy = user.DisplayName;
        await Secrets.SaveAsync(ds.Id, password, ct);
        await store.SaveAsync(ds, ct);
        logger.LogInformation("{User} 修改資料庫連線資料集 {Id}（{Name}）", user.DisplayName, ds.Id, ds.Name);
        return ds;
    }

    /// <summary>報表執行時即時查詢（用擁有者的帳號）。</summary>
    private async Task<IReadOnlyList<JsonObject>> DbFetchAsync(UploadedDataset ds, CancellationToken ct)
    {
        if (!(await settingsStore.GetAsync(ct)).General.AllowPersonalDatabases)
            throw new UploadAccessException($"管理員已關閉個人資料庫連線，「{ds.Name}」暫時不能使用。");
        var password = await Secrets.GetAsync(ds.Id, ct);
        try
        {
            return await Db.FetchAsync(ds.Database!.ToSettings(password, await MaxRowsAsync(ct)), ct);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException)
        {
            throw new UploadRuleException($"「{ds.Name}」查詢資料庫失敗：{ex.Message}（請擁有者 {ds.OwnerName} 檢查連線設定）");
        }
    }

    /// <summary>
    /// 整理出這次要用的連線與密碼，並檢查規則。
    /// 密碼來源：這次輸入的 → 編輯中的資料集（連線沒換）→ 新增時指定沿用的自己另一個資料集（連線相同）。
    /// </summary>
    private async Task<(PersonalDatabase Model, string? Password)> ResolveConnectionAsync(PersonalDbInput input, string? datasetId, bool connectionOnly, CancellationToken ct)
    {
        if (!(await settingsStore.GetAsync(ct)).General.AllowPersonalDatabases)
            throw new UploadAccessException("管理員已關閉個人資料庫連線。");
        var model = input.ToModel();
        var password = string.IsNullOrEmpty(input.Password) ? null : input.Password;
        var known = false;
        if (password is null)
        {
            UploadedDataset? from = null;
            if (!string.IsNullOrWhiteSpace(datasetId)) from = await RequireEditableAsync(datasetId, ct);
            else if (!string.IsNullOrWhiteSpace(input.From))
            {
                // 只能沿用自己的連線（管理員也一樣：不能借用別人的密碼）
                from = await store.GetAsync(input.From, ct);
                if (from is null || from.OwnerId != Me) throw new UploadAccessException("只能沿用自己的資料庫連線。");
            }
            if (from?.Database is { } old && old.SameConnection(model))
            {
                password = await Secrets.GetAsync(from.Id, ct);
                known = password is not null;
            }
        }
        var errors = connectionOnly ? PersonalDatabaseRules.ValidateConnection(model, password, known) : PersonalDatabaseRules.Validate(model, password, known);
        if (errors.Count > 0) throw new UploadRuleException(string.Join(" ", errors));
        return (model, password);
    }

    /// <summary>連線或查詢的錯誤（帳號密碼錯、連不上、SQL 錯誤）轉成給使用者看的訊息。</summary>
    private static async Task<T> Guard<T>(Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or ArgumentException or KeyNotFoundException)
        {
            throw new UploadRuleException("資料庫連線或查詢失敗：" + ex.Message);
        }
    }

    private async Task<int> MaxRowsAsync(CancellationToken ct) => Math.Min((await settingsStore.GetAsync(ct)).General.MaxRowsPerDataset, DatabaseSourceSettings.MaxMaxRows);

    /// <summary>欄位、列數與前幾列（目錄和 AI 參考用）。</summary>
    private static void Describe(UploadedDataset ds, IReadOnlyList<JsonObject> rows)
    {
        var names = rows.Take(1).SelectMany(r => r.Select(p => p.Key)).ToList();
        ds.Columns = names.Select(n => new UploadColumn { Name = n, Type = GuessType(rows, n) }).ToList();
        ds.RowCount = rows.Count;
        ds.SourceBytes = 0; // 資料留在資料庫，不佔上傳空間
        ds.SampleRows = rows.Take(3).Select(r => (JsonObject)r.DeepClone()).ToList();
        ds.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static string GuessType(IReadOnlyList<JsonObject> rows, string name)
    {
        foreach (var r in rows.Take(200))
        {
            if (r[name] is not JsonValue v) continue;
            switch (v.GetValueKind())
            {
                case System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False: return "boolean";
                case System.Text.Json.JsonValueKind.Number: return "number";
                case System.Text.Json.JsonValueKind.String:
                    var s = v.GetValue<string>();
                    return s.Length >= 8 && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ? "date" : "string";
            }
        }
        return "string";
    }

    private IPersonalDatabaseClient Db => db ?? throw new InvalidOperationException("沒有設定資料庫連線功能。");
    private IUploadSecretStore Secrets => secrets ?? throw new InvalidOperationException("沒有設定密碼存放。");
}
