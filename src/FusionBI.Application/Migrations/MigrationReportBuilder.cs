using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Migrations;

/// <summary>由轉移清單與管理員設定的對應，組出 FusionBI 報表規格。</summary>
public sealed partial class MigrationReportBuilder
{
    /// <summary>每個資料來源變成一個衍生資料表：把對應的資料集 JOIN 起來，列層級的計算欄位是它的欄位。</summary>
    public sealed record SourceView(string Datasource, string ViewName, DerivedTable? View, HashSet<string> Columns,
        Dictionary<string, (string Dataset, string Column)> FieldRefs);

    public sealed record BuildResult(ReportSpec Spec, List<MigrationIssue> Issues);

    /// <summary>試算計算欄位用：資料集、衍生資料表與參數的預設值。</summary>
    public sealed record Preview(List<DatasetSpec> Datasets, List<DerivedTable> Views, Dictionary<string, JsonNode?> Parameters,
        Dictionary<string, string> ViewNames);

    private readonly MigrationRecord record;
    private readonly TableauManifest m;
    private readonly List<MigrationIssue> issues = [];
    private readonly List<DatasetSpec> datasets = [];
    private readonly List<ReportRelationship> relationships = [];
    private readonly Dictionary<(string Ds, string Table), string> datasetOf = [];
    private readonly Dictionary<string, SourceView> views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> paramNames = new(StringComparer.Ordinal);
    private int widgetSeq;

    public MigrationReportBuilder(MigrationRecord record)
    {
        this.record = record;
        m = record.Manifest;
        foreach (var p in m.Parameters) paramNames[p.Name] = ParameterName(p.Name, paramNames.Values);
        BuildDatasets();
        foreach (var ds in m.Datasources) views[ds.Name] = BuildView(ds);
    }

    public Preview GetPreview() => new(datasets, views.Values.Where(v => v.View is not null).Select(v => v.View!).ToList(),
        Parameters().ToDictionary(p => p.Name, p => p.Default), views.ToDictionary(v => v.Key, v => v.Value.ViewName));

    /// <summary>報表參數名稱（Parameter 1 → parameter_1）。</summary>
    public IReadOnlyDictionary<string, string> ParameterNames => paramNames;

    public BuildResult Build(string reportId, string title)
    {
        var spec = new ReportSpec
        {
            Id = reportId,
            Title = title,
            Description = $"從 Tableau 工作簿「{record.FileName}」轉移。",
            Datasets = datasets,
            Views = views.Values.Where(v => v.View is not null).Select(v => v.View!).ToList(),
            Relationships = relationships,
            Parameters = Parameters(),
        };

        var onDashboard = m.Dashboards.Where(d => !d.IsStory).SelectMany(d => d.Zones).Where(z => z.Type == "worksheet" && z.Name is not null)
            .Select(z => z.Name!).ToHashSet(StringComparer.Ordinal);
        foreach (var dash in m.Dashboards.Where(d => record.Dashboards.Contains(d.Name)))
        {
            if (dash.IsStory)
            {
                issues.Add(new("dashboard", dash.Name, "故事（Story）不會轉移：可以把每個故事點改成報表的一頁。"));
                continue;
            }
            spec.Pages.Add(BuildPage(dash, spec.Pages.Count + 1));
        }
        foreach (var story in m.Dashboards.Where(d => d.IsStory && !record.Dashboards.Contains(d.Name)))
            issues.Add(new("dashboard", story.Name, "故事（Story）不會轉移：可以把每個故事點改成報表的一頁。"));

        var loose = m.Worksheets.Where(w => !onDashboard.Contains(w.Name)).ToList();
        if (record.IncludeLooseSheets && loose.Count > 0)
        {
            var page = new ReportPage { Id = $"p{spec.Pages.Count + 1}", Name = "其他工作表" };
            foreach (var sheet in loose)
                if (BuildSheet(sheet) is { } w) { w.Width = 6; w.Height = 4; page.Widgets.Add(w); }
            if (page.Widgets.Count > 0) spec.Pages.Add(page);
        }

        foreach (var a in m.Actions)
        {
            if (a.Kind == "filter")
                issues.Add(new("action", a.Name, "篩選動作改成點選圖表的交叉篩選（點長條、圓餅就會篩選整份報表）。", "check"));
            else
                issues.Add(new("action", a.Name, a.Kind switch
                {
                    "highlight" => "醒目提示動作不會轉移。",
                    "url" => "網址動作不會轉移：可以改用 HTML 區塊放連結。",
                    _ => "這個動作不會轉移。",
                }));
        }
        foreach (var ds in m.Datasources)
            foreach (var f in ds.Filters)
                issues.Add(new("security", $"{ds.Caption}：{f}", "資料來源篩選（含列層級安全性）不會轉移：請用 FusionBI 的報表分享與資料來源權限控管。"));

        Prune(spec);
        return new BuildResult(spec, issues.DistinctBy(i => (i.Kind, i.Item, i.Detail)).ToList());
    }

