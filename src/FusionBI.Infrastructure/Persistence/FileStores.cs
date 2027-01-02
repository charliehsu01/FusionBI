using System.Text.Json;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Application.Reports;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure.Persistence;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    /// <summary>資料目錄（settings.json、model.json、reports/、samples/、keys/）。相對路徑以 ContentRoot 為基準。</summary>
    public string DataDirectory { get; set; } = "data";
}

/// <summary>文件內容與物件之間的轉換（JSON）。</summary>
internal static class JsonFile
{
    public static async Task<T?> ReadAsync<T>(this IDocumentStorage docs, string kind, string id, CancellationToken ct) where T : class =>
        await docs.GetAsync(kind, id, ct) is { } d ? JsonSerializer.Deserialize<T>(d.Content, FusionJson.Options) : null;

    public static Task WriteAsync<T>(this IDocumentStorage docs, string kind, string id, T value, CancellationToken ct) =>
        docs.PutAsync(kind, id, JsonSerializer.Serialize(value, FusionJson.Indented), ct);

    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, FusionJson.Options), FusionJson.Options)!;
}

/// <summary>
/// 設定。API 金鑰、PAT 等機密以 ASP.NET Core Data Protection 加密後才落地。
/// </summary>
public sealed class SettingsStore : ISettingsStore
{
    private const string Prefix = "enc:";
    private readonly IDocumentStorage _docs;
    private readonly IDataProtector _protector;
    private readonly ILogger<SettingsStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private AppSettings? _cache;

    public SettingsStore(IDocumentStorage docs, IDataProtectionProvider protection, ILogger<SettingsStore> logger)
    {
        _docs = docs;
        _protector = protection.CreateProtector("FusionBI.Settings.v1");
        _logger = logger;
    }

