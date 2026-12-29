using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Uploads;
using FusionBI.Application.Users;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Uploads;
using FusionBI.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class TabularFileReaderTests
{
    [Fact]
    public void ReadsUtf8CsvWithQuotesAndNewlines()
    {
        var csv = "名稱,金額,備註\r\n\"台北, 信義\",1200,\"第一行\n第二行\"\r\n高雄,\"3,400\",\"他說\"\"好\"\"\"\r\n";
        var t = TabularFileReader.Read(Encoding.UTF8.GetBytes(csv), "a.csv");
        Assert.Equal("utf-8", t.Encoding);
        Assert.Equal(3, t.Rows.Count);
        Assert.Equal("台北, 信義", t.Rows[1][0]);
        Assert.Equal("第一行\n第二行", t.Rows[1][2]);
        Assert.Equal("他說\"好\"", t.Rows[2][2]);
    }

    [Fact]
    public void DetectsBig5AndSemicolonOrTab()
    {
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var big5 = Encoding.GetEncoding(950).GetBytes("地區;營收\n北區;100\n南區;80\n");
        var t = TabularFileReader.Read(big5, "a.csv");
        Assert.Equal("big5", t.Encoding);
        Assert.Equal(";", t.Delimiter);
        Assert.Equal("北區", t.Rows[1][0]);

        var tsv = TabularFileReader.Read(Encoding.UTF8.GetBytes("a\tb\n1\t2\n"), "a.tsv");
        Assert.Equal("tab", tsv.Delimiter);
        Assert.Equal("2", tsv.Rows[1][1]);
    }

    [Fact]
    public void RejectsOldExcelAndUnknownTypes()
    {
        Assert.Throws<UnsupportedFileException>(() => TabularFileReader.Read([1, 2, 3], "a.xls"));
        Assert.Throws<UnsupportedFileException>(() => TabularFileReader.Read([1, 2, 3], "a.pdf"));
    }

    /// <summary>做一個最小的 xlsx：共用字串、數字、日期格式、布林、跳過的空白列與欄。</summary>
    internal static byte[] MakeXlsx()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string rns = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Add("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"{rns}\"><sheets><sheet name=\"說明\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"資料\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Target=\"worksheets/sheet2.xml\"/></Relationships>");
            Add("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>門市</t></si><si><t>日期</t></si><si><t>營收</t></si><si><r><t>台北</t></r><r><t>店</t></r></si><si><t>啟用</t></si></sst>");
            Add("xl/styles.xml", $"<styleSheet xmlns=\"{ns}\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"yyyy/mm/dd\"/></numFmts><cellXfs count=\"3\"><xf numFmtId=\"0\"/><xf numFmtId=\"164\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>");
            Add("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>只是說明</t></is></c></row></sheetData></worksheet>");
            Add("xl/worksheets/sheet2.xml", $"<worksheet xmlns=\"{ns}\"><sheetData>" +
                "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c><c r=\"E1\" t=\"s\"><v>4</v></c></row>" +
                "<row r=\"3\"><c r=\"A3\" t=\"s\"><v>3</v></c><c r=\"B3\" s=\"1\"><v>46082</v></c><c r=\"C3\"><v>1234.5</v></c><c r=\"E3\" t=\"b\"><v>1</v></c></row>" +
                "</sheetData></worksheet>");
        }
        return ms.ToArray();
    }

    [Fact]
    public void ReadsXlsxSheetsDatesAndSharedStrings()
    {
        var t = TabularFileReader.Read(MakeXlsx(), "report.xlsx", sheet: "資料");
        Assert.Equal(new[] { "說明", "資料" }, t.Sheets.ToArray());
        Assert.Equal("資料", t.Sheet);
        Assert.Equal(new[] { "門市", "日期", "營收", null, "啟用" }, t.Rows[0].ToArray());
        Assert.Empty(t.Rows[1]); // 第 2 列是空白列
        Assert.Equal("台北店", t.Rows[2][0]);
        Assert.Equal("2026-03-01", t.Rows[2][1]);
        Assert.Equal("1234.5", t.Rows[2][2]);
        Assert.Equal("TRUE", t.Rows[2][4]);

        var first = TabularFileReader.Read(MakeXlsx(), "report.xlsx");
        Assert.Equal("說明", first.Sheet);
    }

    [Fact]
    public void DateFormatDetection()
    {
        Assert.True(TabularFileReader.IsDateFormat("yyyy/mm/dd"));
        Assert.True(TabularFileReader.IsDateFormat("[$-404]e/m/d"));
        Assert.False(TabularFileReader.IsDateFormat("#,##0.00"));
        Assert.False(TabularFileReader.IsDateFormat("0.0%"));
        Assert.False(TabularFileReader.IsDateFormat("\"day\" 0"));
    }
}

