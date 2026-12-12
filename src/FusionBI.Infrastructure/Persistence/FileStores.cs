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

/// <summary>以原子寫入（先寫暫存檔再取代）存放 JSON 的小工具，避免寫到一半當機導致檔案毀損。</summary>
internal static class JsonFile
{
    public static async Task<T?> ReadAsync<T>(string path, CancellationToken ct) where T : class
    {
        if (!File.Exists(path)) return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, FusionJson.Options, ct);
    }

    public static async Task WriteAsync<T>(string path, T value, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, value, FusionJson.Indented, ct);
        }
        File.Move(temp, path, overwrite: true);
    }

    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, FusionJson.Options), FusionJson.Options)!;
}

/// <summary>
/// 設定存在 data/settings.json。API 金鑰、PAT 等機密以 ASP.NET Core Data Protection 加密後才落地。
/// </summary>
public sealed class FileSettingsStore : ISettingsStore
{
    private const string Prefix = "enc:";
    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly ILogger<FileSettingsStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private AppSettings? _cache;

    public FileSettingsStore(IOptions<StorageOptions> options, IDataProtectionProvider protection, ILogger<FileSettingsStore> logger)
    {
        _path = Path.Combine(options.Value.DataDirectory, "settings.json");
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
                var stored = await JsonFile.ReadAsync<AppSettings>(_path, ct) ?? DefaultSettings();
                _cache = Transform(stored, Unprotect);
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
            await JsonFile.WriteAsync(_path, Transform(JsonFile.Clone(settings), Protect), ct);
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
        foreach (var p in s.Sources.SelectMany(src => src.Env.Concat(src.Headers)).Where(p => p.Secret))
            p.Value = f(p.Value);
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
    /// 第一次啟動的預設資料來源（方便 demo）：
    ///   1. 真正的 Google MCP Toolbox（SQLite 範例資料庫，以 npx 用 stdio 啟動）
    ///   2. 模擬的 Tableau CRM 客戶資料（可換成真正的 Tableau MCP 練習）
    ///   3. 公開免金鑰的 CoinGecko MCP（需網路）
    /// </summary>
    private static AppSettings DefaultSettings() => new()
    {
        Sources =
        [
            new DataSourceConnection
            {
                Id = "demo-toolbox", Name = "範例：Google MCP Toolbox（SQLite 銷售資料庫）",
                Kind = DataSourceKind.GoogleToolbox, Transport = McpTransportKind.Stdio,
                Command = "npx",
                Args = ["-y", "@toolbox-sdk/server@1.20.0", "--stdio", "--disable-version-check", "--config", "{dataDir}/samples/toolbox/tools.yaml"],
                TimeoutSeconds = 180,
            },
            new DataSourceConnection
            {
                Id = "demo-tableau", Name = "範例：Tableau CRM 客戶（模擬資料）",
                Kind = DataSourceKind.Mock, SampleDataPath = "samples/tableau",
            },
            new DataSourceConnection
            {
                Id = "opendata-files", Name = "政府開放資料（本機 CSV / JSON 資料夾）",
                Kind = DataSourceKind.Mock, SampleDataPath = "opendata",
            },
            new DataSourceConnection
            {
                Id = "us-public-data", Name = "公開範例：美國政府公開資料 MCP（免金鑰，需網路，預設停用）",
                Kind = DataSourceKind.GenericMcp, Transport = McpTransportKind.Http,
                Endpoint = "https://mcp.us-public-data.org/mcp", TimeoutSeconds = 30, Enabled = false,
            },
            new DataSourceConnection
            {
                Id = "coingecko", Name = "公開範例：CoinGecko 加密貨幣行情（免金鑰，需網路）",
                Kind = DataSourceKind.GenericMcp, Transport = McpTransportKind.Http,
                Endpoint = "https://mcp.api.coingecko.com/mcp", TimeoutSeconds = 30,
            },
        ],
    };
}

public sealed class FileModelStore(IOptions<StorageOptions> options) : IModelStore
{
    private readonly string _path = Path.Combine(options.Value.DataDirectory, "model.json");

    public async Task<SemanticModel> GetAsync(CancellationToken ct) =>
        await JsonFile.ReadAsync<SemanticModel>(_path, ct) ?? new SemanticModel();

    public Task SaveAsync(SemanticModel model, CancellationToken ct) => JsonFile.WriteAsync(_path, model, ct);
}

/// <summary>報表規格存成 data/reports/{id}.json，方便版本控管與 code review。</summary>
public sealed class FileReportRepository(IOptions<StorageOptions> options, ILogger<FileReportRepository> logger) : IReportRepository
{
    private readonly string _dir = Path.Combine(options.Value.DataDirectory, "reports");