    /// <summary>拿掉沒有視覺效果用到的衍生資料表與資料集（例如工作表沒有轉過來的資料來源）。</summary>
    private static void Prune(ReportSpec spec)
    {
        var text = string.Join("\n", spec.AllWidgets.Select(w => w.Sql + " " + w.Field));
        bool Mentions(string haystack, string name) => Regex.IsMatch(haystack, $@"(?<![A-Za-z0-9_]){Regex.Escape(name)}(?![A-Za-z0-9_])");
        spec.Views = spec.Views.Where(v => Mentions(text, v.Name)).ToList();
        var used = text + "\n" + string.Join("\n", spec.Views.Select(v => v.Sql));
        spec.Datasets = spec.Datasets.Where(d => Mentions(used, d.Name)).ToList();
        var names = spec.Datasets.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        spec.Relationships = spec.Relationships.Where(r => names.Contains(r.From.Split('.')[0]) && names.Contains(r.To.Split('.')[0])).ToList();
        // 只用在自訂 SQL（沒轉過來）或沒有用到的參數也拿掉
        var sqlText = used;
        spec.Parameters = spec.Parameters.Where(p => Regex.IsMatch(sqlText, $@"\${Regex.Escape(p.Name)}(?![A-Za-z0-9_])")).ToList();
    }

    // ── 資料集與衍生資料表 ──