public class UploadTableTests
{
    private static RawTable Raw(params string?[][] rows) => new(rows, [], null, null, null);

    [Fact]
    public void InfersTypesAndKeepsCodesAsText()
    {
        var t = UploadTable.Build(Raw(
            ["員編", "日期", "金額", "成長", "啟用", "民國日期", "", "名稱"],
            ["0012", "2026/3/1", "1,200", "12%", "是", "115/03/01", null, "A"],
            ["0345", "2026-03-02", "$300", "-5%", "否", "115/3/2", null, "B"],
            [null, null, null, null, null, null, null, null]), 1, null);
        var types = t.Columns.ToDictionary(c => c.Name, c => c.Type);
        Assert.Equal("string", types["員編"]); // 前導 0：代碼不是數字
        Assert.Equal("date", types["日期"]);
        Assert.Equal("number", types["金額"]);
        Assert.Equal("number", types["成長"]);
        Assert.Equal("boolean", types["啟用"]);
        Assert.Equal("date", types["民國日期"]);
        Assert.Contains("欄位7", types.Keys); // 空白標題補名（空的欄位還有右邊的資料，所以保留）
        Assert.Equal(2, t.Rows.Count); // 全空的列略過
        Assert.Equal("2026-03-01", t.Rows[0]["日期"]!.GetValue<string>());
        Assert.Equal(1200, t.Rows[0]["金額"]!.GetValue<long>());
        Assert.Equal(0.12, t.Rows[0]["成長"]!.GetValue<double>(), 6);
        Assert.Equal("2026-03-02", t.Rows[1]["民國日期"]!.GetValue<string>());
        Assert.False(t.Rows[1]["啟用"]!.GetValue<bool>());
    }

    [Fact]
    public void AppliesChoicesAndReportsInvalidValues()
    {
        var raw = Raw(["a", "a", "b"], ["1", "x", "2026-01-01"], ["2", "y", "不是日期"]);
        var t = UploadTable.Build(raw, 1, [new ColumnChoice("a_2", Include: false), new ColumnChoice("b", Name: "日期", Type: "date"), new ColumnChoice("a", Name: "數量")]);
        Assert.Equal(["數量", "日期"], t.Columns.Select(c => c.Name));
        Assert.Null(t.Rows[1]["日期"]);
        Assert.Contains(t.Warnings, w => w.Contains("日期") && w.Contains("1 個"));
    }

    [Fact]
    public void HeaderRowCanBeLower()
    {
        var raw = Raw(["2026 年業績報表"], [], ["地區", "營收"], ["北", "10"]);
        Assert.Equal(3, UploadService.GuessHeaderRow(raw));
        var t = UploadTable.Build(raw, 3, null);
        Assert.Equal(["地區", "營收"], t.Columns.Select(c => c.Name));
        Assert.Single(t.Rows);
    }

    [Fact]
    public void TableNames()
    {
        Assert.Equal("sales_target", UploadService.TableNameFor(null, "Sales Target", "x.csv"));
        Assert.Equal("q1_2027", UploadService.TableNameFor(null, "業績目標", "Q1-2027.xlsx"));
        Assert.Equal("t_2027_plan", UploadService.TableNameFor("2027 plan", "x", "x.csv"));
        Assert.StartsWith("upload_", UploadService.TableNameFor(null, "目標", "目標.csv"));
    }
}

