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
    /// <summary>
    /// 資料庫連線型的資料集（使用者自己連的個人 / 單位資料庫）：報表執行時即時查詢，不存資料檔。
    /// null = 上傳的 CSV / Excel。密碼不在這裡（另外加密存放，永遠不會傳到前端）。
    /// </summary>
    public PersonalDatabase? Database { get; set; }

    /// <summary>從政府資料開放平臺或國際組織下載的公開資料集：來源、提供機關、資料更新時間（離線包也會帶著）。</summary>
    public OpenDataInfo? OpenData { get; set; }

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

/// <summary>政府開放資料的來源說明。</summary>
public sealed class OpenDataInfo
{
    /// <summary>內建清單的代碼（例如 imf_gdp_growth）；離線包匯入時用它找到同一份資料集來更新。</summary>
    public string Key { get; set; } = "";
    /// <summary>政府資料開放平臺的資料集編號（國際來源是指標代碼）。</summary>
    public string DatasetId { get; set; } = "";
    public string? Provider { get; set; }
    /// <summary>資料集頁面（data.gov.tw/dataset/編號）。</summary>
    public string SourceUrl { get; set; } = "";
    /// <summary>平臺上的詮釋資料更新時間（資料本身多新）。</summary>
    public string? ModifiedDate { get; set; }
    /// <summary>授權與引用方式。</summary>
    public string? License { get; set; }
    /// <summary>實際下載的檔案。</summary>
    public List<string> Files { get; set; } = [];
    public DateTimeOffset DownloadedAt { get; set; }
}

/// <summary>
/// 個人資料庫連線：用擁有者自己的帳號連線，被分享的人使用時也是用擁有者的帳號查詢。
/// 只能讀：資料表一律 SELECT，自訂查詢存檔與執行前都檢查是唯讀的單一 SELECT / WITH。
/// </summary>
public sealed class PersonalDatabase
{
    public FusionBI.Domain.Sources.DatabaseEngine Engine { get; set; } = FusionBI.Domain.Sources.DatabaseEngine.SqlServer;
    public string Host { get; set; } = "";
    public int? Port { get; set; }
    /// <summary>SQL Server：資料庫名稱（選填）；Oracle：服務名稱（必填）。</summary>
    public string? Database { get; set; }
    public string User { get; set; } = "";
    /// <summary>其他連線參數：只允許少數不影響身分與檔案的設定（加密、信任憑證、唯讀意圖…）。</summary>
    public string? Options { get; set; }
    /// <summary>資料表或檢視表（schema.名稱）；和 Sql 二選一。</summary>
    public string? Table { get; set; }
    /// <summary>自訂查詢（只能 SELECT / WITH，不支援參數）；和 Table 二選一。</summary>
    public string? Sql { get; set; }
    /// <summary>有沒有存密碼（前端顯示「已設定」用）。</summary>
    public bool HasPassword { get; set; }

    public FusionBI.Domain.Sources.DatabaseSourceSettings ToSettings(string? password, int maxRows) => new()
    {
        Engine = Engine, Host = Host, Port = Port, Database = Database, User = User, Password = password, Options = Options, MaxRows = maxRows,
        Tables = Table is { Length: > 0 } t ? [new FusionBI.Domain.Sources.DatabaseTable { Name = t }] : [],
        Queries = Table is { Length: > 0 } ? [] : [new FusionBI.Domain.Sources.DatabaseQuery { Name = PersonalDatabaseRules.QueryName, Sql = Sql ?? "" }],
    };

    /// <summary>給資料集擁有者以外的人看：不透露主機、帳號和查詢內容。</summary>
    public PersonalDatabase Redacted() => new() { Engine = Engine, Host = "", User = "", Table = Table is null ? null : "", Sql = Sql is null ? null : "" };

    /// <summary>連線本身（不含資料表 / 查詢）是否相同：用來判斷改了連線要不要重新輸入密碼。</summary>
    public bool SameConnection(PersonalDatabase other) =>
        Engine == other.Engine && string.Equals(Host.Trim(), other.Host.Trim(), StringComparison.OrdinalIgnoreCase) && Port == other.Port
        && string.Equals(Database?.Trim() ?? "", other.Database?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(User.Trim(), other.User.Trim(), StringComparison.Ordinal) && (Options ?? "") == (other.Options ?? "");
}

/// <summary>個人資料庫連線的規則（比公司資料來源嚴格：使用者不是管理員）。</summary>
public static class PersonalDatabaseRules
{
    /// <summary>自訂查詢在連線設定裡的識別碼。</summary>
    public const string QueryName = "personal_query";

