using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Application.Uploads;
using FusionBI.Application.Users;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;
using FusionBI.Domain.Uploads;
using FusionBI.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

/// <summary>個人資料庫連線：規則、密碼沿用與保密、分享一層、即時查詢。</summary>
public class PersonalDatabaseTests
{
    private sealed class MemoryStore : IUploadStore
    {
        public readonly Dictionary<string, UploadedDataset> Meta = [];
        public Task<IReadOnlyList<UploadedDataset>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UploadedDataset>>(Meta.Values.ToList());
        public Task<UploadedDataset?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Meta.GetValueOrDefault(id));
        public Task SaveAsync(UploadedDataset d, CancellationToken ct) { Meta[d.Id] = d; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken ct) { Meta.Remove(id); return Task.CompletedTask; }
        public Task<List<JsonObject>> ReadRowsAsync(string id, CancellationToken ct) => throw new FileNotFoundException();
        public Task WriteRowsAsync(string id, IReadOnlyList<JsonObject> rows, CancellationToken ct) => Task.CompletedTask;
        public Task<string> SaveTempAsync(byte[] b, string f, CancellationToken ct) => Task.FromResult("t");
        public Task<(byte[] Bytes, string FileName)?> ReadTempAsync(string t, CancellationToken ct) => Task.FromResult<(byte[], string)?>(null);
        public Task DeleteTempAsync(string t, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Secrets : IUploadSecretStore
    {
        public readonly Dictionary<string, string> Values = [];
        public Task<string?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Values.GetValueOrDefault(id));
        public Task SaveAsync(string id, string? secret, CancellationToken ct)
        {
            if (secret is null) Values.Remove(id); else Values[id] = secret;
            return Task.CompletedTask;
        }
    }

    /// <summary>假的資料庫：記下每次用的連線設定，回傳固定的兩列。</summary>
    private sealed class FakeDb : IPersonalDatabaseClient
    {
        public readonly List<DatabaseSourceSettings> Calls = [];
        public string? FailWith;
        private IReadOnlyList<JsonObject> Rows()
        {
            if (FailWith is { } msg) throw new InvalidOperationException(msg);
            return [new JsonObject { ["區域"] = "北區", ["金額"] = 1200, ["日期"] = "2027-01-01T00:00:00" }, new JsonObject { ["區域"] = "南區", ["金額"] = 800, ["日期"] = "2027-01-02T00:00:00" }];
        }
        public Task<IReadOnlyList<DatabaseObject>> ListObjectsAsync(DatabaseSourceSettings s, CancellationToken ct)
        {
            Calls.Add(s); Rows();
            return Task.FromResult<IReadOnlyList<DatabaseObject>>([new("dbo", "Orders", "TABLE")]);
        }
        public Task<DatabasePreview> PreviewAsync(DatabaseSourceSettings s, int maxRows, CancellationToken ct)
        {
            Calls.Add(s);
            return Task.FromResult(new DatabasePreview([new("區域", "string")], Rows(), false, 1));
        }
        public Task<IReadOnlyList<JsonObject>> FetchAsync(DatabaseSourceSettings s, CancellationToken ct) { Calls.Add(s); return Task.FromResult(Rows()); }
    }

    private sealed class Who(string? id, bool admin = false) : IUserContext
    {
        public string? UserId { get; set; } = id;
        public string? DisplayName => UserId;
        public bool IsAdmin { get; set; } = admin;
    }

    private sealed class SettingsStore(AppSettings s) : ISettingsStore
    {
        public Task<AppSettings> GetAsync(CancellationToken ct) => Task.FromResult(s);
        public Task SaveAsync(AppSettings settings, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Users : IUserStore
    {
        public Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppUser>>(
            [new AppUser { Id = "alice", Username = "alice" }, new AppUser { Id = "bob", Username = "bob" }, new AppUser { Id = "carol", Username = "carol" }]);
        public Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct) => Task.CompletedTask;
    }

