using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FusionBI.Application.Migrations;

/// <summary>
/// 讀 Tableau 工作簿（.twb 或封裝的 .twbx），產生 <see cref="TableauManifest"/>。
/// 只讀 XML 結構：.twbx 裡的擷取檔（.hyper / .tde）不解壓、不讀；XML 禁止 DTD 與外部實體（防 XXE）。
/// </summary>
public static partial class TableauWorkbookParser
{
    /// <summary>上傳檔案的大小上限。</summary>
    public const long MaxFileBytes = 100L * 1024 * 1024;
    /// <summary>工作簿 XML 解壓後的大小上限（防 zip bomb）。</summary>
    public const long MaxXmlBytes = 50L * 1024 * 1024;
    private const int MaxZipEntries = 10_000;

    [GeneratedRegex(@"\[((?:[^\]]|\]\])+)\]\.\[((?:[^\]]|\]\])+)\]")]
    private static partial Regex QualifiedRef();

    /// <summary>依副檔名解析 .twb 或 .twbx。格式不對時丟 <see cref="TableauFormatException"/>。</summary>
    public static TableauManifest Parse(Stream content, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(fileName);
        return ext switch
        {
            ".twb" => ParseXml(ReadLimited(content, MaxXmlBytes), name, hasExtract: false),
            ".twbx" => ParsePackaged(content, name),
            _ => throw new TableauFormatException("只支援 Tableau 工作簿（.twb 或 .twbx）。"),
        };
    }

