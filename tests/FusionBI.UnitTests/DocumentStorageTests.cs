using FusionBI.Domain.Reports;
using FusionBI.Domain.Users;
using FusionBI.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public sealed class DocumentStorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fb-docs-" + Guid.NewGuid().ToString("N"));

    public DocumentStorageTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private SqlDocumentStorage Sqlite(string file = "t.db") =>
        new(DatabaseConfigLoader.Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, $"Data Source={file}", "test"), _dir));

    private async Task<IDocumentStorage> Create(string provider)
    {
        if (provider == "file") return new FileDocumentStorage(Path.Combine(_dir, "files"));
        var s = Sqlite();
        await s.EnsureSchemaAsync(default);
        await s.EnsureSchemaAsync(default); // 可以重複執行
        return s;
    }

    [Theory]
    [InlineData("file")]
    [InlineData("sqlite")]
    public async Task CrudAndStamp(string provider)
    {
        var docs = await Create(provider);
        Assert.Null(await docs.GetAsync(DocKinds.Report, "a", default));
        Assert.Null(await docs.StampAsync(DocKinds.Report, "a", default));

        await docs.PutAsync(DocKinds.Report, "b", "{\"x\":\"二\"}", default);
        await docs.PutAsync(DocKinds.Report, "a", "{\"x\":1}", default);
        var first = await docs.StampAsync(DocKinds.Report, "a", default);
        await Task.Delay(20);
        await docs.PutAsync(DocKinds.Report, "a", "{\"x\":2}", default);

        var a = await docs.GetAsync(DocKinds.Report, "a", default);
        Assert.Equal("{\"x\":2}", a!.Content);
        Assert.True(a.UpdatedAt > first);
        Assert.Equal("a,b", string.Join(",", (await docs.ListAsync(DocKinds.Report, default)).Select(d => d.Id).Order()));
        Assert.Equal("{\"x\":\"二\"}", (await docs.GetAsync(DocKinds.Report, "b", default))!.Content);
        Assert.Empty(await docs.ListAsync(DocKinds.Snapshot, default));

        Assert.True(await docs.DeleteAsync(DocKinds.Report, "a", default));
        Assert.False(await docs.DeleteAsync(DocKinds.Report, "a", default));
        Assert.Single(await docs.ListAsync(DocKinds.Report, default));
    }

    [Fact]
    public async Task FileLayoutMatchesOldDataFolder()
    {
        var files = new FileDocumentStorage(_dir);
        await files.PutAsync(DocKinds.Settings, DocKinds.Main, "{}", default);
        await files.PutAsync(DocKinds.Users, DocKinds.Main, "[]", default);
        await files.PutAsync(DocKinds.Report, "sales", "{}", default);
        await files.PutAsync(DocKinds.Snapshot, "sales", "{}", default);
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "users.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "reports", "sales.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "snapshots", "sales.json")));
        // 不安全的 id 會被換成安全檔名，不會寫到資料夾外面
        await files.PutAsync(DocKinds.Report, "../evil", "{}", default);
        Assert.False(File.Exists(Path.Combine(_dir, "evil.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "reports", "_evil.json")));
    }

    [Fact]
    public async Task InitializerImportsExistingFolderIntoEmptyDatabaseOnce()
    {
        var files = new FileDocumentStorage(_dir);
        await files.PutAsync(DocKinds.Settings, DocKinds.Main, "{\"s\":1}", default);
        await files.PutAsync(DocKinds.Report, "r1", "{}", default);
        await files.PutAsync(DocKinds.Catalog, "src", "{}", default); // 快取不搬

        var db = Sqlite();
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.Equal(2, await db.CountAsync(default));
        Assert.Equal("{\"s\":1}", (await db.GetAsync(DocKinds.Settings, DocKinds.Main, default))!.Content);

        // 已經有資料：不會再匯入覆蓋
        await files.PutAsync(DocKinds.Report, "r2", "{}", default);
        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance);
        Assert.Equal(2, await db.CountAsync(default));
        Assert.True(File.Exists(Path.Combine(_dir, "fusionbi.db")) || File.Exists(Path.Combine(_dir, "t.db")));
    }

    [Fact]
    public async Task StoresWorkOnSqlite()
    {
        var db = Sqlite();
        await db.EnsureSchemaAsync(default);

        var users = new UserStore(db);
        Assert.Empty(await users.ListAsync(default));
        await users.SaveAllAsync([new AppUser { Id = "u1", Username = "amy", Role = UserRole.Admin }], default);
        Assert.Equal("amy", Assert.Single(await users.ListAsync(default)).Username);

        // 另一台伺服器（另一個 UserStore）改了資料：時間戳改變，會重新讀取
        await Task.Delay(20);
        await new UserStore(db).SaveAllAsync([new AppUser { Id = "u1", Username = "amy2" }], default);
        Assert.Equal("amy2", Assert.Single(await users.ListAsync(default)).Username);

        var reports = new ReportRepository(db, NullLogger<ReportRepository>.Instance);
        var spec = new ReportSpec { Id = "sales", Title = "銷售" };
        spec.Pages.Add(new ReportPage { Id = "p1", Name = "第一頁" });
        await reports.SaveAsync(spec, default);
        var summary = Assert.Single(await reports.ListAsync(default));
        Assert.Equal("銷售", summary.Title);
        Assert.Equal(1, summary.PageCount);
        Assert.Equal("銷售", (await reports.GetAsync("sales", default))!.Title);
        Assert.Null(await reports.GetAsync("../x", default));
        Assert.True(await reports.DeleteAsync("sales", default));

        // 資料庫 → 資料夾（DocumentCopier 可以在任兩種儲存之間複製）
        await new ModelStore(db).SaveAsync(new Domain.Modeling.SemanticModel(), default);
        var back = new FileDocumentStorage(Path.Combine(_dir, "back"));
        Assert.Equal(2, await DocumentCopier.CopyAllAsync(db, back, default));
        Assert.True(File.Exists(Path.Combine(_dir, "back", "model.json")));
    }

    [Fact]
    public async Task MovingToAnotherDatabaseCopiesAndVerifiesEverything()
    {
        var from = Sqlite();
        await from.EnsureSchemaAsync(default);
        await from.PutAsync(DocKinds.Report, "sales", "{\"title\":\"營收\"}", default);
        await from.PutAsync(DocKinds.Report, "ops", "{\"title\":\"營運\"}", default);
        await from.PutAsync(DocKinds.Users, DocKinds.Main, "[{\"username\":\"admin\"}]", default);
        await from.PutAsync(DocKinds.Catalog, "cache", "{}", default); // 目錄快取可以重建，不搬

        // 目標還沒有資料表：回報 null（不會建立任何東西）
        Assert.Null(await DatabaseConfigLoader.ExistingDocumentsAsync(DatabaseProvider.Sqlite, "Data Source=target.db", _dir, default));

        var to = Sqlite("target.db");
        await to.EnsureSchemaAsync(default);
        var r = await DocumentCopier.CopyAndVerifyAsync(from, to, default);
        Assert.Equal(3, r.Copied);
        Assert.Empty(r.Mismatched);
        Assert.Equal(2, r.PerKind[DocKinds.Report]);
        Assert.Equal("{\"title\":\"營收\"}", (await to.GetAsync(DocKinds.Report, "sales", default))!.Content);
        Assert.Null(await to.GetAsync(DocKinds.Catalog, "cache", default));
        Assert.Equal(3, await DatabaseConfigLoader.ExistingDocumentsAsync(DatabaseProvider.Sqlite, "Data Source=target.db", _dir, default));
        Assert.Equal(2, (await DocumentCopier.CountAsync(to, default))[DocKinds.Report]);
    }

    [Fact]
    public void ConfigPriorityAndMasking()
    {
        // 預設：資料夾中的 SQLite
        var empty = new ConfigurationBuilder().Build();
        var def = DatabaseConfigLoader.Load(empty, _dir);
        Assert.Equal(DatabaseProvider.Sqlite, def.Provider);
        Assert.Equal("default", def.Source);
        Assert.Contains(Path.Combine(_dir, "fusionbi.db"), def.ConnectionString);

        var appsettings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "sqlite",
        }).Build();
        var fromSettings = DatabaseConfigLoader.Load(appsettings, _dir);
        Assert.Equal(DatabaseProvider.Sqlite, fromSettings.Provider);
        Assert.Equal("appsettings", fromSettings.Source);
        Assert.Contains(Path.Combine(_dir, "fusionbi.db"), fromSettings.ConnectionString);

        DatabaseConfigLoader.Save(_dir, DatabaseProvider.SqlServer, "Server=db;Database=FusionBI;User Id=sa;Password=Secret!1;");
        var fromFile = DatabaseConfigLoader.Load(appsettings, _dir);
        Assert.Equal(DatabaseProvider.SqlServer, fromFile.Provider);
        Assert.Equal("file", fromFile.Source);
        var masked = DatabaseConfigLoader.Mask(fromFile);
        Assert.DoesNotContain("Secret!1", masked);
        Assert.Contains("********", masked);

        // SQL Server 預設放在專案名稱的 schema；沒寫 schema 的舊設定也一樣
        Assert.Equal("fusionbi", fromFile.Schema);
        DatabaseConfigLoader.Save(_dir, DatabaseProvider.SqlServer, "Server=db;Database=Shared;", "  bi_report ");
        Assert.Equal("bi_report", DatabaseConfigLoader.Load(empty, _dir).Schema);
        Assert.Contains("\"schema\": \"bi_report\"", File.ReadAllText(Path.Combine(_dir, DatabaseConfigLoader.FileName)));
        Assert.Equal("fusionbi", DatabaseConfigLoader.NormalizeSchema(" "));
        Assert.Equal("dbo", DatabaseConfigLoader.NormalizeSchema("dbo"));
        foreach (var bad in new[] { "a]; DROP TABLE x;--", "1abc", "fusion-bi", "報表" })
            Assert.Throws<ArgumentException>(() => DatabaseConfigLoader.NormalizeSchema(bad));
        // SQLite 不寫 schema
        DatabaseConfigLoader.Save(_dir, DatabaseProvider.Sqlite, "");
        Assert.DoesNotContain("schema", File.ReadAllText(Path.Combine(_dir, DatabaseConfigLoader.FileName)));

        // 舊版的資料夾模式（provider = file）已移除：改用預設的 SQLite
        File.WriteAllText(Path.Combine(_dir, DatabaseConfigLoader.FileName), "{\"provider\":\"file\",\"connectionString\":\"\"}");
        var legacy = DatabaseConfigLoader.Load(empty, _dir);
        Assert.Equal(DatabaseProvider.Sqlite, legacy.Provider);
        Assert.Contains(Path.Combine(_dir, "fusionbi.db"), legacy.ConnectionString);
    }

    [Fact]
    public async Task SqliteTestReportsMissingFolder()
    {
        var bad = await DatabaseConfigLoader.TestAsync(DatabaseProvider.Sqlite, "Data Source=/no/such/folder/x.db", _dir, default);
        Assert.False(bad.Ok);
        var ok = await DatabaseConfigLoader.TestAsync(DatabaseProvider.Sqlite, "", _dir, default);
        Assert.True(ok.Ok);
    }

    [Fact]
    public async Task RemovedToolboxSampleIsCleanedUpOnStartup()
    {
        var samples = Path.Combine(_dir, "samples", "reports");
        Directory.CreateDirectory(samples);
        var current = "{\"id\":\"demo\",\"datasets\":[{\"name\":\"o\",\"source\":\"demo-sales\",\"tool\":\"orders\"}]}";
        await File.WriteAllTextAsync(Path.Combine(samples, "demo.json"), current);
        var db = Sqlite();
        await db.EnsureSchemaAsync(default);
        // 舊版範例（被當成使用者改過，平常不會覆蓋）還在用 demo-toolbox
        await db.PutAsync(DocKinds.Report, "demo", "{\"id\":\"demo\",\"datasets\":[{\"name\":\"o\",\"source\": \"demo-toolbox\",\"tool\":\"get_orders\"}]}", default);
        await db.PutAsync(DocKinds.Meta, "sample-reports", "{\"version\":2,\"reports\":{\"demo\":\"edited\"}}", default);
        // 使用者自己的報表：不動
        await db.PutAsync(DocKinds.Report, "mine", "{\"source\":\"demo-toolbox\"}", default);
        await db.PutAsync(DocKinds.Model, DocKinds.Main, """
            {"relationships":[
              {"from":{"source":"demo-toolbox","dataset":"get_orders","field":"product_id"},"to":{"source":"demo-toolbox","dataset":"list_products","field":"product_id"}},
              {"from":{"source":"demo-toolbox","dataset":"sales_by_month","field":"m"},"to":{"source":"demo-sales","dataset":"orders","field":"m"}}],
             "datasets":[
              {"source":"demo-toolbox","dataset":"get_orders","description":"舊","sampleArgs":{"start_date":"2026-01-01"}},
              {"source":"demo-sales","dataset":"products","description":"已經有了"},
              {"source":"demo-toolbox","dataset":"list_products","description":"重複"},
              {"source":"demo-toolbox","dataset":"sales_by_month"}]}
            """, default);

        await DatabaseInitializer.InitializeAsync(db, _dir, NullLogger.Instance, default);

        Assert.Equal(current, (await db.GetAsync(DocKinds.Report, "demo", default))!.Content);
        Assert.Equal("{\"source\":\"demo-toolbox\"}", (await db.GetAsync(DocKinds.Report, "mine", default))!.Content);
        var model = System.Text.Json.Nodes.JsonNode.Parse((await db.GetAsync(DocKinds.Model, DocKinds.Main, default))!.Content)!;
        Assert.DoesNotContain("demo-toolbox", model.ToJsonString());
        var rel = Assert.Single(model["relationships"]!.AsArray());
        Assert.Equal(("orders", "products"), ((string)rel!["from"]!["dataset"]!, (string)rel["to"]!["dataset"]!));
        var datasets = model["datasets"]!.AsArray();
        Assert.Equal("orders:舊,products:已經有了", string.Join(",", datasets.Select(d => $"{d!["dataset"]}:{d["description"]}")));
        Assert.Null(datasets[0]!["sampleArgs"]);
    }

    [Fact]
    public async Task SampleReportsAreListedAndCanBeRestored()
    {
        var samples = Path.Combine(_dir, "samples", "reports");
        Directory.CreateDirectory(samples);
        var original = "{\"id\":\"demo\",\"title\":\"示範\",\"description\":\"說明\",\"pages\":[{\"id\":\"p1\",\"name\":\"頁\",\"widgets\":[]}]}";
        await File.WriteAllTextAsync(Path.Combine(samples, "demo.json"), original);
        var db = Sqlite();
        await db.EnsureSchemaAsync(default);
        await DatabaseInitializer.SeedSampleReportsAsync(db, _dir, NullLogger.Instance, default);
        var service = new SampleReports(db, Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataDirectory = _dir }));

        var info = Assert.Single(await service.ListAsync(default));
        Assert.Equal(("demo", "示範", 1, true, false), (info.Id, info.Title, info.PageCount, info.Exists, info.Edited));

        // 有人改過 → 標成已修改；還原後回到內建版本
        await db.PutAsync(DocKinds.Report, "demo", original.Replace("示範", "改過"), default);
        Assert.True(Assert.Single(await service.ListAsync(default)).Edited);
        Assert.True(await service.RestoreAsync("demo", default));
        Assert.Equal(original, (await db.GetAsync(DocKinds.Report, "demo", default))!.Content);
        Assert.False(Assert.Single(await service.ListAsync(default)).Edited);

        // 刪掉 → 卡片還在（可以還原）；還原後下次更新範例照常（沒有被當成使用者改過）
        await db.DeleteAsync(DocKinds.Report, "demo", default);
        Assert.False(Assert.Single(await service.ListAsync(default)).Exists);
        Assert.True(await service.RestoreAsync("demo", default));
        var v2 = original.Replace("說明", "新版說明");
        await File.WriteAllTextAsync(Path.Combine(samples, "demo.json"), v2);
        await DatabaseInitializer.SeedSampleReportsAsync(db, _dir, NullLogger.Instance, default);
        Assert.Equal(v2, (await db.GetAsync(DocKinds.Report, "demo", default))!.Content);

        Assert.True(service.IsSample("demo"));
        Assert.False(service.IsSample("demo-copy"));
        Assert.False(await service.RestoreAsync("missing", default));
        Assert.False(await service.RestoreAsync("../x", default));
    }

    [Fact]
    public async Task SampleReportsUpdateOnlyWhenTheUserHasNotEditedThem()
    {
        var samples = Path.Combine(_dir, "samples", "reports");
        Directory.CreateDirectory(samples);
        var file = Path.Combine(samples, "demo.json");
        var db = Sqlite();
        await db.EnsureSchemaAsync(default);
        async Task Seed() => await DatabaseInitializer.SeedSampleReportsAsync(db, _dir, NullLogger.Instance, default);
        async Task<string?> Report(string id = "demo") => (await db.GetAsync(DocKinds.Report, id, default))?.Content;

        // 第一次：放進資料庫
        await File.WriteAllTextAsync(file, "{\"v\":1}");
        await Seed();
        Assert.Equal("{\"v\":1}", await Report());

        // 新版本的範例改了，資料庫那份沒被改過 → 換成新版
        await File.WriteAllTextAsync(file, "{\"v\":2}");
        await Seed();
        Assert.Equal("{\"v\":2}", await Report());

        // 使用者改過 → 新版本的範例不覆蓋
        await db.PutAsync(DocKinds.Report, "demo", "{\"mine\":true}", default);
        await File.WriteAllTextAsync(file, "{\"v\":3}");
        await Seed();
        Assert.Equal("{\"mine\":true}", await Report());

        // 使用者刪掉 → 不會再出現
        await db.DeleteAsync(DocKinds.Report, "demo", default);
        await Seed();
        Assert.Null(await Report());

        // 舊格式（只有 id）：內容不是已知的舊版範例 → 視為改過，不覆蓋
        await db.PutAsync(DocKinds.Meta, "sample-reports", "[\"other\"]", default);
        await db.PutAsync(DocKinds.Report, "other", "{\"unknown\":1}", default);
        await File.WriteAllTextAsync(Path.Combine(samples, "other.json"), "{\"v\":9}");
        await Seed();
        Assert.Equal("{\"unknown\":1}", await Report("other"));
        Assert.StartsWith("{", (await db.GetAsync(DocKinds.Meta, "sample-reports", default))!.Content);
        // 之後的新版範例也不覆蓋（不會把改過的內容當成基準）
        await File.WriteAllTextAsync(Path.Combine(samples, "other.json"), "{\"v\":10}");
        await Seed();
        Assert.Equal("{\"unknown\":1}", await Report("other"));
        Assert.Contains("\"version\":2", (await db.GetAsync(DocKinds.Meta, "sample-reports", default))!.Content);

        // 沒有版本號的指紋紀錄（中間一版的格式）：指紋是使用者改過的內容 → 不信任，不覆蓋
        static string H(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)));
        await db.PutAsync(DocKinds.Report, "other", "{\"edited\":2}", default);
        await db.PutAsync(DocKinds.Meta, "sample-reports", $"{{\"other\":\"{H("{\"edited\":2}")}\"}}", default);
        await File.WriteAllTextAsync(Path.Combine(samples, "other.json"), "{\"v\":11}");
        await Seed();
        Assert.Equal("{\"edited\":2}", await Report("other"));

        // 第一次看到、但資料庫已經有同 id 的報表（以前從 data/reports 匯入）且不是已知的範例 → 使用者的報表，不覆蓋
        await db.PutAsync(DocKinds.Report, "mine", "{\"user\":1}", default);
        await File.WriteAllTextAsync(Path.Combine(samples, "mine.json"), "{\"sample\":1}");
        await Seed();
        Assert.Equal("{\"user\":1}", await Report("mine"));
        await File.WriteAllTextAsync(Path.Combine(samples, "mine.json"), "{\"sample\":2}");
        await Seed();
        Assert.Equal("{\"user\":1}", await Report("mine"));
    }
}
