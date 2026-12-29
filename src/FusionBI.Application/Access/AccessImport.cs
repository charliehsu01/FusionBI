using FusionBI.Application.Uploads;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Users;

namespace FusionBI.Application.Access;

/// <summary>名單裡的一列：角色、帳號（必填），姓名（選填，只在順便建立新帳號時用到）。角色說明請在權限頁填寫。</summary>
public sealed record AccessImportRow(string Role, string Username, string? DisplayName = null);

public sealed record AccessImportPerson(string Username, string DisplayName);

public sealed record AccessImportRolePlan(
    string Name, bool IsNew, string? Description,
    IReadOnlyList<AccessImportPerson> Add, int Keep,
    IReadOnlyList<AccessImportPerson> NewAccounts);

public sealed record AccessImportPreview(
    IReadOnlyList<AccessImportRow> Rows,
    IReadOnlyList<AccessImportRolePlan> Roles,
    IReadOnlyList<AccessImportPerson> NewAccounts,
    IReadOnlyList<string> Warnings,
    /// <summary>同一個帳號資料不一致（例如姓名不同），匯入前請確認</summary>
    IReadOnlyList<string>? Conflicts = null);

/// <summary>
/// 從 CSV / Excel 匯入組織成員：每一列是「某個人屬於某個角色」，同一個人可以出現在多個角色。
/// 一律是「合併」：只把人加進角色，不移除原本的成員；名單裡不存在的角色會自動建立。
/// 只建立角色與成員；角色能用的工具仍然在畫面上勾選。
/// </summary>
public static class AccessImport
{
    public const int MaxRows = 20_000;

    private static readonly string[] RoleHeaders = ["角色", "role", "部門", "department", "群組", "group", "組別"];
    private static readonly string[] UserHeaders = ["帳號", "username", "account", "工號", "員編", "員工編號", "login", "email", "電子郵件", "信箱"];
    private static readonly string[] NameHeaders = ["姓名", "name", "displayname", "名稱", "顯示名稱"];

    /// <summary>範本（UTF-8 BOM，Excel 直接開不會亂碼）</summary>
    public static string TemplateCsv =>
        "\uFEFF角色,帳號,姓名\r\n業務,E1001,王小明\r\n業務,E1002,林美華\r\n財務,E2001,陳大文\r\n主管,E1001,王小明\r\n";

    /// <summary>讀檔：自動找標題列（前 10 列內有「角色」與「帳號」欄的那一列）。</summary>
    public static (List<AccessImportRow> Rows, List<string> Warnings) Parse(RawTable table)
    {
        var warnings = new List<string>();
        int headerAt = -1, roleCol = -1, userCol = -1, nameCol = -1;
        for (var i = 0; i < Math.Min(10, table.Rows.Count) && headerAt < 0; i++)
        {
            var cells = table.Rows[i].Select(c => Norm(c)).ToList();
            int Find(string[] names) => cells.FindIndex(c => names.Contains(c));
            roleCol = Find(RoleHeaders);
            userCol = Find(UserHeaders);
            if (roleCol >= 0 && userCol >= 0)
            {
                headerAt = i;
                nameCol = Find(NameHeaders);
            }
        }
        if (headerAt < 0)
            throw new UploadRuleException("找不到標題列。第一列要有「角色」和「帳號」兩欄（也可以寫 部門、工號、員編、email），可以先下載範本。");

        var rows = new List<AccessImportRow>();
        var seen = new HashSet<(string, string)>();
        for (var i = headerAt + 1; i < table.Rows.Count; i++)
        {
            var r = table.Rows[i];
            string? Cell(int c) => c >= 0 && c < r.Count && !string.IsNullOrWhiteSpace(r[c]) ? r[c]!.Trim() : null;
            var role = Cell(roleCol);
            var user = Cell(userCol);
            if (role is null && user is null) continue; // 空白列
            if (role is null || user is null)
            {
                warnings.Add($"第 {i + 1} 列缺少{(role is null ? "角色" : "帳號")}，已略過。");
                continue;
            }
            if (role.Length > AccessRules.MaxNameLength)
            {
                warnings.Add($"第 {i + 1} 列的角色名稱超過 {AccessRules.MaxNameLength} 個字，已略過。");
                continue;
            }
            if (!seen.Add((role.ToLowerInvariant(), user.ToLowerInvariant()))) continue; // 同一列重複
            rows.Add(new AccessImportRow(role, user, Cell(nameCol))); // 其他欄位（例如說明、備註）一律忽略
            if (rows.Count > MaxRows) throw new UploadRuleException($"名單最多 {MaxRows:N0} 列。");
        }
        if (rows.Count == 0) throw new UploadRuleException("名單裡沒有資料。");
        return (rows, warnings);
    }

    public static bool ValidUsername(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9._@\-]{3,64}$");

    private static string Norm(string? s) => (s ?? "").Trim().Replace(" ", "").Replace("_", "").ToLowerInvariant();