    public async Task<AppSettings> GetAsync(CancellationToken ct)
    {
        if (_cache is not null) return JsonFile.Clone(_cache);
        await _lock.WaitAsync(ct);
        try
        {
            if (_cache is null)
            {
                var stored = await _docs.ReadAsync<AppSettings>(DocKinds.Settings, DocKinds.Main, ct) ?? DefaultSettings();
                _cache = Transform(Migrate(stored), Unprotect);
            }
            return JsonFile.Clone(_cache);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            await _docs.WriteAsync(DocKinds.Settings, DocKinds.Main, Transform(JsonFile.Clone(settings), Protect), ct);
            _cache = JsonFile.Clone(settings);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static AppSettings Transform(AppSettings s, Func<string?, string?> f)
    {
        s.Llm.AzureOpenAi.ApiKey = f(s.Llm.AzureOpenAi.ApiKey);
        s.Llm.Anthropic.ApiKey = f(s.Llm.Anthropic.ApiKey);
        s.Llm.OpenAi ??= new OpenAiSettings();
        s.Llm.OpenAi.ApiKey = f(s.Llm.OpenAi.ApiKey);
        s.Llm.AzureFoundry ??= new AzureFoundrySettings();
        s.Llm.AzureFoundry.ApiKey = f(s.Llm.AzureFoundry.ApiKey);
        s.Llm.AzureFoundry.ClientSecret = f(s.Llm.AzureFoundry.ClientSecret);
        s.EntraId.ClientSecret = f(s.EntraId.ClientSecret);
        s.CompanySso ??= new CompanySsoSettings();
        foreach (var h in s.CompanySso.ValidateHeaders.Where(h => h.Secret))
            h.Value = f(h.Value);
        foreach (var p in s.Sources.SelectMany(src => src.Env.Concat(src.Headers)).Where(p => p.Secret))
            p.Value = f(p.Value);
        // 資料庫直接連線的密碼（${ENV} 佔位符不是機密，但加密也沒關係，讀回來一樣）
        foreach (var db in s.Sources.Select(src => src.Database).OfType<DatabaseSourceSettings>())
            db.Password = f(db.Password);
        // REST API（OpenAPI）的金鑰 / token / 密碼
        foreach (var auth in s.Sources.Select(src => src.OpenApi?.Auth).OfType<OpenApiAuth>())
            auth.Secret = f(auth.Secret);
        return s;
    }

    private string? Protect(string? plain) =>
        string.IsNullOrEmpty(plain) ? plain : Prefix + _protector.Protect(plain);

    private string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        try
        {
            return _protector.Unprotect(stored[Prefix.Length..]);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            _logger.LogWarning(ex, "無法解密已存的機密（金鑰可能已更換），請到設定頁重新輸入。");
            return null;
        }
    }

    /// <summary>
    /// 舊版設定檔升級：移除已淘汰的線上範例來源（只移除仍是原始端點的，管理員改過的保留），
    /// 並確保內建範例來源存在且維持原始設定（只保留啟用 / 停用狀態）。
    /// </summary>
    private static AppSettings Migrate(AppSettings settings)
    {
        settings.Sources.RemoveAll(s => BuiltInSources.Retired.TryGetValue(s.Id, out var endpoint) && s.Endpoint == endpoint);
        settings.Sources.RemoveAll(s => BuiltInSources.RemovedBuiltIns.Contains(s.Id)); // 已移除的內建範例（例如 Google Toolbox 範例）
        var defaults = BuiltInDefaults();
        for (var i = 0; i < defaults.Count; i++)
        {
            var d = defaults[i];
            var idx = settings.Sources.FindIndex(s => s.Id == d.Id);
            if (idx >= 0)
            {
                d.Enabled = settings.Sources[idx].Enabled;
                settings.Sources[idx] = d;
            }
            else
            {
                settings.Sources.Insert(Math.Min(i, settings.Sources.Count), d);
            }
        }
        return settings;
    }

    /// <summary>
    /// 第一次啟動的預設資料來源：六個內建來源，資料都在這台伺服器上（不需帳號、不需網路），不能修改或刪除。
    /// 名稱刻意不寫 Toolbox / Tableau 等產品名稱，畫面上也只顯示「內建範例」，避免誤會成連到外部服務；
    /// 啟動時 <see cref="Migrate"/> 會把舊名稱換成這裡的名稱。
    ///   0. 銷售資料（本機 CSV：訂單、產品、門市銷售明細）：內建範例報表都用本機資料，不需網路就能練習
    ///   2. 模擬的 Tableau CRM 客戶資料（本機 JSON 檔）
    ///   3. Tableau MCP 模擬伺服器（node 在本機啟動，tool 與回傳格式和官方 tableau-mcp 相同）
    ///   4. 專案時程（本機 JSON 檔，示範甘特圖）
    ///   4-1. 營運監控（本機 CSV 檔，示範營運監控看板：庫存、週轉天數 對目標）
    ///   5. 政府開放資料（本機 CSV / JSON 資料夾）
    /// 正式的 MCP 資料來源由管理員在「設定 → 資料來源」新增。
    /// </summary>
    private static AppSettings DefaultSettings() => new() { Sources = BuiltInDefaults() };

    private static List<DataSourceConnection> BuiltInDefaults() =>
        [
            new DataSourceConnection
            {
                Id = BuiltInSources.Sales, Name = "範例：銷售資料",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/sales",
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.Tableau, Name = "範例：CRM 客戶",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/tableau",
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.TableauMcp, Name = "範例：Superstore 銷售",
                Kind = DataSourceKind.Tableau, Transport = McpTransportKind.Stdio,
                Command = "node",
                Args = ["{dataDir}/samples/tableau-mcp/server.mjs"],
                TimeoutSeconds = 60,
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.Projects, Name = "範例：專案時程",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/projects",
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.Operations, Name = "範例：營運監控",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/operations",
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.Migration, Name = "範例：Tableau 轉移練習",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/migration",
            },
            new DataSourceConnection
            {
                Id = BuiltInSources.OpenData, Name = "政府開放資料（本機 CSV / JSON 資料夾）",
                Kind = DataSourceKind.Mock, SampleDataPath = "opendata",
            },
        ];
}

public sealed class ModelStore(IDocumentStorage docs) : IModelStore
{
    public async Task<SemanticModel> GetAsync(CancellationToken ct) =>
        await docs.ReadAsync<SemanticModel>(DocKinds.Model, DocKinds.Main, ct) ?? new SemanticModel();