    private static TableauManifest ParsePackaged(Stream content, string name)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { throw new TableauFormatException("這個 .twbx 不是有效的封裝工作簿（無法解壓縮）。"); }
        using (zip)
        {
            if (zip.Entries.Count > MaxZipEntries) throw new TableauFormatException("封裝工作簿裡的檔案太多。");
            // 只看工作簿 XML，路徑不用來寫檔，所以不會有跳出資料夾的問題
            var twb = zip.Entries.Where(e => e.FullName.EndsWith(".twb", StringComparison.OrdinalIgnoreCase))
                          .OrderBy(e => e.FullName.Count(c => c is '/' or '\\'))
                          .FirstOrDefault()
                      ?? throw new TableauFormatException("封裝工作簿裡找不到 .twb 工作簿。");
            if (twb.Length > MaxXmlBytes) throw new TableauFormatException("工作簿 XML 太大（上限 50 MB）。");
            var hasExtract = zip.Entries.Any(e => e.FullName.EndsWith(".hyper", StringComparison.OrdinalIgnoreCase) ||
                                                  e.FullName.EndsWith(".tde", StringComparison.OrdinalIgnoreCase));
            using var s = twb.Open();
            return ParseXml(ReadLimited(s, MaxXmlBytes), name, hasExtract);
        }
    }

    private static byte[] ReadLimited(Stream s, long max)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (ms.Length + n > max) throw new TableauFormatException("工作簿 XML 太大（上限 50 MB）。");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    public static TableauManifest ParseXml(byte[] xml, string workbookName, bool hasExtract)
    {
        XDocument doc;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlBytes,
            IgnoreComments = true,
        };
        try
        {
            using var ms = new MemoryStream(xml);
            using var reader = XmlReader.Create(ms, settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex) when (ex.Message.Contains("DTD", StringComparison.Ordinal))
        {
            throw new TableauFormatException("工作簿 XML 不能有 DTD（文件類型宣告），這不是 Tableau 產生的工作簿。");
        }
        catch (XmlException ex)
        {
            throw new TableauFormatException($"工作簿 XML 格式錯誤：{ex.Message}");
        }
        var root = doc.Root;
        if (root is null || root.Name.LocalName != "workbook") throw new TableauFormatException("這不是 Tableau 工作簿（最外層不是 workbook）。");

        var m = new TableauManifest { WorkbookName = workbookName, SourceBuild = Attr(root, "source-build"), HasExtract = hasExtract };
        var dss = Child(root, "datasources");
        foreach (var ds in Children(dss, "datasource"))
        {
            if (Attr(ds, "name") == "Parameters") ReadParameters(ds, m);
            else m.Datasources.Add(ReadDatasource(ds));
        }
        if (m.Datasources.Any(d => d.HasExtract)) m.HasExtract = true;

        var hidden = Children(Child(root, "windows"), "window")
            .Where(w => Attr(w, "class") == "worksheet" && Attr(w, "hidden") == "true")
            .Select(w => Attr(w, "name")).ToHashSet(StringComparer.Ordinal);
        foreach (var ws in Children(Child(root, "worksheets"), "worksheet"))
        {
            var sheet = ReadWorksheet(ws);
            sheet.Hidden = hidden.Contains(sheet.Name);
            m.Worksheets.Add(sheet);
        }
        foreach (var d in Children(Child(root, "dashboards"), "dashboard"))
            m.Dashboards.Add(ReadDashboard(d));
        foreach (var a in Children(Child(root, "actions"), "action"))
            m.Actions.Add(ReadAction(a));

        if (m.HasExtract) m.Notes.Add("工作簿有資料擷取（.hyper）：不會讀取擷取的資料，新報表直接查詢對應的資料來源。");
        if (m.Datasources.Count == 0) m.Notes.Add("工作簿沒有資料來源。");
        return m;
    }

    // ── 參數 ──

    private static void ReadParameters(XElement ds, TableauManifest m)
    {
        foreach (var c in Children(ds, "column"))
        {
            var p = new TabParameter
            {
                Name = Unbracket(Attr(c, "name") ?? ""),
                Caption = Attr(c, "caption") ?? Unbracket(Attr(c, "name") ?? ""),
                DataType = Attr(c, "datatype") ?? "string",
                Value = Attr(c, "value"),
            };
            foreach (var mem in Children(Child(c, "members"), "member"))
                if (Attr(mem, "value") is { } v) p.Members.Add(Literal(v));
            if (Child(c, "range") is { } r) { p.Min = Attr(r, "min"); p.Max = Attr(r, "max"); }
            m.Parameters.Add(p);
        }
    }

    // ── 資料來源 ──

    private static TabDatasource ReadDatasource(XElement ds)
    {
        var d = new TabDatasource { Name = Attr(ds, "name") ?? "", Caption = Attr(ds, "caption") ?? Attr(ds, "name") ?? "" };
        var conn = Child(ds, "connection");
        if (conn is not null)
        {
            var inner = Attr(conn, "class") == "federated"
                ? conn.Descendants().FirstOrDefault(e => e.Name.LocalName == "connection" && e.Parent?.Name.LocalName == "named-connection")
                : conn;
            if (inner is not null)
            {
                d.ConnectionClass = Attr(inner, "class");
                d.Server = Attr(inner, "server");
                d.Database = Attr(inner, "dbname");
            }
        }
        d.HasExtract = Child(ds, "extract") is { } ex && Attr(ex, "enabled") != "false";

        // 資料表：連線裡與物件模型裡的 relation（type=table / text）
        var tables = new Dictionary<string, TabTable>(StringComparer.Ordinal);
        foreach (var rel in ds.Descendants().Where(e => Is(e, "relation")))
        {
            var type = Attr(rel, "type");
            var id = Attr(rel, "name");
            if (id is null || tables.ContainsKey(id)) continue;
            if (type == "table") tables[id] = new TabTable { Id = id, Table = TableName(Attr(rel, "table")) };
            else if (type == "text") tables[id] = new TabTable { Id = id, CustomSql = rel.Value.Trim() };
        }

        // 欄位：metadata-records 記錄每個欄位屬於哪張表、在資料庫的名稱
        var localToTable = new Dictionary<string, (string Table, string Remote)>(StringComparer.Ordinal);
        var records = conn?.Descendants().Where(e => e.Name.LocalName == "metadata-record" && Attr(e, "class") == "column") ?? [];
        foreach (var rec in records)
        {
            var remote = Text(rec, "remote-name");
            var local = Unbracket(Text(rec, "local-name") ?? "");
            var parent = Unbracket(Text(rec, "parent-name") ?? "");
            if (remote is null || local.Length == 0) continue;
            if (!tables.TryGetValue(parent, out var t))
            {
                t = new TabTable { Id = parent };
                tables[parent] = t;
            }
            t.Columns.Add(new TabColumn { Remote = remote, Local = local, DataType = Text(rec, "local-type") ?? "string" });
            localToTable[local] = (parent, remote);
        }
        d.Tables.AddRange(tables.Values.Where(t => t.Columns.Count > 0 || t.Table is not null || t.CustomSql is not null));

        // 關聯：新版的物件模型（relationship）優先，否則用舊版的 join
        var graph = ds.Elements().FirstOrDefault(e => Is(e, "object-graph"));
        var relationships = graph?.Descendants().Where(e => e.Name.LocalName == "relationship").ToList() ?? [];
        if (relationships.Count > 0)
        {
            foreach (var r in relationships)
            {
                var ops = r.Element("expression")?.Elements("expression").Select(e => Unbracket(Attr(e, "op") ?? "")).ToList() ?? [];
                if (ops.Count != 2 || !localToTable.TryGetValue(ops[0], out var a) || !localToTable.TryGetValue(ops[1], out var b)) continue;
                d.Joins.Add(new TabJoin { LeftTable = a.Table, LeftColumn = a.Remote, RightTable = b.Table, RightColumn = b.Remote, Kind = "relationship" });
            }
        }
        else if (conn is not null)
        {
            foreach (var j in conn.Descendants().Where(e => Is(e, "relation") && Attr(e, "type") == "join"))
            {
                var kind = Attr(j, "join") ?? "inner";
                foreach (var eq in j.Elements("clause").SelectMany(c => c.Descendants("expression")).Where(e => Attr(e, "op") == "="))
                {
                    var ops = eq.Elements("expression").Select(e => Attr(e, "op") ?? "").ToList();
                    if (ops.Count != 2) continue;
                    var left = QualifiedRef().Match(ops[0]);
                    var right = QualifiedRef().Match(ops[1]);
                    if (!left.Success || !right.Success) continue;
                    d.Joins.Add(new TabJoin
                    {
                        LeftTable = Esc(left.Groups[1].Value), LeftColumn = Esc(left.Groups[2].Value),
                        RightTable = Esc(right.Groups[1].Value), RightColumn = Esc(right.Groups[2].Value), Kind = kind,
                    });
                }
            }
        }

        // 欄位與計算欄位
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in Children(ds, "column"))
        {
            var name = Unbracket(Attr(c, "name") ?? "");
            if (name.Length == 0 || name.StartsWith(':') || name.StartsWith("__tableau_internal", StringComparison.Ordinal)) continue;
            if (Attr(c, "datatype") == "table") continue;
            seen.Add(name);
            var calc = Child(c, "calculation");
            if (calc is not null)
            {
                var cls = Attr(calc, "class");
                d.Calcs.Add(new TabCalc
                {
                    Name = name,
                    Caption = Attr(c, "caption") ?? name,
                    DataType = Attr(c, "datatype") ?? "string",
                    Role = Attr(c, "role") ?? "dimension",
                    // 群組（categorical-bin）與分組（bin）沒有公式：留空，轉換時列為無法轉換
                    Formula = cls == "tableau" ? Attr(calc, "formula") ?? "" : "",
                    Format = Attr(c, "default-format"),
                });
                continue;
            }
            var f = new TabField
            {
                Name = name,
                Caption = Attr(c, "caption"),
                DataType = Attr(c, "datatype") ?? "string",
                Role = Attr(c, "role") ?? "dimension",
                Format = Attr(c, "default-format"),
                Hidden = Attr(c, "hidden") == "true",
                SemanticRole = Attr(c, "semantic-role"),
            };
            foreach (var al in Children(Child(c, "aliases"), "alias"))
                if (Attr(al, "key") is { } k && Attr(al, "value") is { } v) f.Aliases[Literal(k)] = v;
            d.Fields.Add(f);
        }
        // 沒有另外設定（沒有 <column>）的原始欄位
        foreach (var t in d.Tables)
            foreach (var col in t.Columns.Where(col => !seen.Contains(col.Local)))
            {
                seen.Add(col.Local);
                d.Fields.Add(new TabField
                {
                    Name = col.Local,
                    DataType = col.DataType,
                    Role = col.DataType is "integer" or "real" ? "measure" : "dimension",
                });
            }

        foreach (var f in Children(ds, "filter"))
        {
            var col = Unbracket(Attr(f, "column") ?? "");
            var label = d.Calcs.FirstOrDefault(c => c.Name == col)?.Caption ?? d.Fields.FirstOrDefault(x => x.Name == col)?.Label ?? col;
            d.Filters.Add(label);
        }
        return d;
    }

    // ── 工作表 ──

    private static TabWorksheet ReadWorksheet(XElement ws)
    {
        var s = new TabWorksheet { Name = Attr(ws, "name") ?? "" };
        var title = Child(Child(ws, "layout-options"), "title");
        if (title is not null)
        {
            var text = string.Concat(title.Descendants("run").Select(r => r.Value)).Trim();
            if (text.Length > 0) s.Title = text;
        }
        var table = Child(ws, "table");
        var view = Child(table, "view");
        s.Datasources = Children(Child(view, "datasources"), "datasource")
            .Select(e => Attr(e, "name") ?? "").Where(n => n.Length > 0 && n != "Parameters").ToList();
        var pane = Child(Child(table, "panes"), "pane");
        s.Mark = Attr(Child(pane, "mark"), "class") ?? "Automatic";
        foreach (var enc in Child(pane, "encodings")?.Elements() ?? [])
            if (Attr(enc, "column") is { } col && ParseShelf(col) is { } f)
                s.Encodings.Add(new TabEncoding { Kind = enc.Name.LocalName, Field = f });
        s.Rows = ParseShelves(Child(table, "rows")?.Value);
        s.Cols = ParseShelves(Child(table, "cols")?.Value);

        foreach (var f in Children(view, "filter"))
        {
            var field = ParseShelf(Attr(f, "column") ?? "");
            if (field is null) continue;
            s.Filters.Add(ReadFilter(f, field));
        }
        foreach (var so in Children(view, "sort"))
        {
            var field = ParseShelf(Attr(so, "column") ?? "");
            if (field is null) continue;
            s.Sorts.Add(new TabSort
            {
                Field = field,
                Using = Attr(so, "using") is { } u ? ParseShelf(u) : null,
                Descending = string.Equals(Attr(so, "direction"), "DESC", StringComparison.OrdinalIgnoreCase),
            });
        }
        return s;
    }

    private static TabFilter ReadFilter(XElement f, TabShelf field)
    {
        var filter = new TabFilter { Field = field };
        if (Attr(f, "class") == "quantitative")
        {
            filter.Kind = "range";
            filter.Min = Child(f, "min")?.Value;
            filter.Max = Child(f, "max")?.Value;
            return filter;
        }
        var top = f.Descendants("groupfilter").FirstOrDefault(g => Attr(g, "function") == "end" && Attr(g, "count") is not null);
        if (top is not null)
        {
            filter.Kind = "top";
            filter.TopCount = Attr(top, "count");
            var order = top.Descendants("groupfilter").FirstOrDefault(g => Attr(g, "function") == "order");
            filter.TopBy = Attr(order, "expression");
            filter.TopDescending = !string.Equals(Attr(order, "direction"), "ASC", StringComparison.OrdinalIgnoreCase);
            if (Attr(top, "end") == "bottom") filter.TopDescending = !filter.TopDescending;
            return filter;
        }
        var members = f.Descendants("groupfilter").Where(g => Attr(g, "function") == "member" && Attr(g, "member") is not null).ToList();
        if (members.Count > 0)
        {
            filter.Kind = "members";
            filter.Members = members.Select(g => Literal(Attr(g, "member")!)).ToList();
            var first = f.Element("groupfilter");
            filter.Exclude = Attr(first, "function") == "except" ||
                             first?.Attribute(XName.Get("ui-enumeration", UserNs))?.Value == "exclusive";
        }
        return filter;
    }

    private const string UserNs = "http://www.tableausoftware.com/xml/user";

    internal static List<TabShelf> ParseShelves(string? text)
    {
        var list = new List<TabShelf>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (Match m in QualifiedRef().Matches(text))
            list.Add(Shelf(Esc(m.Groups[1].Value), Esc(m.Groups[2].Value)));
        return list;
    }

    internal static TabShelf? ParseShelf(string text)
    {
        var m = QualifiedRef().Match(text);
        return m.Success ? Shelf(Esc(m.Groups[1].Value), Esc(m.Groups[2].Value)) : null;
    }

    private static TabShelf Shelf(string ds, string instance)
    {
        var s = new TabShelf { Datasource = ds, Instance = instance, Field = instance };
        var parts = instance.Split(':');
        // [:Measure Names]、[Multiple Values]、[Latitude (generated)]：不是 derivation:欄位:型別
        if (instance.StartsWith(':') || parts.Length < 3) return s;
        s.Derivation = parts[0];
        s.Kind = parts[^1];
        // 快速表計算：cum:sum:sales:qk
        s.Field = parts.Length >= 4 ? string.Join(":", parts[2..^1]) : string.Join(":", parts[1..^1]);
        return s;
    }

    // ── 儀表板 ──

    private static TabDashboard ReadDashboard(XElement d)
    {
        var dash = new TabDashboard { Name = Attr(d, "name") ?? "", IsStory = Attr(d, "type-v2") == "storyboard" || Attr(d, "type") == "storyboard" };
        var size = Child(d, "size");
        if (size is not null && Attr(size, "sizing_mode") != "automatic")
        {
            dash.Width = Int(Attr(size, "maxwidth")) ?? Int(Attr(size, "minwidth"));
            dash.Height = Int(Attr(size, "maxheight")) ?? Int(Attr(size, "minheight"));
        }
        if (dash.IsStory)
        {
            dash.StoryPoints = d.Descendants("story-point").Select(p => Attr(p, "captured-sheet") ?? "").Where(n => n.Length > 0).ToList();
            return dash;
        }
        foreach (var z in Child(d, "zones")?.Descendants("zone") ?? [])
        {
            var type = Attr(z, "type-v2") ?? Attr(z, "type");
            if (type is "layout-basic" or "layout-flow") continue;
            var zone = new TabZone
            {
                Type = type ?? (Attr(z, "name") is not null ? "worksheet" : "blank"),
                Name = Attr(z, "name"),
                Param = Attr(z, "param"),
                X = Int(Attr(z, "x")) ?? 0,
                Y = Int(Attr(z, "y")) ?? 0,
                W = Int(Attr(z, "w")) ?? 0,
                H = Int(Attr(z, "h")) ?? 0,
                Floating = Attr(z, "is-floating") == "true" || z.Parent?.Name.LocalName == "zones" && type is null,
            };
            if (zone.Type == "text")
                zone.Text = string.Join("\n", z.Descendants("run").Select(r => r.Value)).Trim();
            if (zone.Type == "web") zone.Param = Attr(z, "url") ?? zone.Param;
            dash.Zones.Add(zone);
        }
        return dash;
    }

    private static TabAction ReadAction(XElement a)
    {
        var cmd = Attr(Child(a, "command"), "command");
        var source = Child(a, "source");
        return new TabAction
        {
            Name = Attr(a, "caption") ?? Unbracket(Attr(a, "name") ?? ""),
            Kind = Child(a, "link") is not null ? "url" : cmd switch
            {
                "tsc:tsl-filter" => "filter",
                "tsc:brush" => "highlight",
                _ => "other",
            },
            SourceDashboard = Attr(source, "dashboard"),
            SourceSheet = Attr(source, "worksheet"),
        };
    }

    // ── 小工具 ──

    /// <summary>Tableau 2020.2 之後的元素名稱會加上 _.fcp.…true... 前綴，只比對最後的名稱。</summary>
    private static bool Is(XElement e, string local) =>
        e.Name.LocalName == local || e.Name.LocalName.EndsWith("..." + local, StringComparison.Ordinal);

    private static XElement? Child(XElement? e, string local) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == local);

    private static IEnumerable<XElement> Children(XElement? e, string local) =>
        e?.Elements().Where(x => x.Name.LocalName == local) ?? [];

    private static string? Attr(XElement? e, string name) => e?.Attribute(name)?.Value;

    private static string? Text(XElement e, string child) => Child(e, child)?.Value;

    private static int? Int(string? s) => int.TryParse(s, out var v) ? v : null;

    /// <summary>[dbo].[orders] → dbo.orders</summary>
    private static string? TableName(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = Regex.Matches(s, @"\[((?:[^\]]|\]\])+)\]").Select(m => Esc(m.Groups[1].Value)).ToList();
        return parts.Count > 0 ? string.Join(".", parts) : s;
    }

    internal static string Unbracket(string s)
    {
        s = s.Trim();
        return s.Length >= 2 && s[0] == '[' && s[^1] == ']' ? Esc(s[1..^1]) : s;
    }

    private static string Esc(string s) => s.Replace("]]", "]", StringComparison.Ordinal);

    /// <summary>"北區" 或 '北區' → 北區（成員值、別名的 key）。</summary>
    internal static string Literal(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '\'' && s[^1] == '\''))
            return s[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal).Replace("''", "'", StringComparison.Ordinal);
        return s;
    }
}

public sealed class TableauFormatException(string message) : ArgumentException(message);