    public async Task<IReadOnlyList<ReportSummary>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_dir)) return [];
        var list = new List<ReportSummary>();
        foreach (var file in Directory.GetFiles(_dir, "*.json"))
        {
            try
            {
                var spec = await JsonFile.ReadAsync<ReportSpec>(file, ct);
                if (spec is null) continue;
                list.Add(new ReportSummary(Path.GetFileNameWithoutExtension(file), spec.Title, spec.Description,
                    spec.Pages.Count, spec.AllWidgets.Count(), File.GetLastWriteTimeUtc(file)));
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "報表檔 {File} 格式錯誤", file);
            }
        }
        return list.OrderByDescending(r => r.UpdatedAt).ToList();
    }

    public async Task<ReportSpec?> GetAsync(string id, CancellationToken ct) =>
        PathFor(id) is { } p ? await JsonFile.ReadAsync<ReportSpec>(p, ct) : null;

    public Task SaveAsync(ReportSpec spec, CancellationToken ct) =>
        JsonFile.WriteAsync(PathFor(spec.Id) ?? throw new ArgumentException("報表 id 不合法"), spec, ct);

    public Task<bool> DeleteAsync(string id, CancellationToken ct)
    {
        var p = PathFor(id);
        if (p is null || !File.Exists(p)) return Task.FromResult(false);
        File.Delete(p);
        return Task.FromResult(true);
    }

    private string? PathFor(string id) => SpecValidator.Slug().IsMatch(id) ? Path.Combine(_dir, id + ".json") : null;
}

/// <summary>報表快照存成 data/snapshots/{id}.json（含資料，預設不進版控）。</summary>
public sealed class FileSnapshotStore(IOptions<StorageOptions> options) : ISnapshotStore
{
    private readonly string _dir = Path.Combine(options.Value.DataDirectory, "snapshots");

    public Task SaveAsync(ReportSnapshot snapshot, CancellationToken ct) =>
        JsonFile.WriteAsync(PathFor(snapshot.Spec.Id) ?? throw new ArgumentException("報表 id 不合法"), snapshot, ct);

    public async Task<ReportSnapshot?> GetAsync(string id, CancellationToken ct) =>
        PathFor(id) is { } p ? await JsonFile.ReadAsync<ReportSnapshot>(p, ct) : null;

    public Task<IReadOnlyList<SnapshotInfo>> ListAsync(CancellationToken ct)
    {
        IReadOnlyList<SnapshotInfo> list = Directory.Exists(_dir)
            ? Directory.GetFiles(_dir, "*.json")
                .Select(f => new SnapshotInfo(Path.GetFileNameWithoutExtension(f), File.GetLastWriteTimeUtc(f)))
                .ToList()
            : [];
        return Task.FromResult(list);
    }

    private string? PathFor(string id) => SpecValidator.Slug().IsMatch(id) ? Path.Combine(_dir, id + ".json") : null;
}

/// <summary>帳號存在 data/users.json（只有密碼雜湊；此檔已列入 .gitignore）。</summary>
public sealed class FileUserStore(IOptions<StorageOptions> options) : Application.Users.IUserStore
{
    private readonly string _path = Path.Combine(options.Value.DataDirectory, "users.json");
    private readonly Lock _lock = new();
    private List<Domain.Users.AppUser>? _cache;
    private DateTime _cacheTime;

    // 每個請求都會驗證登入狀態，所以快取起來；檔案被外部修改時（修改時間改變）會重新讀取
    public async Task<IReadOnlyList<Domain.Users.AppUser>> ListAsync(CancellationToken ct)
    {
        var mtime = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
        lock (_lock)
        {
            if (_cache is not null && mtime == _cacheTime) return JsonFile.Clone(_cache);
        }
        var users = await JsonFile.ReadAsync<List<Domain.Users.AppUser>>(_path, ct) ?? [];
        lock (_lock)
        {
            _cache = users;
            _cacheTime = mtime;
        }
        return JsonFile.Clone(users);
    }

    public async Task SaveAllAsync(IReadOnlyList<Domain.Users.AppUser> users, CancellationToken ct)
    {
        await JsonFile.WriteAsync(_path, users, ct);
        lock (_lock)
        {
            _cache = JsonFile.Clone(users.ToList());
            _cacheTime = File.GetLastWriteTimeUtc(_path);
        }
    }
}