    /// <summary>SQL Server 允許的其他連線參數（不影響登入身分、不能讀伺服器上的檔案）。</summary>
    private static readonly HashSet<string> SqlServerOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Encrypt", "TrustServerCertificate", "Trust Server Certificate", "ApplicationIntent", "Application Intent",
        "MultiSubnetFailover", "Multi Subnet Failover", "Connect Timeout", "Connection Timeout", "HostNameInCertificate", "Host Name In Certificate",
    };

    /// <summary>Oracle 允許的其他連線參數。</summary>
    private static readonly HashSet<string> OracleOptions = new(StringComparer.OrdinalIgnoreCase) { "Connection Timeout" };

    public static IReadOnlyList<string> Validate(PersonalDatabase d, string? password, bool passwordKnown)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(d.Host)) errors.Add("請填寫主機名稱或 IP。");
        else if (d.Host.Any(char.IsControl) || d.Host.Contains(';') || d.Host.Contains("${", StringComparison.Ordinal)) errors.Add("主機名稱格式不正確。");
        if (d.Port is { } port && (port < 1 || port > 65535)) errors.Add("連接埠要介於 1–65535。");
        if (d.Engine == FusionBI.Domain.Sources.DatabaseEngine.Oracle && string.IsNullOrWhiteSpace(d.Database)) errors.Add("Oracle 請填寫服務名稱（例如 ORCLPDB1）。");
        if (d.Database?.Contains(';') == true || d.User.Contains(';')) errors.Add("資料庫名稱與帳號不能包含分號。");
        // 個人連線一定要用自己的帳號密碼：不能用 Windows 驗證（那會變成伺服器的身分）
        if (string.IsNullOrWhiteSpace(d.User)) errors.Add("請填寫資料庫帳號（個人連線要用自己的帳號密碼，不能用 Windows 驗證）。");
        if (!passwordKnown && string.IsNullOrEmpty(password)) errors.Add("請填寫密碼。");
        // ${環境變數} 會讀到伺服器上的機密，個人連線不能用
        if (password?.Contains("${", StringComparison.Ordinal) == true) errors.Add("密碼不能使用 ${…} 環境變數寫法。");
        if (!string.IsNullOrWhiteSpace(d.Options))
        {
            var allowed = d.Engine == FusionBI.Domain.Sources.DatabaseEngine.Oracle ? OracleOptions : SqlServerOptions;
            try
            {
                var b = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = d.Options };
                foreach (string key in b.Keys)
                    if (!allowed.Contains(key)) errors.Add($"其他連線參數不能使用「{key}」。可以使用：{string.Join("、", allowed.Where(k => !k.Contains(' ')))}。");
            }
            catch (ArgumentException)
            {
                errors.Add("其他連線參數格式不正確（寫成 名稱=值;名稱=值）。");
            }
        }
        var hasTable = !string.IsNullOrWhiteSpace(d.Table);
        var hasSql = !string.IsNullOrWhiteSpace(d.Sql);
        if (hasTable && hasSql) errors.Add("資料表和自訂查詢只能選一個。");
        if (!hasTable && !hasSql) errors.Add(PickOne);
        if (hasTable)
        {
            var parts = d.Table!.Trim().Split('.');
            if (parts.Length > 3 || parts.Any(x => x.Length == 0 || x.Length > 128 || x.Any(char.IsControl)))
                errors.Add($"資料表名稱「{d.Table}」格式不正確（寫成 schema.名稱，例如 dbo.Orders）。");
        }
        if (hasSql)
        {
            if (FusionBI.Domain.Sources.SqlSafety.ReadOnlyProblem(d.Sql) is { } problem) errors.Add(problem);
            else if (FusionBI.Domain.Sources.SqlSafety.ParametersIn(d.Sql!, d.Engine).Count > 0)
                errors.Add(d.Engine == FusionBI.Domain.Sources.DatabaseEngine.Oracle ? "個人資料庫連線的查詢不支援參數（:名稱）。" : "個人資料庫連線的查詢不支援參數（@名稱）。");
        }
        return errors;
    }

    /// <summary>只檢查連線（測試連線、列出資料表時還沒選資料表或查詢）。</summary>
    public static IReadOnlyList<string> ValidateConnection(PersonalDatabase d, string? password, bool passwordKnown) =>
        Validate(new PersonalDatabase
        {
            Engine = d.Engine, Host = d.Host, Port = d.Port, Database = d.Database, User = d.User, Options = d.Options,
        }, password, passwordKnown).Where(e => e != PickOne).ToList();

    private const string PickOne = "請選擇一個資料表，或寫一段查詢。";
}

public static class UploadSource
{
    /// <summary>報表 dataset.source 用這個 id 引用上傳的資料集。</summary>
    public const string Id = "uploads";
    public const string Name = "自訂資料集（上傳的 CSV / Excel 與個人資料庫連線）";
}