    private void BuildDatasets()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in record.Tables)
        {
            if (t.Source is null || t.Tool is null) continue;
            var ds = m.Datasources.FirstOrDefault(d => d.Name == t.Datasource);
            var table = ds?.Tables.FirstOrDefault(x => x.Id == t.Table);
            if (ds is null || table is null) continue;
            // 同一個資料集被兩個資料來源用到：共用一個
            var existing = datasets.FirstOrDefault(d => d.Source == t.Source && d.Tool == t.Tool && ArgsEqual(d.Args, t.Args));
            if (existing is not null) { datasetOf[(t.Datasource, t.Table)] = existing.Name; continue; }
            var baseName = Identifier(table.Table?.Split('.').Last() ?? t.DatasetLabel ?? t.Tool.Split('.').Last(), "data");
            var name = baseName;
            for (var i = 2; !used.Add(name); i++) name = $"{baseName}_{i}";
            datasets.Add(new DatasetSpec { Name = name, Source = t.Source, Tool = t.Tool, Args = (JsonObject?)t.Args?.DeepClone() ?? new JsonObject(), DataPath = t.DataPath });
            datasetOf[(t.Datasource, t.Table)] = name;
        }
    }

    private static bool ArgsEqual(JsonObject a, JsonObject? b) => JsonNode.DeepEquals(a, b ?? new JsonObject());

    private TableMapping? MappingOf(string ds, string table) => record.Tables.FirstOrDefault(t => t.Datasource == ds && t.Table == table);

    private SourceView BuildView(TabDatasource ds)
    {
        var fieldRefs = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        var mapped = ds.Tables.Where(t => datasetOf.ContainsKey((ds.Name, t.Id))).ToList();
        var viewName = Identifier("v_" + (mapped.Count > 0 ? datasetOf[(ds.Name, mapped[0].Id)] : "data"), "v_data");
        for (var i = 2; views.Values.Any(v => v.ViewName == viewName) || datasets.Any(d => d.Name == viewName); i++)
            viewName = Identifier($"v_{(mapped.Count > 0 ? datasetOf[(ds.Name, mapped[0].Id)] : "data")}_{i}", "v_data");
        if (mapped.Count == 0) return new SourceView(ds.Name, viewName, null, columns, fieldRefs);

        // 起點：最常出現在關聯左邊的表（通常是事實表）
        var root = mapped.OrderByDescending(t => ds.Joins.Count(j => j.LeftTable == t.Id)).First();
        var alias = new Dictionary<string, string> { [root.Id] = "t0" };
        var from = new StringBuilder($"{Q(datasetOf[(ds.Name, root.Id)])} AS t0");
        var pending = mapped.Where(t => t != root).ToList();
        var progress = true;
        while (pending.Count > 0 && progress)
        {
            progress = false;
            foreach (var t in pending.ToList())
            {
                var joins = ds.Joins.Where(j => j.LeftTable == t.Id && alias.ContainsKey(j.RightTable) || j.RightTable == t.Id && alias.ContainsKey(j.LeftTable)).ToList();
                if (joins.Count == 0) continue;
                var a = $"t{alias.Count}";
                var conds = new List<string>();
                foreach (var j in joins)
                {
                    var (mine, other, otherTable) = j.LeftTable == t.Id ? (j.LeftColumn, j.RightColumn, j.RightTable) : (j.RightColumn, j.LeftColumn, j.LeftTable);
                    var myCol = Mapped(ds.Name, t.Id, mine);
                    var otherCol = Mapped(ds.Name, otherTable, other);
                    if (myCol is null || otherCol is null) continue;
                    conds.Add($"{alias[otherTable]}.{Q(otherCol)} = {a}.{Q(myCol)}");
                    // 篩選傳遞：「多」端（起點那一側）→「一」端
                    relationships.Add(new ReportRelationship
                    {
                        From = $"{datasetOf[(ds.Name, otherTable)]}.{otherCol}",
                        To = $"{datasetOf[(ds.Name, t.Id)]}.{myCol}",
                    });
                }
                if (conds.Count == 0) continue;
                var kind = joins[0].Kind switch { "inner" => "INNER JOIN", "full" => "FULL JOIN", _ => "LEFT JOIN" };
                from.Append($"\n{kind} {Q(datasetOf[(ds.Name, t.Id)])} AS {a} ON {string.Join(" AND ", conds)}");
                alias[t.Id] = a;
                pending.Remove(t);
                progress = true;
            }
        }
        foreach (var t in pending)
            issues.Add(new("table", $"{ds.Caption}：{t.Id}", "找不到和其他資料表的關聯欄位（或關聯欄位沒有對應），這張表沒有加入。"));

        var select = new List<string>();
        foreach (var t in mapped.Where(t => alias.ContainsKey(t.Id)))
            foreach (var c in t.Columns)
            {
                var col = Mapped(ds.Name, t.Id, c.Remote);
                if (col is null || !columns.Add(c.Local)) continue;
                select.Add($"{alias[t.Id]}.{Q(col)} AS {Q(c.Local)}");
                fieldRefs[c.Local] = (datasetOf[(ds.Name, t.Id)], col);
            }
        // 有些工作簿的 metadata 沒有列出欄位：整張表帶進來
        if (select.Count == 0) select.Add("*");

        var sql = new StringBuilder($"WITH base AS (\n  SELECT {string.Join(", ", select)}\n  FROM {from}\n)");
        var last = "base";
        foreach (var (level, calcs) in RowCalcLevels(ds, columns))
        {
            var name = $"calc{level}";
            sql.Append($",\n{name} AS (\n  SELECT *, {string.Join(", ", calcs.Select(c => $"{c.Sql} AS {Q(c.Column)}"))}\n  FROM {last}\n)");
            foreach (var c in calcs) columns.Add(c.Column);
            last = name;
        }
        sql.Append($"\nSELECT * FROM {last}");
        return new SourceView(ds.Name, viewName, new DerivedTable { Name = viewName, Description = $"Tableau 資料來源「{ds.Caption}」", Sql = sql.ToString() },
            columns, fieldRefs);
    }

    private string? Mapped(string ds, string table, string remote) =>
        MappingOf(ds, table)?.Columns.TryGetValue(remote, out var c) == true && !string.IsNullOrEmpty(c) ? c : null;

    /// <summary>列層級計算欄位依相依關係分層：同一層可以放在同一個 SELECT。</summary>
    private List<(int Level, List<(string Column, string Sql)> Calcs)> RowCalcLevels(TabDatasource ds, HashSet<string> baseColumns)
    {
        var rows = CalcsOf(ds.Name).Where(c => c.Sql is not null && !c.Aggregate && c.Status != CalcStatus.Unsupported).ToList();
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var available = new HashSet<string>(baseColumns, StringComparer.Ordinal);
        var result = new List<(int, List<(string, string)>)>();
        var remaining = rows.ToList();
        for (var level = 1; remaining.Count > 0 && level <= 10; level++)
        {
            var ready = remaining.Where(c => ReferencedColumns(c.Sql!).All(available.Contains)).ToList();
            if (ready.Count == 0) break;
            var layer = ready.Select(c => (CalcColumn(ds, c), c.Sql!)).ToList();
            foreach (var c in ready) { remaining.Remove(c); levels[c.Name] = level; }
            foreach (var (col, _) in layer) available.Add(col);
            result.Add((level, layer));
        }
        foreach (var c in remaining)
        {
            var missing = ReferencedColumns(c.Sql!).Where(x => !available.Contains(x)).ToList();
            issues.Add(new("calc", c.Caption, $"用到的欄位沒有對應：{string.Join("、", missing)}。"));
        }
        return result;
    }

    [GeneratedRegex("\"((?:[^\"]|\"\")+)\"")]
    private static partial Regex QuotedName();

    /// <summary>SQL 裡用雙引號引用的欄位（字串常值用單引號，不會被當成欄位）。</summary>
    internal static IEnumerable<string> ReferencedColumns(string sql)
    {
        var withoutStrings = Regex.Replace(sql, "'(?:[^']|'')*'", "''");
        return QuotedName().Matches(withoutStrings).Select(x => x.Groups[1].Value.Replace("\"\"", "\"", StringComparison.Ordinal)).Distinct();
    }

    private IEnumerable<CalcMapping> CalcsOf(string ds) => record.Calcs.Where(c => c.Datasource == ds);

    /// <summary>計算欄位在衍生資料表裡的欄位名稱：用中文名稱，和原始欄位同名時加上「（計算）」。</summary>
    internal static string CalcColumn(TabDatasource ds, CalcMapping c)
    {
        var name = string.IsNullOrWhiteSpace(c.Caption) ? c.Name : c.Caption;
        var clash = ds.Fields.Any(f => f.Name == name) || ds.Calcs.Any(x => x.Name != c.Name && (x.Caption == name) && string.CompareOrdinal(x.Name, c.Name) < 0);
        return clash ? name + "（計算）" : name;
    }

    // ── 參數 ──

    private List<ReportParameter> Parameters() => m.Parameters.Select(p => new ReportParameter
    {
        Name = paramNames[p.Name],
        Label = p.Caption,
        Type = p.DataType switch { "integer" or "real" => ParameterType.Number, "date" or "datetime" => ParameterType.Date, _ => ParameterType.String },
        Default = ParameterDefault(p),
    }).ToList();

    private static JsonNode? ParameterDefault(TabParameter p)
    {
        var v = p.Value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.StartsWith('#') && v.EndsWith('#')) return JsonValue.Create(v.Trim('#').Split(' ')[0]);
        if (p.DataType is "integer" or "real" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return p.DataType == "integer" ? JsonValue.Create((long)d) : JsonValue.Create(d);
        return JsonValue.Create(TableauWorkbookParser.Literal(v));
    }

    internal static string ParameterName(string name, IEnumerable<string> taken)
    {
        var baseName = Identifier(name.ToLowerInvariant().Replace(' ', '_'), "param");
        var n = baseName;
        var set = taken.ToHashSet(StringComparer.Ordinal);
        for (var i = 2; set.Contains(n); i++) n = $"{baseName}_{i}";
        return n;
    }

    // ── 頁面與版面 ──

    private ReportPage BuildPage(TabDashboard dash, int index)
    {
        var page = new ReportPage { Id = $"p{index}", Name = dash.Name };
        var pageHeight = dash.Height ?? 900;
        var zones = dash.Zones.Where(z => z.Type is "worksheet" or "text" or "title" or "filter" or "bitmap" or "web" && z.W > 0 && z.H > 0).ToList();
        foreach (var z in zones.Where(z => z.Type is "bitmap" or "web"))
            issues.Add(new("object", $"{dash.Name}：{(z.Type == "bitmap" ? "圖片" : "網頁")}", z.Type == "bitmap"
                ? $"圖片物件（{z.Param}）不會轉移：可以改用 HTML 區塊放圖片網址。"
                : $"網頁物件（{z.Param}）不會轉移：可以改用 HTML 區塊放連結。"));
        foreach (var z in zones.Where(z => z.Floating && z.Type == "worksheet"))
            issues.Add(new("object", $"{dash.Name}：{z.Name}", "浮動的工作表改成放在版面最後。", "check"));

        var flow = zones.Where(z => z.Type is not ("bitmap" or "web") && !z.Floating).OrderBy(z => z.Y).ThenBy(z => z.X).ToList();
        var floating = zones.Where(z => z.Floating && z.Type is not ("bitmap" or "web")).ToList();

        // 依 y 分成一列一列：和目前這一列垂直重疊超過一半就算同一列
        var rows = new List<List<TabZone>>();
        foreach (var z in flow)
        {
            var row = rows.LastOrDefault();
            if (row is not null)
            {
                var top = row.Min(r => r.Y);
                var bottom = row.Min(r => r.Y + r.H);
                if (z.Y < bottom - Math.Min(z.H, bottom - top) / 2) { row.Add(z); continue; }
            }
            rows.Add([z]);
        }
        rows.Add(floating);

        foreach (var row in rows.Where(r => r.Count > 0))
        {
            var items = row.OrderBy(z => z.X).Select(z => (Zone: z, Widget: BuildZone(dash, z))).Where(x => x.Widget is not null).ToList();
            if (items.Count == 0) continue;
            var total = Math.Max(1, items.Sum(x => x.Zone.W));
            var fullWidth = row == floating ? items.Sum(x => x.Zone.W) : Math.Max(total, 100000 * 95 / 100);
            var widths = items.Select(x => Math.Max(2, (int)Math.Round(12.0 * x.Zone.W / Math.Max(fullWidth, total)))).ToList();
            // 一列的寬度加起來剛好 12
            while (widths.Sum() > 12) widths[widths.IndexOf(widths.Max())]--;
            if (items.Sum(x => x.Zone.W) >= 100000 * 0.9) while (widths.Sum() < 12) widths[widths.IndexOf(widths.Max())]++;
            var height = items.Max(x => x.Zone.H);
            for (var i = 0; i < items.Count; i++)
            {
                var w = items[i].Widget!;
                w.Width = widths[i];
                var px = (double)items[i].Zone.H / 100000 * pageHeight;
                w.Height = w.Type switch
                {
                    WidgetType.Text => Math.Clamp((int)Math.Round(px / 80), 1, 3),
                    WidgetType.Slicer => Math.Clamp((int)Math.Round(px / 80), 2, 4),
                    WidgetType.Kpi => Math.Clamp((int)Math.Round(px / 80), 2, 3),
                    _ => Math.Clamp((int)Math.Round((double)height / 100000 * pageHeight / 80), 3, 8),
                };
                page.Widgets.Add(w);
            }
        }
        return page;
    }

    private WidgetSpec? BuildZone(TabDashboard dash, TabZone z)
    {
        switch (z.Type)
        {
            case "text":
                if (string.IsNullOrWhiteSpace(z.Text)) return null;
                return new WidgetSpec { Id = NextId(), Type = WidgetType.Text, Text = z.Text, TextStyle = new TextStyle { Size = 18, Bold = true } };
            case "title":
                return new WidgetSpec { Id = NextId(), Type = WidgetType.Text, Text = dash.Name, TextStyle = new TextStyle { Size = 20, Bold = true } };
            case "filter":
            {
                var shelf = z.Param is null ? null : TableauWorkbookParser.ParseShelf(z.Param);
                var ds = shelf is null ? null : m.Datasources.FirstOrDefault(d => d.Name == shelf.Datasource);
                if (shelf is null || ds is null || !views.TryGetValue(ds.Name, out var view) || !view.FieldRefs.TryGetValue(shelf.Field, out var fr))
                {
                    issues.Add(new("sheet", $"{dash.Name}：篩選器", $"篩選器的欄位（{shelf?.Field ?? z.Param}）不是資料表的原始欄位，沒有轉成交叉分析篩選器。"));
                    return null;
                }
                var label = ds.Fields.FirstOrDefault(f => f.Name == shelf.Field)?.Label ?? shelf.Field;
                // Tableau 的篩選卡多半是下拉或勾選清單：窄的用下拉選單
                return new WidgetSpec
                {
                    Id = NextId(), Type = WidgetType.Slicer, Title = label, Field = $"{fr.Dataset}.{fr.Column}",
                    SlicerStyle = new SlicerStyle { Layout = z.H < 15000 ? "dropdown" : "vertical" },
                };
            }
            case "worksheet":
            {
                var sheet = m.Worksheets.FirstOrDefault(w => w.Name == z.Name);
                return sheet is null ? null : BuildSheet(sheet);
            }
            default:
                return null;
        }
    }

    private string NextId() => $"w{++widgetSeq}";

    // ── 工作表 → 視覺效果 ──

    private sealed record Col(string Sql, string Alias, bool Measure, string? DataType, string? Format, string? FieldRef, bool Date);

    private WidgetSpec? BuildSheet(TabWorksheet sheet)
    {
        var dsName = sheet.Datasources.FirstOrDefault() ?? sheet.Rows.Concat(sheet.Cols).Select(s => s.Datasource).FirstOrDefault();
        var ds = m.Datasources.FirstOrDefault(d => d.Name == dsName);
        if (ds is null || !views.TryGetValue(ds.Name, out var view) || view.View is null)
        {
            issues.Add(new("sheet", sheet.Name, "工作表用到的資料表沒有對應，沒有轉移。"));
            return null;
        }
        if (sheet.Datasources.Count > 1)
            issues.Add(new("sheet", sheet.Name, "工作表混合了多個資料來源（資料混合），只轉移主要資料來源的欄位。"));

        var problems = new List<string>();
        Col? Resolve(TabShelf s)
        {
            if (s.Datasource != ds.Name && s.Datasource != "Parameters") { problems.Add($"{s.Field}（其他資料來源）"); return null; }
            var c = ResolveShelf(ds, view, s, out var why);
            if (c is null && why is not null) problems.Add(why);
            return c;
        }

        var shelves = sheet.Rows.Concat(sheet.Cols).ToList();
        var isMap = shelves.Any(s => s.Field is "Latitude (generated)" or "Longitude (generated)") || sheet.Mark is "Map" or "Multipolygon" or "Polygon";
        var measureValues = shelves.Any(s => s.Field == "Multiple Values") || sheet.Encodings.Any(e => e.Field.Field == "Multiple Values");
        var rows = sheet.Rows.Where(Regular).Select(Resolve).OfType<Col>().ToList();
        var cols = sheet.Cols.Where(Regular).Select(Resolve).OfType<Col>().ToList();
        Col? Enc(params string[] kinds) => sheet.Encodings.Where(e => kinds.Contains(e.Kind) && Regular(e.Field)).Select(e => Resolve(e.Field)).OfType<Col>().FirstOrDefault();
        var color = Enc("color");
        var text = sheet.Encodings.Where(e => e.Kind is "text" or "label" && Regular(e.Field)).Select(e => Resolve(e.Field)).OfType<Col>().ToList();
        var size = Enc("size");
        var angle = Enc("wedge-size", "angle");
        var lods = sheet.Encodings.Where(e => e.Kind == "lod" && Regular(e.Field)).Select(e => Resolve(e.Field)).OfType<Col>().ToList();

        var rowDims = rows.Where(c => !c.Measure).ToList();
        var colDims = cols.Where(c => !c.Measure).ToList();
        var rowMeasures = rows.Where(c => c.Measure).ToList();
        var colMeasures = cols.Where(c => c.Measure).ToList();
        var allDims = rowDims.Concat(colDims).ToList();

        var w = new WidgetSpec { Id = NextId(), Title = SheetTitle(sheet) };
        List<Col> dims;
        List<Col> measures;
        if (isMap)
        {
            w.Type = WidgetType.Table;
            dims = lods.Concat(color is { Measure: false } ? [color] : []).Where(c => !c.Measure).DistinctBy(c => c.Alias).ToList();
            measures = new[] { size, color }.OfType<Col>().Where(c => c.Measure).DistinctBy(c => c.Alias).ToList();
            issues.Add(new("sheet", sheet.Name, "地圖不支援，改成表格。"));
        }
        else if (measureValues)
        {
            w.Type = WidgetType.Table;
            dims = allDims;
            var names = sheet.Filters.FirstOrDefault(f => f.Field.Field == ":Measure Names")?.Members ?? [];
            measures = names.Select(n => TableauWorkbookParser.ParseShelf(n) is { } s ? Resolve(s) : null).OfType<Col>().ToList();
        }
        else if (sheet.Mark == "Text" || sheet.Mark == "Automatic" && rowMeasures.Count + colMeasures.Count == 0 && text.Count > 0)
        {
            dims = allDims;
            measures = text.Where(c => c.Measure).Concat(rowMeasures).Concat(colMeasures).DistinctBy(c => c.Alias).ToList();
            w.Type = dims.Count == 0 ? WidgetType.Kpi : WidgetType.Table;
            dims = dims.Concat(text.Where(c => !c.Measure)).DistinctBy(c => c.Alias).ToList();
        }
        else if (sheet.Mark is "Pie")
        {
            w.Type = WidgetType.Pie;
            dims = new[] { color }.Concat(allDims).OfType<Col>().Where(c => !c.Measure).Take(1).ToList();
            measures = new[] { angle, size }.Concat(rowMeasures).Concat(colMeasures).OfType<Col>().Where(c => c.Measure).Take(1).ToList();
        }
        else if (sheet.Mark is "Square" && rowDims.Count > 0 && colDims.Count > 0 && color is { Measure: true })
        {
            w.Type = WidgetType.Heatmap;
            dims = [rowDims[0], colDims[0]];
            measures = [color];
            w.Roles = new Dictionary<string, string> { ["row"] = rowDims[0].Alias, ["column"] = colDims[0].Alias, ["value"] = color.Alias };
        }
        else if (sheet.Mark is "Circle" or "Shape" or "Square" && rowMeasures.Count > 0 && colMeasures.Count > 0)
        {
            w.Type = WidgetType.Scatter;
            dims = lods.Concat(allDims).Concat(color is { Measure: false } ? [color] : []).Where(c => !c.Measure).DistinctBy(c => c.Alias).ToList();
            measures = [colMeasures[0], rowMeasures[0]];
        }
        else if (allDims.Count > 0 && rowMeasures.Count + colMeasures.Count > 0)
        {
            var horizontal = rowDims.Count > 0 && colMeasures.Count > 0 && rowMeasures.Count == 0;
            var axisDim = horizontal ? rowDims[^1] : (colDims.Count > 0 ? colDims[^1] : rowDims[^1]);
            measures = (horizontal ? colMeasures : rowMeasures.Count > 0 ? rowMeasures : colMeasures).DistinctBy(c => c.Alias).ToList();
            var series = color is { Measure: false } && color.Alias != axisDim.Alias ? color : null;
            dims = series is null ? [axisDim] : [axisDim, series];
            var mark = sheet.Mark == "Automatic" ? (axisDim.Date ? "Line" : "Bar") : sheet.Mark;
            w.Type = mark switch
            {
                "Line" => WidgetType.Line,
                "Area" => WidgetType.Area,
                "Bar" when series is not null && measures.Count == 1 => WidgetType.Stacked,
                "Bar" => horizontal ? WidgetType.Hbar : WidgetType.Bar,
                _ => WidgetType.Table,
            };
            if (w.Type == WidgetType.Table) dims = allDims;
            if (series is not null && w.Type != WidgetType.Table) w.Series = series.Alias;
            if (allDims.Count > 1 && w.Type != WidgetType.Table)
                issues.Add(new("sheet", sheet.Name, $"圖表有多層維度，只保留「{axisDim.Alias}」。", "check"));
        }
        else
        {
            w.Type = WidgetType.Table;
            dims = allDims.Concat(lods).Where(c => !c.Measure).DistinctBy(c => c.Alias).ToList();
            measures = rowMeasures.Concat(colMeasures).Concat(text.Where(c => c.Measure)).DistinctBy(c => c.Alias).ToList();
        }

        if (measures.Count == 0 && (w.Type != WidgetType.Table || problems.Count > 0))
        {
            issues.Add(new("sheet", sheet.Name, "找不到可以轉換的數值欄位" + (problems.Count > 0 ? $"（{string.Join("、", problems.Distinct())}）" : "") + "，沒有轉移。"));
            return null;
        }
        if (dims.Count + measures.Count == 0)
        {
            issues.Add(new("sheet", sheet.Name, "工作表沒有可以轉換的欄位" + (problems.Count > 0 ? $"（{string.Join("、", problems.Distinct())}）" : "") + "，沒有轉移。"));
            return null;
        }
        if (problems.Count > 0)
            issues.Add(new("sheet", sheet.Name, $"有些欄位沒有轉過來：{string.Join("、", problems.Distinct())}。"));

        // 欄位名稱不能重複
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        Col Unique(Col c)
        {
            var a = c.Alias;
            for (var i = 2; !aliases.Add(a); i++) a = $"{c.Alias} {i}";
            return c with { Alias = a };
        }
        dims = dims.Select(Unique).ToList();
        measures = measures.Select(Unique).ToList();
        if (w.Series is not null) w.Series = dims.Count > 1 ? dims[1].Alias : null;
        if (w.Roles is not null) w.Roles = new Dictionary<string, string> { ["row"] = dims[0].Alias, ["column"] = dims[1].Alias, ["value"] = measures[0].Alias };

        // WHERE / HAVING / 前 N 名
        var where = new List<string>();
        var having = new List<string>();
        string? topOrder = null;
        string? limit = null;
        foreach (var f in sheet.Filters)
        {
            if (f.Field.Field is ":Measure Names" or "Multiple Values") continue;
            if (f.Kind == "top")
            {
                var by = f.TopBy is null ? null : ConvertExpression(ds, f.TopBy);
                if (by is null) { issues.Add(new("sheet", sheet.Name, "前 N 名篩選的排序依據無法轉換。")); continue; }
                topOrder = $"{by} {(f.TopDescending ? "DESC" : "ASC")}";
                limit = f.TopCount is { } count && count.StartsWith("[Parameters].", StringComparison.Ordinal)
                    ? (paramNames.TryGetValue(TableauWorkbookParser.Unbracket(count["[Parameters].".Length..]), out var p) ? "$" + p : null)
                    : int.TryParse(f.TopCount, out var n) ? n.ToString(CultureInfo.InvariantCulture) : null;
                continue;
            }
            var col = Resolve(f.Field);
            if (col is null) continue;
            var target = col.Measure ? having : where;
            if (f.Kind == "members" && f.Members.Count > 0)
                target.Add($"{col.Sql} {(f.Exclude ? "NOT IN" : "IN")} ({string.Join(", ", f.Members.Select(SqlLiteral))})");
            else if (f.Kind == "range")
            {
                if (f.Min is { } lo) target.Add($"{col.Sql} >= {RangeLiteral(lo)}");
                if (f.Max is { } hi) target.Add($"{col.Sql} <= {RangeLiteral(hi)}");
            }
        }

        var selectCols = dims.Concat(measures).Select(c => $"{c.Sql} AS {Q(c.Alias)}");
        var sql = new StringBuilder($"SELECT {string.Join(", ", selectCols)}\nFROM {Q(view.ViewName)}");
        if (where.Count > 0) sql.Append($"\nWHERE {string.Join(" AND ", where)}");
        var grouped = dims.Count > 0 && measures.Count > 0;
        // 用欄位位置分組：表計算改寫的視窗函數（SUM(SUM(x)) OVER …）不能用 GROUP BY ALL
        if (grouped) sql.Append("\nGROUP BY " + string.Join(", ", Enumerable.Range(1, dims.Count)));
        if (having.Count > 0 && grouped) sql.Append($"\nHAVING {string.Join(" AND ", having)}");

        var order = topOrder;
        if (order is null)
        {
            var sort = sheet.Sorts.FirstOrDefault();
            var sortBy = sort?.Using is { } u ? measures.FirstOrDefault(c => c.Sql == Resolve(u)?.Sql) : null;
            if (sortBy is not null) order = $"{Q(sortBy.Alias)} {(sort!.Descending ? "DESC" : "ASC")}";
            else if (w.Type is WidgetType.Line or WidgetType.Area || dims.FirstOrDefault()?.Date == true) order = string.Join(", ", dims.Select(d => Q(d.Alias)));
            else if (w.Type is WidgetType.Hbar or WidgetType.Bar or WidgetType.Pie && measures.Count > 0) order = $"{Q(measures[0].Alias)} DESC";
        }
        if (order is not null && (grouped || dims.Count > 0)) sql.Append($"\nORDER BY {order}");
        if (limit is not null) sql.Append($"\nLIMIT {limit}");
        else if (w.Type == WidgetType.Table) sql.Append("\nLIMIT 1000");
        w.Sql = sql.ToString();

        switch (w.Type)
        {
            case WidgetType.Kpi:
                w.Y = [measures[0].Alias];
                break;
            case WidgetType.Table:
                break;
            case WidgetType.Heatmap:
                break;
            case WidgetType.Scatter:
                w.X = measures[0].Alias;
                w.Y = [measures[1].Alias];
                break;
            default:
                w.X = dims[0].Alias;
                w.Y = measures.Select(c => c.Alias).ToList();
                break;
        }
        w.Format = FormatOf(measures.FirstOrDefault()?.Format);
        // 交叉篩選：依類別分組的圖表，點選時篩選整份報表
        if (w.Type is WidgetType.Bar or WidgetType.Hbar or WidgetType.Pie or WidgetType.Stacked && dims.FirstOrDefault()?.FieldRef is { } fieldRef)
            w.Field = fieldRef;
        return w;
    }

    private static bool Regular(TabShelf s) =>
        s.Field is not (":Measure Names" or "Multiple Values" or "Latitude (generated)" or "Longitude (generated)") && !s.Field.StartsWith(':');

    private string SheetTitle(TabWorksheet sheet)
    {
        if (string.IsNullOrWhiteSpace(sheet.Title)) return sheet.Name;
        // 標題裡的 <[Parameters].[Parameter 1]>、<欄位> 換成名稱
        return Regex.Replace(sheet.Title, @"<\[Parameters\]\.\[([^\]]+)\]>|<([^<>]+)>", x =>
        {
            if (x.Groups[1].Success)
            {
                var p = m.Parameters.FirstOrDefault(p => p.Name == x.Groups[1].Value);
                return p?.Value is { Length: > 0 } v ? TableauWorkbookParser.Literal(v.Trim('#')) : p?.Caption ?? "N";
            }
            return x.Groups[2].Value.Split(':').Length >= 3 ? x.Groups[2].Value.Split(':')[1] : x.Groups[2].Value;
        });
    }

    private Col? ResolveShelf(TabDatasource ds, SourceView view, TabShelf s, out string? why)
    {
        why = null;
        var field = ds.Fields.FirstOrDefault(f => f.Name == s.Field);
        var calc = CalcsOf(ds.Name).FirstOrDefault(c => c.Name == s.Field);
        var tabCalc = ds.Calcs.FirstOrDefault(c => c.Name == s.Field);
        if (field is null && calc is null)
        {
            if (s.Field == "Number of Records")
                return new Col("COUNT(*)", "記錄數", true, "integer", null, null, false);
            why = s.Field;
            return null;
        }
        string label;
        string? dataType;
        string? format;
        string column;
        if (calc is not null)
        {
            label = calc.Caption;
            dataType = tabCalc?.DataType;
            format = tabCalc?.Format;
            if (calc.Sql is null || calc.Status is CalcStatus.Unsupported or CalcStatus.NeedsAi)
            {
                why = $"{calc.Caption}（計算欄位{(calc.Status == CalcStatus.Unsupported ? "不轉換" : "還沒轉換")}）";
                return null;
            }
            if (calc.Aggregate)
            {
                var missing = ReferencedColumns(calc.Sql).Where(c => !view.Columns.Contains(c)).ToList();
                if (missing.Count > 0) { why = $"{calc.Caption}（欄位沒有對應：{string.Join("、", missing)}）"; return null; }
                return new Col($"({calc.Sql})", label, true, dataType, format, null, false);
            }
            column = CalcColumn(ds, calc);
        }
        else
        {
            label = field!.Label;
            dataType = field.DataType;
            format = field.Format;
            column = field.Name;
        }
        if (!view.Columns.Contains(column))
        {
            why = $"{label}（欄位沒有對應）";
            return null;
        }
        var q = Q(column);
        var fieldRef = calc is null && view.FieldRefs.TryGetValue(column, out var fr) ? $"{fr.Dataset}.{fr.Column}" : null;
        var (sql, measure, date, aliasSuffix) = s.Derivation switch
        {
            "none" => (q, false, dataType is "date" or "datetime", ""),
            "sum" => ($"SUM({q})", true, false, ""),
            "avg" => ($"AVG({q})", true, false, "（平均）"),
            "min" => ($"MIN({q})", true, false, "（最小）"),
            "max" => ($"MAX({q})", true, false, "（最大）"),
            "med" => ($"MEDIAN({q})", true, false, "（中位數）"),
            "cnt" => ($"COUNT({q})", true, false, "（計數）"),
            "ctd" => ($"COUNT(DISTINCT {q})", true, false, "（不重複計數）"),
            "attr" => ($"MIN({q})", false, false, ""),
            "usr" => ($"SUM({q})", true, false, ""),
            "tyr" => ($"DATE_TRUNC('year', {q})", false, true, ""),
            "tqr" => ($"DATE_TRUNC('quarter', {q})", false, true, ""),
            "tmn" => ($"DATE_TRUNC('month', {q})", false, true, ""),
            "twk" => ($"DATE_TRUNC('week', {q})", false, true, ""),
            "tdy" => ($"CAST({q} AS DATE)", false, true, ""),
            "yr" => ($"YEAR({q})", false, false, "（年）"),
            "qr" => ($"QUARTER({q})", false, false, "（季）"),
            "mn" => ($"MONTH({q})", false, false, "（月）"),
            "wk" => ($"WEEK({q})", false, false, "（週）"),
            "dy" => ($"DAY({q})", false, false, "（日）"),
            "wd" => ($"DAYOFWEEK({q})", false, false, "（星期）"),
            _ => (null as string, false, false, ""),
        };
        if (sql is null)
        {
            why = $"{label}（{s.Derivation} 不支援）";
            return null;
        }
        // 日期欄位一定是維度
        if (s.Derivation == "none" && field is not null && field.Role == "measure" && s.Kind == "qk") { sql = $"SUM({q})"; measure = true; }
        return new Col(sql, label + aliasSuffix, measure, measure ? "real" : dataType, measure ? format : null, measure || date ? null : fieldRef, date);
    }

    /// <summary>用在排序或前 N 名的 Tableau 運算式（例如 SUM([sales])）。</summary>
    private string? ConvertExpression(TabDatasource ds, string formula)
    {
        var converter = MigrationCalcs.Converter(ds, record.Calcs, paramNames);
        var r = converter.Convert(formula);
        return r.Status == CalcStatus.Rule ? r.Sql : null;
    }

    private static ValueFormat? FormatOf(string? format) => format switch
    {
        null or "" => null,
        _ when format.StartsWith('p') => ValueFormat.Percent,
        _ when format.StartsWith('c') => ValueFormat.Currency,
        _ => ValueFormat.Number,
    };

    private static string SqlLiteral(string v) =>
        double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && !v.StartsWith('0') ? v : "'" + v.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string RangeLiteral(string v)
    {
        v = v.Trim();
        if (v.StartsWith('#') && v.EndsWith('#'))
        {
            var d = v.Trim('#').Replace("'", "''", StringComparison.Ordinal);
            return d.Contains(':') ? $"TIMESTAMP '{d}'" : $"DATE '{d}'";
        }
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? v : SqlLiteral(TableauWorkbookParser.Literal(v));
    }

    internal static string Q(string name) => TableauCalcConverter.Quote(name);

    /// <summary>轉成 SQL 識別字（小寫英數與 _）。</summary>
    internal static string Identifier(string s, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant())
            sb.Append(ch is >= 'a' and <= 'z' or >= '0' and <= '9' ? ch : '_');
        var id = Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
        if (id.Length == 0) id = fallback;
        if (char.IsDigit(id[0])) id = "t_" + id;
        return id.Length > 60 ? id[..60] : id;
    }
}