    public Task SaveAsync(SemanticModel model, CancellationToken ct) => docs.WriteAsync(DocKinds.Model, DocKinds.Main, model, ct);
}

/// <summary>MCP 目錄快取一律存在本機資料夾 cache/catalog/（可隨時刪除，會自動重建；不必放進資料庫）。</summary>
public sealed class FileCatalogCacheStore(IOptions<StorageOptions> options, ILogger<FileCatalogCacheStore> logger) : ICatalogCacheStore
{
    private readonly FileDocumentStorage _files = new(options.Value.DataDirectory);

    public async Task<CachedSourceCatalog?> GetAsync(string sourceId, CancellationToken ct)
    {
        try
        {
            return await _files.ReadAsync<CachedSourceCatalog>(DocKinds.Catalog, sourceId, ct);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            logger.LogWarning(ex, "目錄快取 {Source} 無法讀取，將重新建立", sourceId);
            return null;
        }
    }

    public async Task SaveAsync(string sourceId, CachedSourceCatalog entry, CancellationToken ct)
    {
        try
        {
            await _files.WriteAsync(DocKinds.Catalog, sourceId, entry, ct);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "目錄快取 {Source} 寫入失敗", sourceId);
        }
    }
}

/// <summary>報表規格。</summary>
public sealed class ReportRepository(IDocumentStorage docs, ILogger<ReportRepository> logger) : IReportRepository
{
    public async Task<IReadOnlyList<ReportSummary>> ListAsync(CancellationToken ct)
    {
        var list = new List<ReportSummary>();
        foreach (var doc in await docs.ListAsync(DocKinds.Report, ct))
        {
            try
            {
                var spec = JsonSerializer.Deserialize<ReportSpec>(doc.Content, FusionJson.Options);
                if (spec is not null)
                    list.Add(new ReportSummary(spec.Id, spec.Title, spec.Description,
                        spec.Pages.Count, spec.AllWidgets.Count(), doc.UpdatedAt, spec.Access));
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "報表 {Id} 無法解析，已略過", doc.Id);
            }
        }
        return list.OrderByDescending(r => r.UpdatedAt).ToList();
    }

    public async Task<ReportSpec?> GetAsync(string id, CancellationToken ct) =>
        Valid(id) ? await docs.ReadAsync<ReportSpec>(DocKinds.Report, id, ct) : null;

    public Task SaveAsync(ReportSpec spec, CancellationToken ct)
    {
        if (!Valid(spec.Id)) throw new ArgumentException("報表 id 不合法");
        spec.MyAccess = null; // 只在回應裡出現，不存檔
        return docs.WriteAsync(DocKinds.Report, spec.Id, spec, ct);
    }

    public Task<bool> DeleteAsync(string id, CancellationToken ct) =>
        Valid(id) ? docs.DeleteAsync(DocKinds.Report, id, ct) : Task.FromResult(false);

    private static bool Valid(string id) => SpecValidator.Slug().IsMatch(id);
}

/// <summary>發佈的快照。</summary>
public sealed class SnapshotStore(IDocumentStorage docs) : ISnapshotStore
{
    public Task SaveAsync(ReportSnapshot snapshot, CancellationToken ct) =>
        Valid(snapshot.Spec.Id) ? docs.WriteAsync(DocKinds.Snapshot, snapshot.Spec.Id, snapshot, ct) : throw new ArgumentException("報表 id 不合法");

    public async Task<ReportSnapshot?> GetAsync(string id, CancellationToken ct) =>
        Valid(id) ? await docs.ReadAsync<ReportSnapshot>(DocKinds.Snapshot, id, ct) : null;

    public async Task<IReadOnlyList<SnapshotInfo>> ListAsync(CancellationToken ct) =>
        (await docs.ListAsync(DocKinds.Snapshot, ct)).Select(d => Info(d)).ToList();

    /// <summary>只讀發佈時間與到期時間（不解析整份查詢結果）</summary>
    private static SnapshotInfo Info(StoredDocument d)
    {
        try
        {
            using var json = JsonDocument.Parse(d.Content);
            var root = json.RootElement;
            DateTimeOffset? Read(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t : null;
            return new SnapshotInfo(d.Id, Read("publishedAt") ?? d.UpdatedAt, Read("expiresAt"));
        }
        catch (JsonException)
        {
            return new SnapshotInfo(d.Id, d.UpdatedAt);
        }
    }

    private static bool Valid(string id) => SpecValidator.Slug().IsMatch(id);
}

/// <summary>帳號（只存密碼雜湊）。</summary>
public sealed class UserStore(IDocumentStorage docs) : Application.Users.IUserStore
{
    private readonly Lock _lock = new();
    private List<Domain.Users.AppUser>? _cache;
    private DateTimeOffset? _cacheStamp;

