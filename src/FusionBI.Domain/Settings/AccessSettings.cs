using FusionBI.Domain.Sources;

namespace FusionBI.Domain.Settings;

/// <summary>
/// 角色權限（RBAC）：工具管理員定義角色、把使用者加進角色、勾選每個角色能用哪些工具。
/// 一般員工只看得到、只能使用自己角色開放的工具；沒有任何角色的人看不到工具。
/// 系統管理員與工具管理員看得到全部工具；內建範例與上傳的資料集不受角色限制（上傳的資料集有自己的分享設定）。
/// </summary>
public sealed class AccessSettings
{
    public List<AccessRole> Roles { get; set; } = [];
}

public sealed class AccessRole
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>屬於這個角色的使用者 Id</summary>
    public List<string> Members { get; set; } = [];

    /// <summary>開放的工具</summary>
    public List<ToolGrant> Tools { get; set; } = [];
}

/// <param name="Source">資料來源 Id</param>
/// <param name="Tool">工具名稱（MCP tool）；null = 整個資料來源，之後新增的工具也會自動開放</param>
public sealed record ToolGrant(string Source, string? Tool = null);

/// <summary>某個使用者能用的工具；<see cref="All"/> 表示不受限制。</summary>
public sealed class ToolScope
{
    public static readonly ToolScope All = new(null);

    private readonly HashSet<string>? _sources;
    private readonly HashSet<(string, string)>? _tools;

    private ToolScope(IEnumerable<ToolGrant>? grants)
    {
        if (grants is null) return;
        _sources = [];
        _tools = [];
        foreach (var g in grants)
        {
            if (g.Tool is null) _sources.Add(g.Source);
            else _tools.Add((g.Source, g.Tool));
        }
    }

    public static ToolScope Of(IEnumerable<ToolGrant> grants) => new(grants);

    public bool Unrestricted => _sources is null;

    public bool Allows(DataSourceConnection source, string tool) =>
        Unrestricted || source.BuiltIn || _sources!.Contains(source.Id) || _tools!.Contains((source.Id, tool));
}

public static class AccessRules
{
    public const int MaxRoles = 200;
    public const int MaxNameLength = 40;

    /// <summary>使用者所屬角色開放的工具（聯集）。</summary>
    public static ToolScope ScopeFor(AccessSettings? access, string userId) =>
        ToolScope.Of((access?.Roles ?? []).Where(r => r.Members.Contains(userId)).SelectMany(r => r.Tools));

    /// <summary>整理角色：去掉空白、重複；名稱必填且不能重複。</summary>
    public static List<string> Validate(AccessSettings access)
    {
        var errors = new List<string>();
        if (access.Roles.Count > MaxRoles) errors.Add($"角色最多 {MaxRoles} 個。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in access.Roles)
        {
            r.Name = (r.Name ?? "").Trim();
            r.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
            r.Members = r.Members.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.Ordinal).ToList();
            var wholeSources = r.Tools.Where(t => t.Tool is null).Select(t => t.Source).ToHashSet(StringComparer.Ordinal);
            r.Tools = r.Tools
                .Where(t => !string.IsNullOrWhiteSpace(t.Source))
                .Select(t => t with { Tool = string.IsNullOrWhiteSpace(t.Tool) ? null : t.Tool.Trim() })
                .Where(t => t.Tool is null || !wholeSources.Contains(t.Source)) // 整個來源已開放，就不用再列個別工具
                .Distinct().ToList();
            if (r.Name.Length == 0) errors.Add("角色名稱不能空白。");
            else if (r.Name.Length > MaxNameLength) errors.Add($"角色名稱最多 {MaxNameLength} 個字：{r.Name}");
            else if (!names.Add(r.Name)) errors.Add($"角色名稱重複：{r.Name}");
            if (r.Description?.Length > 200) errors.Add($"角色「{r.Name}」的說明最多 200 個字。");
        }
        return errors;
    }
}