    private static (UploadService Svc, Who Who, MemoryStore Store, Secrets Secrets, FakeDb Db, AppSettings Settings) Make()
    {
        var store = new MemoryStore();
        var secrets = new Secrets();
        var db = new FakeDb();
        var who = new Who("alice");
        var settings = new AppSettings();
        var svc = new UploadService(store, new SettingsStore(settings), new Users(), who, NullLogger<UploadService>.Instance, db, secrets);
        return (svc, who, store, secrets, db, settings);
    }

    private static PersonalDbInput Conn(string? password = "pw-1", string? table = "dbo.Orders", string? sql = null, string host = "db.unit.local", string user = "alice_ro") =>
        new(DatabaseEngine.SqlServer, host, null, "Sales", user, password, null, table, sql);

    [Fact]
    public async Task Create_stores_password_separately_and_never_in_the_dataset()
    {
        var (svc, _, store, secrets, db, _) = Make();
        var ds = await svc.DbCreateAsync(new PersonalDbCreate(Conn(), "北區訂單", null, null), CancellationToken.None);

        Assert.Equal("pw-1", secrets.Values[ds.Id]);
        Assert.True(ds.Database!.HasPassword);
        Assert.Equal(2, ds.RowCount);
        Assert.Equal(0, ds.SourceBytes); // 不佔上傳空間
        Assert.Equal("number", ds.Columns.Single(c => c.Name == "金額").Type);
        // 存下來和傳到前端的 JSON 都沒有密碼
        var json = JsonSerializer.Serialize(store.Meta[ds.Id], FusionJson.Options);
        Assert.DoesNotContain("pw-1", json);
        Assert.Equal("pw-1", db.Calls.Last().Password);
        Assert.Equal("dbo.Orders", db.Calls.Last().Tables.Single().Name);
    }

    [Fact]
    public async Task Rows_are_queried_live_with_the_owners_credentials_for_shared_users()
    {
        var (svc, who, _, _, db, _) = Make();
        var ds = await svc.DbCreateAsync(new PersonalDbCreate(Conn(), "北區訂單", null, null, UploadVisibility.Shared, ["bob"]), CancellationToken.None);
        db.Calls.Clear();

        who.UserId = "bob";
        var rows = await svc.LoadRowsAsync(ds.Id, CancellationToken.None);
        Assert.Equal(2, rows.Count);
        Assert.Equal("alice_ro", db.Calls.Single().User);
        Assert.Equal("pw-1", db.Calls.Single().Password);

        // 被分享的人看不到連線資訊，也不能修改或再分享
        var seen = (await svc.ListAsync(CancellationToken.None)).Single();
        Assert.False(seen.CanEdit);
        Assert.Equal("", seen.Dataset.Database!.Host);
        Assert.Equal("", seen.Dataset.Database.User);
        Assert.Equal("", seen.Dataset.Database.Table);
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.UpdateAsync(ds.Id, new UploadUpdate(null, null, null, UploadVisibility.Shared, ["bob", "carol"]), CancellationToken.None));
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.DbUpdateAsync(ds.Id, Conn(), CancellationToken.None));