    // 每個請求都會驗證登入狀態，所以快取起來；被外部修改時（最後修改時間改變）會重新讀取
    public async Task<IReadOnlyList<Domain.Users.AppUser>> ListAsync(CancellationToken ct)
    {
        var stamp = await docs.StampAsync(DocKinds.Users, DocKinds.Main, ct);
        lock (_lock)
        {
            if (_cache is not null && stamp == _cacheStamp) return JsonFile.Clone(_cache);
        }
        var users = await docs.ReadAsync<List<Domain.Users.AppUser>>(DocKinds.Users, DocKinds.Main, ct) ?? [];
        lock (_lock)
        {
            _cache = users;
            _cacheStamp = stamp;
        }
        return JsonFile.Clone(users);
    }

    public async Task SaveAllAsync(IReadOnlyList<Domain.Users.AppUser> users, CancellationToken ct)
    {
        await docs.WriteAsync(DocKinds.Users, DocKinds.Main, users, ct);
        var stamp = await docs.StampAsync(DocKinds.Users, DocKinds.Main, ct);
        lock (_lock)
        {
            _cache = JsonFile.Clone(users.ToList());
            _cacheStamp = stamp;
        }
    }
}

/// <summary>轉移報表的紀錄。</summary>
public sealed class MigrationStore(IDocumentStorage docs) : Application.Migrations.IMigrationStore
{
    public async Task<IReadOnlyList<Application.Migrations.MigrationRecord>> ListAsync(CancellationToken ct)
    {
        var list = new List<Application.Migrations.MigrationRecord>();
        foreach (var d in await docs.ListAsync(DocKinds.Migration, ct))
        {
            try
            {
                if (JsonSerializer.Deserialize<Application.Migrations.MigrationRecord>(d.Content, FusionJson.Options) is { } r) list.Add(r);
            }
            catch (JsonException)
            {
                // 壞掉的紀錄略過，不影響其他紀錄
            }
        }
        return list;
    }

    public async Task<Application.Migrations.MigrationRecord?> GetAsync(string id, CancellationToken ct) =>
        Valid(id) ? await docs.ReadAsync<Application.Migrations.MigrationRecord>(DocKinds.Migration, id, ct) : null;

    public Task SaveAsync(Application.Migrations.MigrationRecord record, CancellationToken ct) =>
        Valid(record.Id) ? docs.WriteAsync(DocKinds.Migration, record.Id, record, ct) : throw new ArgumentException("轉移紀錄 id 不合法");

    public async Task<bool> DeleteAsync(string id, CancellationToken ct)
    {
        if (!Valid(id)) return false;
        var record = await GetAsync(id, ct);
        // 截圖一起刪
        for (var i = 0; i < (record?.Manifest.Dashboards.Count ?? 0); i++)
            await docs.DeleteAsync(DocKinds.MigrationShot, ShotId(id, i), ct);
        return await docs.DeleteAsync(DocKinds.Migration, id, ct);
    }

    public async Task<Application.Migrations.MigrationScreenshot?> GetScreenshotAsync(string id, int index, CancellationToken ct) =>
        Valid(id) ? await docs.ReadAsync<Application.Migrations.MigrationScreenshot>(DocKinds.MigrationShot, ShotId(id, index), ct) : null;

    public Task SaveScreenshotAsync(string id, int index, Application.Migrations.MigrationScreenshot image, CancellationToken ct) =>
        Valid(id) ? docs.WriteAsync(DocKinds.MigrationShot, ShotId(id, index), image, ct) : throw new ArgumentException("轉移紀錄 id 不合法");

    public Task<bool> DeleteScreenshotAsync(string id, int index, CancellationToken ct) =>
        Valid(id) ? docs.DeleteAsync(DocKinds.MigrationShot, ShotId(id, index), ct) : Task.FromResult(false);

    private static string ShotId(string id, int index) => $"{id}-{index}";

    private static bool Valid(string id) => SpecValidator.Slug().IsMatch(id);
}
