using System.Data;
using System.Data.Common;
using System.Text.Json.Nodes;
using FusionBI.Application.Settings;
using FusionBI.Domain.Modeling;
using FusionBI.Domain.Sources;
using FusionBI.Infrastructure.Connectors;
using Microsoft.Extensions.Logging.Abstractions;

namespace FusionBI.UnitTests;

public class DatabaseSourceTests
{
    // ── 唯讀檢查 ──

    [Fact]
    public void Only_single_read_only_selects_are_allowed()
    {
        foreach (var ok in new[]
        {
            "SELECT * FROM dbo.Orders",
            "  select a, b from t where note = 'DELETE me; DROP TABLE x' -- 註解裡的 DROP 不算\n order by a",
            "WITH m AS (SELECT region, SUM(amount) AS amt FROM sales GROUP BY region) SELECT * FROM m;",
            "SELECT [Update], \"Delete\" FROM t /* EXEC 也只是註解 */",
            "SELECT update_time, created_by FROM audit",
        })
            Assert.Null(SqlSafety.ReadOnlyProblem(ok));

        foreach (var (bad, word) in new[]
        {
            ("INSERT INTO t VALUES (1)", "SELECT 或 WITH"),
            ("SELECT 1; DROP TABLE t", "一個查詢"),
            ("SELECT * INTO backup_t FROM t", "INTO"),
            ("WITH x AS (SELECT id FROM t) DELETE FROM t WHERE id IN (SELECT id FROM x)", "DELETE"),
            ("SELECT * FROM t FOR UPDATE", "UPDATE"),
            ("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=x', 'SELECT 1')", "OPENROWSET"),
            ("SELECT DBMS_PIPE.RECEIVE_MESSAGE('a', 10) FROM dual", "DBMS_PIPE"),
            ("SELECT 'unterminated FROM t", "沒結束"),
            ("EXEC sp_who", "SELECT 或 WITH"),
            ("", "空白"),
        })
        {
            var problem = SqlSafety.ReadOnlyProblem(bad);
            Assert.Equal((bad, true), (bad, problem?.Contains(word, StringComparison.OrdinalIgnoreCase) == true));
        }
    }

    [Fact]
    public void Parameters_are_found_outside_strings_and_comments()
    {
        Assert.Equal(new[] { "start_date", "region" },
            SqlSafety.ParametersIn("SELECT @@ROWCOUNT, '@not_me' FROM t WHERE d >= @start_date AND r = @region -- @comment", DatabaseEngine.SqlServer).ToArray());
        Assert.Equal(new[] { "p_from" },
            SqlSafety.ParametersIn("SELECT TO_CHAR(d, 'HH24:MI') FROM t WHERE d >= :p_from", DatabaseEngine.Oracle).ToArray());
    }

    [Fact]
    public void Settings_are_validated_before_saving()
    {
        var s = new DatabaseSourceSettings
        {
            Engine = DatabaseEngine.Oracle, Host = "", MaxRows = 0,
            Tables = [new DatabaseTable { Name = "SALES.ORDERS" }, new DatabaseTable { Name = "sales.orders" }],
            Queries =
            [
                new DatabaseQuery { Name = "Monthly", Sql = "SELECT * FROM t WHERE d >= :p_from AND r = :region", Parameters = [new() { Name = "p_from", Type = DatabaseParameterType.Date, Default = "not-a-date" }, new() { Name = "unused" }] },
                new DatabaseQuery { Name = "wipe", Sql = "DELETE FROM t" },
            ],
        };
        var errors = DatabaseSourceValidator.Validate(s);
        string[] expected = ["主機", "服務名稱", "帳號", "最多取回列數", "重複", "識別碼只能用小寫", "預設值", "沒有設定的參數：region", "unused 沒有在 SQL 中使用", "查詢「wipe」"];
        foreach (var e in expected) Assert.Contains(errors, x => x.Contains(e));

        var good = new DatabaseSourceSettings
        {
            Engine = DatabaseEngine.SqlServer, Host = "sql01", Database = "Sales", User = "report_ro",
            Tables = [new DatabaseTable { Name = "dbo.Orders" }],
            Queries = [new DatabaseQuery { Name = "monthly_sales", Sql = "SELECT * FROM v WHERE d >= @start_date", Parameters = [new() { Name = "start_date", Type = DatabaseParameterType.Date, Default = "2026-01-01" }] }],
        };
        Assert.Empty(DatabaseSourceValidator.Validate(good));
    }