    /// <summary>找使用者：帳號或 email 相同（不分大小寫）。</summary>
    public static AppUser? Match(IEnumerable<AppUser> users, string username) =>
        users.FirstOrDefault(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase))
        ?? users.FirstOrDefault(u => !string.IsNullOrEmpty(u.Email) && string.Equals(u.Email, username, StringComparison.OrdinalIgnoreCase));

    public static AccessImportPreview Plan(IReadOnlyList<AccessImportRow> rows, AccessSettings access, IReadOnlyList<AppUser> users,
        IReadOnlyList<string>? warnings = null)
    {
        var roles = new List<AccessImportRolePlan>();
        var newAccounts = new Dictionary<string, AccessImportPerson>(StringComparer.OrdinalIgnoreCase);
        var name = users.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName);
        var extraWarnings = new List<string>();

        foreach (var g in rows.GroupBy(r => r.Role, StringComparer.OrdinalIgnoreCase))
        {
            var existing = access.Roles.FirstOrDefault(r => string.Equals(r.Name, g.Key, StringComparison.OrdinalIgnoreCase));
            var current = existing?.Members.ToHashSet(StringComparer.Ordinal) ?? [];
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            var add = new List<AccessImportPerson>();
            var create = new List<AccessImportPerson>();
            foreach (var r in g)
            {
                var u = Match(users, r.Username);
                if (u is null && !ValidUsername(r.Username))
                {
                    var w = $"「{r.Username}」不是有效的帳號（3–64 個英文字母、數字或 . _ @ -），沒有找到這個人，也不能建立帳號，已略過。";
                    if (!extraWarnings.Contains(w)) extraWarnings.Add(w);
                    continue;
                }
                if (u is null)
                {
                    var p = new AccessImportPerson(r.Username, r.DisplayName ?? r.Username);
                    if (!create.Any(x => x.Username.Equals(p.Username, StringComparison.OrdinalIgnoreCase))) create.Add(p);
                    newAccounts.TryAdd(p.Username, p);
                    continue;
                }
                if (!wanted.Add(u.Id)) continue;
                if (!current.Contains(u.Id)) add.Add(new AccessImportPerson(u.Username, name[u.Id]));
            }
            roles.Add(new AccessImportRolePlan(existing?.Name ?? g.First().Role, existing is null, existing?.Description,
                add, current.Count(id => wanted.Contains(id)), create));
        }
        return new AccessImportPreview(rows, roles, newAccounts.Values.ToList(), [.. warnings ?? [], .. extraWarnings], Conflicts(rows, users));
    }

    /// <summary>
    /// 檢查同一個帳號的資料是否一致：名單裡同一個帳號寫了不同姓名、或名單的姓名跟系統裡的帳號不一樣、
    /// 或帳號只差大小寫（系統視為同一個人）。
    /// </summary>
    public static List<string> Conflicts(IReadOnlyList<AccessImportRow> rows, IReadOnlyList<AppUser> users)
    {
        var list = new List<string>();
        foreach (var g in rows.GroupBy(r => r.Username, StringComparer.OrdinalIgnoreCase))
        {
            var spellings = g.Select(r => r.Username).Distinct(StringComparer.Ordinal).ToList();
            if (spellings.Count > 1)
                list.Add($"帳號「{string.Join("」「", spellings)}」只差大小寫，系統會當成同一個人。");

            var names = g.Select(r => r.DisplayName).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var user = Match(users, g.Key);
            if (names.Count > 1)
                list.Add(user is null
                    ? $"帳號「{g.Key}」在名單裡有不同的姓名：{string.Join("、", names)}。建立帳號時會用「{names[0]}」。"
                    : $"帳號「{g.Key}」在名單裡有不同的姓名：{string.Join("、", names)}（系統裡是「{user.DisplayName}」，匯入不會改姓名）。");
            else if (names.Count == 1 && user is not null && !string.IsNullOrWhiteSpace(user.DisplayName) && user.DisplayName != names[0])
                list.Add($"帳號「{g.Key}」在系統裡是「{user.DisplayName}」，名單寫「{names[0]}」。請確認是不是同一個人；匯入不會改姓名。");
        }
        return list;
    }

    /// <summary>套用到角色設定（新帳號要先建立好、放在 <paramref name="users"/> 裡）；回傳更新後的設定。</summary>
    public static AccessSettings Apply(IReadOnlyList<AccessImportRow> rows, AccessSettings access, IReadOnlyList<AppUser> users)
    {
        var result = new AccessSettings
        {
            Roles = access.Roles.Select(r => new AccessRole
            {
                Id = r.Id, Name = r.Name, Description = r.Description, Members = [.. r.Members], Tools = [.. r.Tools],
            }).ToList(),
        };
        foreach (var g in rows.GroupBy(r => r.Role, StringComparer.OrdinalIgnoreCase))
        {
            var role = result.Roles.FirstOrDefault(r => string.Equals(r.Name, g.Key, StringComparison.OrdinalIgnoreCase));
            if (role is null)
            {
                role = new AccessRole { Id = "role-" + Guid.NewGuid().ToString("N")[..10], Name = g.First().Role };
                result.Roles.Add(role);
            }
            var ids = g.Select(r => Match(users, r.Username)?.Id).OfType<string>().Distinct().ToList();
            role.Members = role.Members.Union(ids).ToList();
        }
        return result;
    }
}