        // 沒有分享的人不能用
        who.UserId = "carol";
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.LoadRowsAsync(ds.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Password_can_be_reused_only_for_the_same_connection_and_own_datasets()
    {
        var (svc, who, _, secrets, db, _) = Make();
        var first = await svc.DbCreateAsync(new PersonalDbCreate(Conn(), "訂單", null, null), CancellationToken.None);

        // 編輯：只改查詢、密碼留空 → 沿用
        var updated = await svc.DbUpdateAsync(first.Id, Conn(password: null, table: null, sql: "SELECT region, SUM(amount) AS amount FROM dbo.Orders GROUP BY region"), CancellationToken.None);
        Assert.Null(updated.Database!.Table);
        Assert.Equal("pw-1", db.Calls.Last().Password);
        Assert.Equal(PersonalDatabaseRules.QueryName, db.Calls.Last().Queries.Single().Name);

        // 換了主機，密碼留空 → 要重新輸入
        var ex = await Assert.ThrowsAsync<UploadRuleException>(() => svc.DbUpdateAsync(first.Id, Conn(password: null, host: "other.unit.local"), CancellationToken.None));
        Assert.Contains("請填寫密碼", ex.Message);

        // 新增時沿用自己另一個資料集的連線
        var second = await svc.DbCreateAsync(new PersonalDbCreate(Conn(password: null, table: "dbo.Customers") with { From = first.Id }, "客戶", null, null), CancellationToken.None);
        Assert.Equal("pw-1", secrets.Values[second.Id]);
        Assert.Single(await svc.DbConnectionsAsync(CancellationToken.None));

        // 管理員也不能沿用別人的密碼
        who.UserId = "admin"; who.IsAdmin = true;
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.DbPreviewAsync(Conn(password: null) with { From = first.Id }, null, CancellationToken.None));

        // 刪除資料集時密碼一起刪
        who.UserId = "alice"; who.IsAdmin = false;
        await svc.DeleteAsync(second.Id, CancellationToken.None);
        Assert.False(secrets.Values.ContainsKey(second.Id));
    }

    [Theory]
    [InlineData("", "pw", "dbo.T", null, "帳號")]                                         // 不能用 Windows 驗證
    [InlineData("u", "${DB_PASSWORD}", "dbo.T", null, "環境變數")]                        // 不能讀伺服器的環境變數
    [InlineData("u", "pw", null, "DELETE FROM dbo.T", "SELECT")]                          // 只能讀
    [InlineData("u", "pw", null, "SELECT * FROM dbo.T WHERE id = @id", "參數")]
    [InlineData("u", "pw", "dbo.T", "SELECT 1", "只能選一個")]
    [InlineData("u", "pw", null, null, "請選擇一個資料表")]
    public void Rules_reject_unsafe_connections(string user, string password, string? table, string? sql, string expected)
    {
        var d = new PersonalDbInput(DatabaseEngine.SqlServer, "db.unit.local", null, null, user, password, null, table, sql).ToModel();
        Assert.Contains(PersonalDatabaseRules.Validate(d, password, false), e => e.Contains(expected));
    }

    [Theory]
    [InlineData("Encrypt=True;TrustServerCertificate=True", true)]
    [InlineData("ApplicationIntent=ReadOnly", true)]
    [InlineData("Integrated Security=True", false)]          // 會變成伺服器的 Windows 身分
    [InlineData("Authentication=ActiveDirectoryDefault", false)] // 會用伺服器的受控識別
    [InlineData("AttachDbFilename=C:\\x.mdf", false)]
    public void Only_safe_connection_options_are_allowed(string options, bool ok)
    {
        var d = new PersonalDatabase { Engine = DatabaseEngine.SqlServer, Host = "h", User = "u", Options = options };
        Assert.Equal(ok, PersonalDatabaseRules.ValidateConnection(d, "pw", false).Count == 0);
    }

    [Fact]
    public async Task Admin_switch_turns_the_feature_off_including_existing_datasets()
    {
        var (svc, _, _, _, db, settings) = Make();
        var ds = await svc.DbCreateAsync(new PersonalDbCreate(Conn(), "訂單", null, null), CancellationToken.None);
        settings.General.AllowPersonalDatabases = false;
        db.Calls.Clear();
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.LoadRowsAsync(ds.Id, CancellationToken.None));
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.DbObjectsAsync(Conn(), null, CancellationToken.None));
        Assert.Empty(db.Calls);
    }

    [Fact]
    public async Task Connection_errors_become_readable_messages()
    {
        var (svc, _, _, _, db, _) = Make();
        db.FailWith = "Login failed for user 'alice_ro'.";
        var ex = await Assert.ThrowsAsync<UploadRuleException>(() => svc.DbObjectsAsync(Conn(), null, CancellationToken.None));
        Assert.Contains("Login failed", ex.Message);
    }
}