    [Fact]
    public void Table_names_are_quoted_and_row_limited()
    {
        Assert.Equal("SELECT TOP (101) * FROM [dbo].[Ord]]ers]", DatabaseConnector.TableSql(DatabaseEngine.SqlServer, "dbo.Ord]ers", 101));
        Assert.Equal("SELECT * FROM \"SALES\".\"ORDERS\" WHERE ROWNUM <= 11", DatabaseConnector.TableSql(DatabaseEngine.Oracle, "sales.orders", 11));
        Assert.Equal("SELECT * FROM \"Sales\".\"MixedCase\" WHERE ROWNUM <= 11", DatabaseConnector.TableSql(DatabaseEngine.Oracle, "Sales.MixedCase", 11));
    }

    // ── 執行（假的資料庫：記下收到的 SQL 與參數，回傳指定的資料） ──

    private static DataSourceConnection Source(DatabaseEngine engine = DatabaseEngine.SqlServer, int maxRows = 1000) => new()
    {
        Id = "erp", Name = "ERP", Kind = DataSourceKind.Database,
        Database = new DatabaseSourceSettings
        {
            Engine = engine, Host = "db", Database = "ERP", User = "ro", Password = "x", MaxRows = maxRows,
            Tables = [new DatabaseTable { Name = "dbo.Orders" }],
            Queries =
            [
                new DatabaseQuery
                {
                    Name = "by_month", Label = "每月銷售",
                    Sql = engine == DatabaseEngine.Oracle ? "SELECT * FROM v WHERE d >= :start_date AND amt > :min_amt" : "SELECT * FROM v WHERE d >= @start_date AND amt > @min_amt",
                    Parameters =
                    [
                        new() { Name = "start_date", Type = DatabaseParameterType.Date, Required = true },
                        new() { Name = "min_amt", Type = DatabaseParameterType.Number, Default = "100" },
                    ],
                },
            ],
        },
    };

    private static DataTable Orders(int n)
    {
        var t = new DataTable();
        t.Columns.Add("id", typeof(int));
        t.Columns.Add("order_date", typeof(DateTime));
        t.Columns.Add("amount", typeof(decimal));
        t.Columns.Add("note", typeof(string));
        t.Columns.Add("blob", typeof(byte[]));
        t.Columns.Add("amount2", typeof(decimal));
        for (var i = 1; i <= n; i++)
            t.Rows.Add(i, new DateTime(2026, 1, i % 28 + 1), i * 10.5m, i == 2 ? DBNull.Value : $"n{i}", new byte[] { 1 }, 3m);
        return t;
    }

