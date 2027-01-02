using System.Globalization;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Audit;
using FusionBI.Application.Reports;
using FusionBI.Application.Uploads;
using FusionBI.Application.Users;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Sources;
using FusionBI.Domain.Uploads;
using FusionBI.Domain.Users;

namespace FusionBI.Application.Platform;

/// <summary>
/// 「平台資料」：整個平台的使用者、報表、分享、快照、自訂資料集、資料集用途與事件紀錄，
/// 讓系統管理員用一般的報表工具看平台的使用狀況。只有系統管理員看得到、取得到。
/// 只有 id、名稱、時間與統計，不含報表的資料內容、密碼或金鑰。
/// </summary>
public sealed class PlatformDataService(
    IUserContext user,
    IUserStore users,
    IReportRepository reports,
    ISnapshotStore snapshots,
    IUploadStore uploads,
    ISettingsStore settings,
    IAuditLog audit,
    TimeProvider clock)
{
    public const string Users = "users";
    public const string Reports = "reports";
    public const string Shares = "report_shares";
    public const string Snapshots = "snapshots";
    public const string Uploads = "uploads";
    public const string Usage = "dataset_usage";
    public const string Events = "events";

    private sealed record Table(string Tool, string Name, string Description, (string Name, string Type, string Description)[] Fields);

    private static readonly Table[] Tables =
    [
        new(Users, "使用者", "平台上的帳號：角色、登入方式、最後登入時間、擁有幾份報表。",
        [
            ("user_id", "string", "使用者 id"), ("username", "string", "帳號"), ("display_name", "string", "顯示名稱"),
            ("role", "string", "角色：系統管理員、工具管理員、報表管理員、一般員工"), ("login_type", "string", "登入方式：帳號密碼、單一登入"),
            ("email", "string", "Email"), ("disabled", "boolean", "已停用"), ("created_at", "datetime", "建立時間"),
            ("last_login_at", "datetime", "最後登入時間"), ("days_since_login", "number", "距離上次登入幾天（沒登入過是空的）"),
            ("reports_owned", "number", "擁有幾份報表"),
        ]),
        new(Reports, "報表", "所有報表：擁有者、大小、分享狀況、快照，以及最近 30 天被開啟幾次。",
        [
            ("report_id", "string", "報表 id"), ("title", "string", "報表名稱"), ("owner_id", "string", "擁有者 id"),
            ("owner_name", "string", "擁有者"), ("saved_at", "datetime", "最後儲存時間"), ("pages", "number", "頁數"),
            ("visuals", "number", "視覺效果數"), ("datasets", "number", "資料集數"), ("share_users", "number", "分享給幾個人"),
            ("shared_everyone", "string", "分享給所有人：無、可以看、可以編輯"), ("is_copy", "boolean", "是從別人分享的報表另存的副本"),
            ("copied_from", "string", "副本的來源擁有者"), ("snapshot_status", "string", "快照：未發佈、有效、已過期"),
            ("views_30d", "number", "最近 30 天被開啟的次數"), ("viewers_30d", "number", "最近 30 天開啟過的人數"),
            ("last_viewed_at", "datetime", "最後一次被開啟的時間（事件紀錄開始之後）"),
            ("days_since_viewed", "number", "距離最後一次被開啟幾天（紀錄裡沒有被開啟過是空的）"),
        ]),
        new(Shares, "報表分享", "每一筆分享：哪份報表分享給誰、什麼權限。分享給所有人時 shared_with 是「所有人」。",
        [
            ("report_id", "string", "報表 id"), ("report_title", "string", "報表名稱"), ("owner_name", "string", "擁有者（分享的人）"),
            ("shared_with_id", "string", "被分享的人 id（所有人是空的）"), ("shared_with", "string", "被分享的人"),
            ("permission", "string", "權限：可以看、可以編輯"),
        ]),
        new(Snapshots, "快照", "已發佈的快照：發佈與到期時間、是否有效、最近 30 天被查看幾次。",
        [
            ("report_id", "string", "報表 id"), ("report_title", "string", "報表名稱"), ("owner_name", "string", "擁有者"),
            ("published_at", "datetime", "發佈時間"), ("expires_at", "datetime", "到期時間"), ("status", "string", "有效、已過期"),
            ("views_30d", "number", "最近 30 天被查看的次數"),
        ]),
        new(Uploads, "自訂資料集", "使用者上傳的 CSV / Excel 與個人資料庫連線：擁有者、分享範圍、大小，以及被幾份報表用到。",
        [
            ("dataset_id", "string", "資料集 id"), ("name", "string", "名稱"), ("table_name", "string", "資料表名稱"),
            ("owner_name", "string", "擁有者"), ("visibility", "string", "分享範圍：只有自己、指定的人、所有人"),
            ("shared_count", "number", "分享給幾個人"), ("rows", "number", "列數"), ("columns", "number", "欄位數"),
            ("size_kb", "number", "原始檔案大小（KB）"), ("file_name", "string", "原始檔名"), ("updated_at", "datetime", "最後更新時間"),
            ("used_by_reports", "number", "被幾份報表用到"),
            ("kind", "string", "類型：上傳檔案、資料庫連線"), ("db_engine", "string", "資料庫（SQL Server / Oracle，資料庫連線才有）"),
            ("db_host", "string", "資料庫主機（資料庫連線才有）"), ("db_object", "string", "資料表，或「自訂查詢」（資料庫連線才有）"),
        ]),
        new(Usage, "資料集用途", "每份報表用到哪些資料集（哪個資料來源的哪張表）：可以看資料血緣，改資料表前先看會影響哪些報表。",
        [
            ("report_id", "string", "報表 id"), ("report_title", "string", "報表名稱"), ("owner_name", "string", "報表擁有者"),
            ("dataset_name", "string", "報表裡的資料表名稱"), ("source_id", "string", "資料來源 id"), ("source_name", "string", "資料來源"),
            ("dataset", "string", "資料集（資料表、工具或自訂資料集名稱）"),
        ]),
        new(Events, "事件紀錄", $"平台上的動作：登入、開啟報表、修改、分享、發佈、上傳、AI 使用、設定變更（保留 {AuditRetention.Days} 天）。",
        [
            ("event_time", "datetime", "時間（伺服器本地時間）"), ("date", "date", "日期"), ("hour", "number", "幾點（0–23）"),
            ("category", "string", "分類：登入、報表、分享、發佈、資料、AI、使用者、權限、設定、轉移"), ("action", "string", "動作"),
            ("user_id", "string", "使用者 id"), ("username", "string", "帳號"), ("display_name", "string", "使用者"),
            ("target_type", "string", "目標種類：report、upload、source、user、settings、migration"), ("target_id", "string", "目標 id"),
            ("target_name", "string", "目標名稱（報表名稱、資料集名稱…）"), ("model", "string", "AI 模型（AI 事件）"), ("detail", "string", "補充說明"),
        ]),
    ];

    /// <summary>系統管理員才看得到的資料目錄；其他人是 null。</summary>
    public SourceCatalog? Catalog()
    {
        if (!user.IsAdmin) return null;
        var datasets = Tables.Select(t => new CatalogDataset(
            PlatformSource.Id, t.Tool, t.Name, t.Description, t.Tool, new JsonObject(),
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            t.Fields.Select(f => new CatalogField(f.Name, f.Type, f.Description)).ToList(), [],
            FetchHint: "不需要參數。", SuggestedName: "platform_" + t.Tool)).ToList();
        return new SourceCatalog(PlatformSource.Id, PlatformSource.Name, DataSourceKind.Platform, datasets, FetchedAt: clock.GetUtcNow());
    }

    public static bool IsTable(string tool) => Tables.Any(t => t.Tool == tool);

    /// <summary>取一張表的資料。不是系統管理員時丟 <see cref="UnauthorizedAccessException"/>。</summary>
    public async Task<List<JsonObject>> LoadAsync(string tool, CancellationToken ct)
    {
        if (!user.IsAdmin) throw new UnauthorizedAccessException("「平台資料」只有系統管理員可以查看。");
        return tool switch
        {
            Users => await UsersAsync(ct),
            Reports => await ReportsAsync(ct),
            Shares => await SharesAsync(ct),
            Snapshots => await SnapshotsAsync(ct),
            Uploads => await UploadsAsync(ct),
            Usage => await UsageAsync(ct),
            Events => await EventsAsync(ct),
            _ => throw new KeyNotFoundException($"「平台資料」沒有「{tool}」這張表。"),
        };
    }

    // ── 各張表 ──

    private DateTimeOffset Now => clock.GetUtcNow();

    private string Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, clock.LocalTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private JsonNode? Local(DateTimeOffset? t) => t is { } v ? JsonValue.Create(Local(v)) : null;

    private int? DaysSince(DateTimeOffset? t) => t is { } v ? (int)Math.Floor((Now - v).TotalDays) : null;

    public static string RoleName(UserRole r) => r switch
    {
        UserRole.Admin => "系統管理員",
        UserRole.ToolAdmin => "工具管理員",
        UserRole.ReportAdmin => "報表管理員",
        _ => "一般員工",
    };

    private static string PermissionName(ReportPermission p) => p switch
    {
        ReportPermission.Edit => "可以編輯",
        ReportPermission.View => "可以看",
        _ => "無",
    };

    private async Task<List<(ReportSummary Summary, ReportSpec Spec)>> AllReportsAsync(CancellationToken ct)
    {
        var list = new List<(ReportSummary, ReportSpec)>();
        // 「平台總覽」是系統管理員的工具，不算在平台的報表裡（也不算它的開啟次數）
        foreach (var s in (await reports.ListAsync(ct)).Where(r => r.Id != PlatformOverviewReport.Id))
            if (await reports.GetAsync(s.Id, ct) is { } spec) list.Add((s, spec));
        return list;
    }

    /// <summary>報表擁有者的名稱：沒有擁有者的舊報表歸系統管理員。</summary>
    private static string OwnerName(ReportSharing? a, IReadOnlyDictionary<string, AppUser> byId) =>
        a is null || string.IsNullOrEmpty(a.OwnerId) ? "系統管理員"
        : byId.TryGetValue(a.OwnerId, out var u) ? u.DisplayName : a.OwnerName ?? "（未知）";

    private async Task<Dictionary<string, AppUser>> UserMapAsync(CancellationToken ct) =>
        (await users.ListAsync(ct)).ToDictionary(u => u.Id, StringComparer.Ordinal);

    private async Task<List<JsonObject>> UsersAsync(CancellationToken ct)
    {
        var owned = (await AllReportsAsync(ct)).GroupBy(r => r.Spec.Access?.OwnerId ?? "").ToDictionary(g => g.Key, g => g.Count());
        return (await users.ListAsync(ct)).Select(u => new JsonObject
        {
            ["user_id"] = u.Id,
            ["username"] = u.Username,
            ["display_name"] = u.DisplayName,
            ["role"] = RoleName(u.Role),
            ["login_type"] = string.IsNullOrEmpty(u.ExternalProvider) ? "帳號密碼" : "單一登入",
            ["email"] = u.Email,
            ["disabled"] = u.Disabled,
            ["created_at"] = Local(u.CreatedAt),
            ["last_login_at"] = Local(u.LastLoginAt),
            ["days_since_login"] = DaysSince(u.LastLoginAt),
            ["reports_owned"] = owned.GetValueOrDefault(u.Id),
        }).ToList();
    }

    private async Task<List<JsonObject>> ReportsAsync(CancellationToken ct)
    {
        var byId = await UserMapAsync(ct);
        var snaps = (await snapshots.ListAsync(ct)).ToDictionary(s => s.Id, StringComparer.Ordinal);
        var since = Now.AddDays(-30);
        var events = await EventListAsync(ct);
        var views = events.Where(e => e.Action == "開啟報表" && e.TargetId is not null).GroupBy(e => e.TargetId!)
            .ToDictionary(g => g.Key, g => (Recent: g.Where(e => e.At >= since).ToList(), Last: g.Max(e => e.At)));
        return (await AllReportsAsync(ct)).Select(r =>
        {
            var a = r.Spec.Access;
            var v = views.GetValueOrDefault(r.Summary.Id);
            var snap = snaps.GetValueOrDefault(r.Summary.Id);
            return new JsonObject
            {
                ["report_id"] = r.Summary.Id,
                ["title"] = r.Spec.Title,
                ["owner_id"] = a?.OwnerId,
                ["owner_name"] = OwnerName(a, byId),
                ["saved_at"] = Local(r.Spec.SavedAt ?? r.Summary.UpdatedAt),
                ["pages"] = r.Spec.Pages.Count,
                ["visuals"] = r.Spec.AllWidgets.Count(),
                ["datasets"] = r.Spec.Datasets.Count,
                ["share_users"] = a?.Users.Count ?? 0,
                ["shared_everyone"] = PermissionName(a?.Everyone ?? ReportPermission.None),
                ["is_copy"] = !string.IsNullOrEmpty(a?.CopiedFromOwnerId),
                ["copied_from"] = a?.CopiedFromOwnerName,
                ["snapshot_status"] = snap is null ? "未發佈" : snap.ExpiresAt is { } e && e <= Now ? "已過期" : "有效",
                ["views_30d"] = v.Recent?.Count ?? 0,
                ["viewers_30d"] = v.Recent?.Select(e => e.UserId).Distinct().Count() ?? 0,
                ["last_viewed_at"] = v.Recent is null ? null : Local(v.Last),
                ["days_since_viewed"] = v.Recent is null ? null : DaysSince(v.Last),
            };
        }).ToList();
    }

    private async Task<List<JsonObject>> SharesAsync(CancellationToken ct)
    {
        var byId = await UserMapAsync(ct);
        var rows = new List<JsonObject>();
        foreach (var (_, spec) in await AllReportsAsync(ct))
        {
            var a = spec.Access;
            if (a is null) continue;
            var owner = OwnerName(a, byId);
            if (a.Everyone != ReportPermission.None)
                rows.Add(new JsonObject
                {
                    ["report_id"] = spec.Id, ["report_title"] = spec.Title, ["owner_name"] = owner,
                    ["shared_with_id"] = null, ["shared_with"] = "所有人", ["permission"] = PermissionName(a.Everyone),
                });
            foreach (var s in a.Users)
                rows.Add(new JsonObject
                {
                    ["report_id"] = spec.Id, ["report_title"] = spec.Title, ["owner_name"] = owner,
                    ["shared_with_id"] = s.UserId,
                    ["shared_with"] = byId.TryGetValue(s.UserId, out var u) ? u.DisplayName : "（已刪除的帳號）",
                    ["permission"] = PermissionName(s.Permission),
                });
        }
        return rows;
    }

    private async Task<List<JsonObject>> SnapshotsAsync(CancellationToken ct)
    {
        var byId = await UserMapAsync(ct);
        var since = Now.AddDays(-30);
        var views = (await EventListAsync(ct)).Where(e => e.Action == "查看快照" && e.At >= since && e.TargetId is not null)
            .GroupBy(e => e.TargetId!).ToDictionary(g => g.Key, g => g.Count());
        var rows = new List<JsonObject>();
        foreach (var s in await snapshots.ListAsync(ct))
        {
            var spec = await reports.GetAsync(s.Id, ct);
            rows.Add(new JsonObject
            {
                ["report_id"] = s.Id,
                ["report_title"] = spec?.Title ?? "（報表已刪除）",
                ["owner_name"] = spec is null ? null : OwnerName(spec.Access, byId),
                ["published_at"] = Local(s.PublishedAt),
                ["expires_at"] = Local(s.ExpiresAt),
                ["status"] = s.ExpiresAt is { } e && e <= Now ? "已過期" : "有效",
                ["views_30d"] = views.GetValueOrDefault(s.Id),
            });
        }
        return rows;
    }

    private async Task<List<JsonObject>> UploadsAsync(CancellationToken ct)
    {
        var usedBy = (await AllReportsAsync(ct)).SelectMany(r => r.Spec.Datasets.Where(d => d.Source == UploadSource.Id).Select(d => (d.Tool, r.Spec.Id)))
            .Distinct().GroupBy(x => x.Tool).ToDictionary(g => g.Key, g => g.Count());
        return (await uploads.ListAsync(ct)).Select(d => new JsonObject
        {
            ["dataset_id"] = d.Id,
            ["name"] = d.Name,
            ["table_name"] = d.TableName,
            ["owner_name"] = d.OwnerName,
            ["visibility"] = d.Visibility switch { UploadVisibility.Everyone => "所有人", UploadVisibility.Shared => "指定的人", _ => "只有自己" },
            ["shared_count"] = d.Visibility == UploadVisibility.Shared ? d.SharedWith.Count : 0,
            ["rows"] = d.RowCount,
            ["columns"] = d.Columns.Count,
            ["size_kb"] = Math.Round(d.SourceBytes / 1024.0, 1),
            ["file_name"] = d.FileName,
            ["updated_at"] = Local(d.UpdatedAt),
            ["used_by_reports"] = usedBy.GetValueOrDefault(d.Id),
            ["kind"] = d.Database is null ? "上傳檔案" : "資料庫連線",
            ["db_engine"] = d.Database is { } db ? (db.Engine == DatabaseEngine.Oracle ? "Oracle" : "SQL Server") : null,
            ["db_host"] = d.Database?.Host,
            ["db_object"] = d.Database is { } o ? o.Table ?? "自訂查詢" : null,
        }).ToList();
    }

    private async Task<List<JsonObject>> UsageAsync(CancellationToken ct)
    {
        var byId = await UserMapAsync(ct);
        var sources = (await settings.GetAsync(ct)).Sources.ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);
        var uploadNames = (await uploads.ListAsync(ct)).ToDictionary(u => u.Id, u => u.Name, StringComparer.Ordinal);
        var rows = new List<JsonObject>();
        foreach (var (_, spec) in await AllReportsAsync(ct))
            foreach (var d in spec.Datasets)
                rows.Add(new JsonObject
                {
                    ["report_id"] = spec.Id,
                    ["report_title"] = spec.Title,
                    ["owner_name"] = OwnerName(spec.Access, byId),
                    ["dataset_name"] = d.Name,
                    ["source_id"] = d.Source,
                    ["source_name"] = d.Source == UploadSource.Id ? UploadSource.Name
                        : d.Source == PlatformSource.Id ? PlatformSource.Name
                        : sources.GetValueOrDefault(d.Source, d.Source),
                    ["dataset"] = d.Source == UploadSource.Id ? uploadNames.GetValueOrDefault(d.Tool, "（已刪除的自訂資料集）") : d.Tool,
                });
        return rows;
    }

    private async Task<IReadOnlyList<AuditEvent>> EventListAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, clock.LocalTimeZone).DateTime);
        return await audit.ReadAsync(today.AddDays(-AuditRetention.Days), today, ct);
    }

    private async Task<List<JsonObject>> EventsAsync(CancellationToken ct)
    {
        var byId = await UserMapAsync(ct);
        var byName = byId.Values.GroupBy(u => u.Username, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var reportTitles = (await reports.ListAsync(ct)).ToDictionary(r => r.Id, r => r.Title, StringComparer.Ordinal);
        var uploadNames = (await uploads.ListAsync(ct)).ToDictionary(u => u.Id, u => u.Name, StringComparer.Ordinal);
        var sourceNames = (await settings.GetAsync(ct)).Sources.ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);
        string? TargetName(AuditEvent e) => e.TargetId is not { } id ? null : e.TargetType switch
        {
            "report" => reportTitles.GetValueOrDefault(id, "（報表已刪除）"),
            "upload" => uploadNames.GetValueOrDefault(id, "（資料集已刪除）"),
            "source" => sourceNames.GetValueOrDefault(id, id),
            "user" => byId.TryGetValue(id, out var u) ? u.DisplayName : id,
            _ => id,
        };
        return (await EventListAsync(ct)).OrderByDescending(e => e.At).Select(e =>
        {
            var local = TimeZoneInfo.ConvertTime(e.At, clock.LocalTimeZone);
            var who = e.UserId is not null && byId.TryGetValue(e.UserId, out var u) ? u
                : e.UserName is not null && byName.TryGetValue(e.UserName, out var n) ? n : null;
            return new JsonObject
            {
                ["event_time"] = local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["date"] = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["hour"] = local.Hour,
                ["category"] = e.Category,
                ["action"] = e.Action,
                ["user_id"] = e.UserId ?? who?.Id,
                ["username"] = e.UserName ?? who?.Username,
                ["display_name"] = who?.DisplayName ?? e.UserName,
                ["target_type"] = e.TargetType,
                ["target_id"] = e.TargetId,
                ["target_name"] = TargetName(e),
                ["model"] = e.Model,
                ["detail"] = e.Detail,
            };
        }).ToList();
    }
}