public class UploadServiceTests
{
    private sealed class MemoryStore : IUploadStore
    {
        public readonly Dictionary<string, UploadedDataset> Meta = [];
        public readonly Dictionary<string, List<JsonObject>> Data = [];
        public readonly Dictionary<string, (byte[], string)> Temp = [];
        public Task<IReadOnlyList<UploadedDataset>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<UploadedDataset>>(Meta.Values.ToList());
        public Task<UploadedDataset?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Meta.GetValueOrDefault(id));
        public Task SaveAsync(UploadedDataset d, CancellationToken ct) { Meta[d.Id] = d; return Task.CompletedTask; }
        public Task DeleteAsync(string id, CancellationToken ct) { Meta.Remove(id); Data.Remove(id); return Task.CompletedTask; }
        public Task<List<JsonObject>> ReadRowsAsync(string id, CancellationToken ct) => Task.FromResult(Data[id].Select(r => (JsonObject)r.DeepClone()).ToList());
        public Task WriteRowsAsync(string id, IReadOnlyList<JsonObject> rows, CancellationToken ct) { Data[id] = rows.ToList(); return Task.CompletedTask; }
        public Task<string> SaveTempAsync(byte[] b, string f, CancellationToken ct) { var t = Guid.NewGuid().ToString("N"); Temp[t] = (b, f); return Task.FromResult(t); }
        public Task<(byte[] Bytes, string FileName)?> ReadTempAsync(string t, CancellationToken ct) => Task.FromResult<(byte[], string)?>(Temp.TryGetValue(t, out var v) ? v : null);
        public Task DeleteTempAsync(string t, CancellationToken ct) { Temp.Remove(t); return Task.CompletedTask; }
    }

    private sealed class Who(string? id, bool admin = false) : IUserContext
    {
        public string? UserId { get; set; } = id;
        public string? DisplayName => UserId;
        public bool IsAdmin { get; set; } = admin;
    }

    private sealed class Settings(AppSettings s) : ISettingsStore
    {
        public Task<AppSettings> GetAsync(CancellationToken ct) => Task.FromResult(s);
        public Task SaveAsync(AppSettings settings, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Users : IUserStore
    {
        public Task<IReadOnlyList<AppUser>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppUser>>(
        [
            new AppUser { Id = "alice", Username = "alice", DisplayName = "Alice" },
            new AppUser { Id = "bob", Username = "bob", DisplayName = "Bob" },
            new AppUser { Id = "old", Username = "old", Disabled = true },
        ]);
        public Task SaveAllAsync(IReadOnlyList<AppUser> users, CancellationToken ct) => Task.CompletedTask;
    }

    private static (UploadService Svc, Who Who, MemoryStore Store, AppSettings Settings) Make()
    {
        var store = new MemoryStore();
        var who = new Who("alice");
        var settings = new AppSettings();
        return (new UploadService(store, new Settings(settings), new Users(), who, NullLogger<UploadService>.Instance), who, store, settings);
    }

    private static byte[] Csv(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public async Task PreviewCommitAndPermissions()
    {
        var (svc, who, _, _) = Make();
        var p = await svc.PreviewAsync(Csv("地區,營收\n北,100\n南,80\n"), "目標.csv", new UploadPreviewOptions(), default);
        Assert.Equal(2, p.TotalRows);
        Assert.Equal("number", p.Columns[1].Type);
        var ds = await svc.CommitAsync(new UploadCommit(p.Token, Name: "業績目標", TableName: "sales_target"), default);
        Assert.Equal("sales_target", ds.TableName);
        Assert.Equal(2, ds.RowCount);
        Assert.Equal("alice", ds.OwnerId);

        // 自己看得到；Bob 看不到、也讀不到
        Assert.Single((await svc.CatalogAsync(default)).Datasets);
        who.UserId = "bob";
        Assert.Empty((await svc.CatalogAsync(default)).Datasets);
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.LoadRowsAsync(ds.Id, default));

        // Alice 分享給 Bob：Bob 可以用，但不能改
        who.UserId = "alice";
        await svc.UpdateAsync(ds.Id, new UploadUpdate(null, null, null, UploadVisibility.Shared, ["bob"]), default);
        who.UserId = "bob";
        Assert.Equal(2, (await svc.LoadRowsAsync(ds.Id, default)).Count);
        Assert.Equal("分享給我", (await svc.CatalogAsync(default)).Datasets[0].Group);
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.DeleteAsync(ds.Id, default));
        Assert.False((await svc.ListAsync(default))[0].CanEdit);

        // 一般使用者不能設全體共用；管理員可以
        who.UserId = "alice";
        await Assert.ThrowsAsync<UploadAccessException>(() => svc.UpdateAsync(ds.Id, new UploadUpdate(null, null, null, UploadVisibility.Everyone, null), default));
        who.UserId = "admin"; who.IsAdmin = true;
        await svc.UpdateAsync(ds.Id, new UploadUpdate(null, null, null, UploadVisibility.Everyone, null), default);
        who.UserId = "carol"; who.IsAdmin = false;
        Assert.Equal("公開資料集", (await svc.CatalogAsync(default)).Datasets[0].Group);
    }

    [Fact]
    public async Task ReplaceAndAppend()
    {
        var (svc, _, store, _) = Make();
        var p = await svc.PreviewAsync(Csv("地區,營收\n北,100\n"), "a.csv", new UploadPreviewOptions(), default);
        var ds = await svc.CommitAsync(new UploadCommit(p.Token), default);

        var p2 = await svc.PreviewAsync(Csv("營收,地區,多的欄\n50,東,x\n"), "b.csv", new UploadPreviewOptions(), default);
        await svc.CommitAsync(new UploadCommit(p2.Token, Mode: "append", TargetId: ds.Id), default);
        var rows = store.Data[ds.Id];
        Assert.Equal(2, rows.Count);
        Assert.Equal("東", rows[1]["地區"]!.GetValue<string>());
        Assert.Equal(50, rows[1]["營收"]!.GetValue<long>());
        Assert.False(rows[1].ContainsKey("多的欄"));

        var p3 = await svc.PreviewAsync(Csv("x,y\n1,2\n3,4\n5,6\n"), "c.csv", new UploadPreviewOptions(), default);
        var replaced = await svc.CommitAsync(new UploadCommit(p3.Token, Mode: "replace", TargetId: ds.Id), default);
        Assert.Equal(3, replaced.RowCount);
        Assert.Equal(["x", "y"], replaced.Columns.Select(c => c.Name));

        var p4 = await svc.PreviewAsync(Csv("完全,不同\n1,2\n"), "d.csv", new UploadPreviewOptions(), default);
        await Assert.ThrowsAsync<UploadRuleException>(() => svc.CommitAsync(new UploadCommit(p4.Token, Mode: "append", TargetId: ds.Id), default));
    }

    [Fact]
    public async Task EnforcesSizeAndQuota()
    {
        var (svc, _, _, settings) = Make();
        settings.General.UploadMaxFileMb = 1;
        await Assert.ThrowsAsync<UploadRuleException>(() => svc.PreviewAsync(new byte[2 * 1024 * 1024], "big.csv", new UploadPreviewOptions(), default));

        settings.General.UploadMaxFileMb = 50;
        settings.General.UploadQuotaMbPerUser = 0;
        var p = await svc.PreviewAsync(Csv("a\n1\n"), "a.csv", new UploadPreviewOptions(), default);
        await Assert.ThrowsAsync<UploadRuleException>(() => svc.CommitAsync(new UploadCommit(p.Token), default));
    }

    [Fact]
    public async Task ShareTargetsExcludeMeAndDisabled()
    {
        var (svc, _, _, _) = Make();
        var targets = await svc.ShareTargetsAsync(default);
        Assert.Equal(["bob"], targets.Select(t => t.Id));
    }

    [Fact]
    public async Task ExcelEndToEnd()
    {
        var (svc, _, _, _) = Make();
        var p = await svc.PreviewAsync(TabularFileReaderTests.MakeXlsx(), "門市.xlsx", new UploadPreviewOptions(Sheet: "資料"), default);
        Assert.Equal(new[] { "說明", "資料" }, p.Sheets.ToArray());
        Assert.Equal(1, p.TotalRows);
        Assert.Equal("date", p.Columns.First(c => c.Name == "日期").Type);
        Assert.Equal("boolean", p.Columns.First(c => c.Name == "啟用").Type);
        var ds = await svc.CommitAsync(new UploadCommit(p.Token, Sheet: "資料"), default);
        Assert.Equal("資料", ds.Sheet);
        Assert.Equal("門市", ds.Name);
    }
}