    [Fact]
    public async Task Queries_bind_typed_parameters_and_read_rows()
    {
        var db = new FakeDb(_ => Orders(3));
        var connector = new DatabaseConnector(db, NullLogger<DatabaseConnector>.Instance);
        var rows = await connector.FetchAsync(Source(), "by_month", new JsonObject { ["start_date"] = "2026-02-01" }, default);

        var cmd = db.Commands.Single();
        Assert.Equal("SELECT * FROM v WHERE d >= @start_date AND amt > @min_amt", cmd.CommandText);
        Assert.Equal(new DateTime(2026, 2, 1), cmd.Parameters["@start_date"].Value);
        Assert.Equal(100m, cmd.Parameters["@min_amt"].Value); // 用預設值
        Assert.Equal(3, rows.Count);
        Assert.Equal("2026-01-02", rows[0]["order_date"]!.GetValue<string>());
        Assert.Equal(1L, rows[0]["id"]!.GetValue<long>());
        Assert.Equal(10.5m, rows[0]["amount"]!.GetValue<decimal>());
        Assert.Equal(3L, rows[0]["amount2"]!.GetValue<long>()); // 整數的 decimal 存成整數
        Assert.Null(rows[1]["note"]);
        Assert.Null(rows[0]["blob"]); // 二進位資料不取
        Assert.Equal(DatabaseEngine.SqlServer, db.ConfiguredEngine);

        await Assert.ThrowsAsync<ArgumentException>(() => connector.FetchAsync(Source(), "by_month", new JsonObject(), default)); // 缺必填參數
        await Assert.ThrowsAsync<ArgumentException>(() => connector.FetchAsync(Source(), "by_month", new JsonObject { ["start_date"] = "yesterday-ish" }, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => connector.FetchAsync(Source(), "dbo.Secret", new JsonObject(), default)); // 沒開放的不能取
    }

    [Fact]
    public async Task Oracle_binds_parameters_by_name_without_prefix()
    {
        var db = new FakeDb(_ => Orders(1));
        var connector = new DatabaseConnector(db, NullLogger<DatabaseConnector>.Instance);
        await connector.FetchAsync(Source(DatabaseEngine.Oracle), "by_month", new JsonObject { ["START_DATE"] = "2026-03-01", ["min_amt"] = 5 }, default);
        var cmd = db.Commands.Single();
        Assert.Equal(new DateTime(2026, 3, 1), cmd.Parameters["start_date"].Value);
        Assert.Equal(5m, cmd.Parameters["min_amt"].Value);
        Assert.Equal(DatabaseEngine.Oracle, db.ConfiguredEngine);
    }

    [Fact]
    public async Task Rows_stop_at_the_limit()
    {
        var db = new FakeDb(_ => Orders(30));
        var connector = new DatabaseConnector(db, NullLogger<DatabaseConnector>.Instance);
        var rows = await connector.FetchAsync(Source(maxRows: 10), "dbo.Orders", new JsonObject(), default);
        Assert.Equal(10, rows.Count);
        Assert.Equal("SELECT TOP (11) * FROM [dbo].[Orders]", db.Commands.Single().CommandText);
        Assert.True(db.Commands.Single().Cancelled);
    }

    [Fact]
    public async Task Catalog_lists_tables_and_queries_without_running_queries_that_need_parameters()
    {
        var db = new FakeDb(_ => Orders(5));
        var connector = new DatabaseConnector(db, NullLogger<DatabaseConnector>.Instance);
        var catalog = await connector.DescribeAsync(Source(), new SemanticModel(), default);
        Assert.Equal(["dbo.Orders", "by_month"], catalog.Datasets.Select(d => d.Key).ToArray());
        var table = catalog.Datasets[0];
        Assert.Equal("資料表 / 檢視表", table.Group);
        Assert.Contains(table.Fields, f => f.Name == "order_date" && f.Type == "date");
        Assert.Equal(3, table.SampleRows.Count);
        var query = catalog.Datasets[1];
        Assert.Equal("每月銷售", query.Name);
        Assert.Null(query.Error);
        Assert.Contains("start_date", query.InputSchema!["required"]!.ToJsonString());
        Assert.Single(db.Commands); // 只試跑了資料表；必填參數沒有預設值的查詢不試跑
    }

    [Fact]
    public async Task Database_password_is_masked_kept_and_validated()
    {
        var store = new SettingsServiceTests.MemoryStore();
        var service = new SettingsService(store);
        var saved = await service.UpsertSourceAsync(Source(), default);
        Assert.Equal(SettingsService.Mask, saved.Database!.Password);
        Assert.Equal("x", store.Value.Sources.Single(s => s.Id == "erp").Database!.Password);

        // 畫面送回遮罩 → 沿用原本的密碼
        var edit = Source();
        edit.Database!.Password = SettingsService.Mask;
        edit.Database.MaxRows = 500;
        await service.UpsertSourceAsync(edit, default);
        var stored = store.Value.Sources.Single(s => s.Id == "erp").Database!;
        Assert.Equal("x", stored.Password);
        Assert.Equal(500, stored.MaxRows);

        // 測試連線 / 預覽也拿得到真正的密碼
        var merged = await service.MergeSourceAsync(edit, default);
        Assert.Equal("x", merged.Database!.Password);

        // 不合格的設定不能存
        var bad = Source();
        bad.Database!.Queries[0].Sql = "DELETE FROM v";
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpsertSourceAsync(bad, default));
    }

    // ── 假的資料庫 ──

    private sealed class FakeDb(Func<FakeCommand, DataTable> handler) : IDatabaseConnectionFactory
    {
        public List<FakeCommand> Commands { get; } = [];
        public DatabaseEngine? ConfiguredEngine { get; private set; }
        public DbConnection Create(DatabaseSourceSettings settings) => new FakeConnection(this);
        public void Configure(DbCommand command, DatabaseEngine engine) => ConfiguredEngine = engine;
        internal DataTable Run(FakeCommand c) { Commands.Add(c); return handler(c); }
    }

    private sealed class FakeConnection(FakeDb db) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = "";
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open() => _state = ConnectionState.Open;
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new FakeCommand(db);
    }

    private sealed class FakeCommand(FakeDb db) : DbCommand
    {
        private readonly FakeParameters _parameters = new();
        public bool Cancelled { get; private set; }
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() => Cancelled = true;
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => db.Run(this).CreateDataReader();
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = "";
        public override string SourceColumn { get; set; } = "";
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeParameters : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => _items;
        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (var v in values) Add(v); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((System.Collections.ICollection)_items).CopyTo(array, index);
        public override System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }
}
