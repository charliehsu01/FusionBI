using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace FusionBI.Application.Uploads;

/// <summary>讀出來的原始表格：每格都是文字（Excel 的數字、日期已轉成標準文字）。</summary>
public sealed record RawTable(
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    IReadOnlyList<string> Sheets,
    string? Sheet,
    string? Encoding,
    string? Delimiter);

public sealed class UnsupportedFileException(string message) : Exception(message);

/// <summary>
/// 讀 CSV / TSV / Excel（.xlsx）。不依賴外部套件：
/// CSV 自動判斷編碼（UTF-8 / Big5，台灣常見）與分隔符號；xlsx 直接讀壓縮檔裡的 XML。
/// </summary>
public static class TabularFileReader
{
    static TabularFileReader() => System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static RawTable Read(byte[] bytes, string fileName, string? sheet = null, string? encoding = null)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".xlsx" or ".xlsm" => ReadXlsx(bytes, sheet),
            ".xls" => throw new UnsupportedFileException("不支援舊版 Excel（.xls）。請在 Excel 用「另存新檔」存成 .xlsx 或 CSV 再上傳。"),
            ".csv" or ".tsv" or ".txt" => ReadCsv(bytes, encoding),
            _ when LooksLikeZip(bytes) => ReadXlsx(bytes, sheet),
            _ => throw new UnsupportedFileException($"不支援的檔案類型「{ext}」。請上傳 CSV 或 Excel（.xlsx）。"),
        };
    }

    private static bool LooksLikeZip(byte[] b) => b.Length > 4 && b[0] == 0x50 && b[1] == 0x4B;

    // ───────────────────────── CSV ─────────────────────────

    public static RawTable ReadCsv(byte[] bytes, string? encodingName = null)
    {
        var (text, enc) = Decode(bytes, encodingName);
        var delimiter = DetectDelimiter(text);
        var rows = ParseCsv(text, delimiter);
        return new RawTable(rows, [], null, enc, delimiter == '\t' ? "tab" : delimiter.ToString());
    }

    /// <summary>有 BOM 照 BOM；能用 UTF-8 正確解碼就是 UTF-8；否則當成 Big5（Excel 在繁中 Windows 存的 CSV）。</summary>
    internal static (string Text, string Encoding) Decode(byte[] bytes, string? encodingName)
    {
        if (!string.IsNullOrWhiteSpace(encodingName) && !encodingName.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var e = encodingName.ToLowerInvariant() switch
            {
                "big5" or "cp950" => System.Text.Encoding.GetEncoding(950),
                "utf-16" => System.Text.Encoding.Unicode,
                _ => new UTF8Encoding(false),
            };
            return (e.GetString(bytes).TrimStart('\uFEFF'), e.WebName == "big5" || e.CodePage == 950 ? "big5" : e.WebName);
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "utf-8");
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "utf-16");
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "utf-16be");
        try
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes), "utf-8");
        }
        catch (DecoderFallbackException)
        {
            return (System.Text.Encoding.GetEncoding(950).GetString(bytes), "big5");
        }
    }

    /// <summary>看前幾列哪個分隔符號的欄數最一致。</summary>
    internal static char DetectDelimiter(string text)
    {
        var lines = text.Split('\n', 12).Take(10).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) return ',';
        var best = ','; var bestScore = -1;
        foreach (var d in new[] { ',', '\t', ';', '|' })
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, d)).ToList();
            if (counts[0] == 0) continue;
            var score = counts.Count(c => c == counts[0]) * 100 + counts[0];
            if (score > bestScore) { best = d; bestScore = score; }
        }
        return best;
    }

    private static int CountOutsideQuotes(string line, char d)
    {
        var n = 0; var q = false;
        foreach (var ch in line)
        {
            if (ch == '"') q = !q;
            else if (ch == d && !q) n++;
        }
        return n;
    }

    /// <summary>RFC 4180：雙引號包住的欄位可以有分隔符號、換行，"" 代表一個引號。</summary>
    internal static List<IReadOnlyList<string?>> ParseCsv(string text, char d)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var row = new List<string?>();
        var cell = new StringBuilder();
        var quoted = false; var wasQuoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(ch);
                continue;
            }
            if (ch == '"' && cell.Length == 0 && !wasQuoted) { quoted = true; wasQuoted = true; }
            else if (ch == d) { row.Add(Cell(cell, wasQuoted)); cell.Clear(); wasQuoted = false; }
            else if (ch == '\n' || ch == '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(Cell(cell, wasQuoted)); cell.Clear(); wasQuoted = false;
                rows.Add(row); row = [];
            }
            else cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(Cell(cell, wasQuoted)); rows.Add(row); }
        return rows;
    }

    private static string? Cell(StringBuilder sb, bool quoted)
    {
        var s = quoted ? sb.ToString() : sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }

    // ───────────────────────── Excel（.xlsx） ─────────────────────────

    public static RawTable ReadXlsx(byte[] bytes, string? sheetName)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var sheets = ReadSheetList(zip);
            if (sheets.Count == 0) throw new UnsupportedFileException("這個 Excel 檔沒有工作表。");
            var sheet = sheets.FindIndex(s => s.Name == sheetName) is var i and >= 0 ? sheets[i] : sheets[0];
            var shared = ReadSharedStrings(zip);
            var dateStyles = ReadDateStyles(zip);
            var entry = zip.GetEntry(sheet.Path) ?? throw new UnsupportedFileException($"讀不到工作表「{sheet.Name}」。");
            using var stream = entry.Open();
            var rows = ReadSheet(stream, shared, dateStyles);
            return new RawTable(rows, sheets.Select(s => s.Name).ToList(), sheet.Name, null, null);
        }
        catch (InvalidDataException)
        {
            throw new UnsupportedFileException("檔案不是有效的 Excel（.xlsx），可能已損壞或有密碼保護。");
        }
    }

    private static XmlReader Xml(Stream s) => XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = false });

    private static List<(string Name, string Path)> ReadSheetList(ZipArchive zip)
    {
        var rels = new Dictionary<string, string>();
        if (zip.GetEntry("xl/_rels/workbook.xml.rels") is { } relEntry)
        {
            using var r = Xml(relEntry.Open());
            while (r.Read())
                if (r is { NodeType: XmlNodeType.Element, LocalName: "Relationship" })
                {
                    var target = r.GetAttribute("Target") ?? "";
                    target = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
                    rels[r.GetAttribute("Id") ?? ""] = target.Replace("xl/./", "xl/");
                }
        }
        var list = new List<(string, string)>();
        var wb = zip.GetEntry("xl/workbook.xml") ?? throw new UnsupportedFileException("檔案不是有效的 Excel（.xlsx）。");
        using (var r = Xml(wb.Open()))
        {
            var i = 0;
            while (r.Read())
                if (r is { NodeType: XmlNodeType.Element, LocalName: "sheet" })
                {
                    i++;
                    var rid = r.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") ?? "";
                    var path = rels.TryGetValue(rid, out var p) ? p : $"xl/worksheets/sheet{i}.xml";
                    if (r.GetAttribute("state") is "hidden" or "veryHidden") continue;
                    list.Add((r.GetAttribute("name") ?? $"工作表{i}", path));
                }
        }
        return list;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } entry) return list;
        using var r = Xml(entry.Open());
        StringBuilder? sb = null;
        var inPhonetic = false;
        var more = r.Read();
        while (more)
        {
            if (r is { NodeType: XmlNodeType.Element, LocalName: "t" } && sb is not null && !inPhonetic)
            {
                // ReadElementContentAsString 已經移到下一個節點，不要再 Read，免得跳過 </si>
                sb.Append(r.ReadElementContentAsString());
                more = !r.EOF;
                continue;
            }
            if (r.NodeType == XmlNodeType.Element)
            {
                if (r.LocalName == "si") sb = new StringBuilder();
                else if (r.LocalName == "rPh") inPhonetic = !r.IsEmptyElement; // 注音 / 振假名不是內容
            }
            else if (r.NodeType == XmlNodeType.EndElement)
            {
                if (r.LocalName == "si" && sb is not null) { list.Add(sb.ToString()); sb = null; }
                else if (r.LocalName == "rPh") inPhonetic = false;
            }
            more = r.Read();
        }
        return list;
    }

    /// <summary>哪些儲存格樣式是日期格式（Excel 的日期其實是數字，要看格式才知道）。</summary>
    private static HashSet<int> ReadDateStyles(ZipArchive zip)
    {
        var result = new HashSet<int>();
        if (zip.GetEntry("xl/styles.xml") is not { } entry) return result;
        var custom = new Dictionary<int, string>();
        var xfFormats = new List<int>();
        using (var r = Xml(entry.Open()))
        {
            var inCellXfs = false;
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.Element)
                {
                    if (r.LocalName == "numFmt" && int.TryParse(r.GetAttribute("numFmtId"), out var id)) custom[id] = r.GetAttribute("formatCode") ?? "";
                    else if (r.LocalName == "cellXfs") inCellXfs = !r.IsEmptyElement;
                    else if (r.LocalName == "xf" && inCellXfs) xfFormats.Add(int.TryParse(r.GetAttribute("numFmtId"), out var f) ? f : 0);
                }
                else if (r is { NodeType: XmlNodeType.EndElement, LocalName: "cellXfs" }) inCellXfs = false;
            }
        }
        for (var i = 0; i < xfFormats.Count; i++)
        {
            var f = xfFormats[i];
            if (f is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58
                || (custom.TryGetValue(f, out var code) && IsDateFormat(code)))
                result.Add(i);
        }
        return result;
    }

    internal static bool IsDateFormat(string code)
    {
        // 去掉引號內的文字、[紅色] 之類的標記與跳脫字元，再看有沒有年月日時
        var s = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.|_.|\\*.", "");
        return s.IndexOfAny(['y', 'Y', 'd', 'D', 'h', 'H', 'e']) >= 0 || (s.Contains('m') && !s.Contains('0') && !s.Contains('#'));
    }

    private static List<IReadOnlyList<string?>> ReadSheet(Stream stream, List<string> shared, HashSet<int> dateStyles)
    {
        var rows = new List<IReadOnlyList<string?>>();
        using var r = Xml(stream);
        List<string?>? row = null;
        var rowIndex = 0;
        while (r.Read())
        {
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "row")
            {
                // 空白列在 XML 裡會跳過，用 r 屬性補回來，列號才會和 Excel 一致
                var rn = int.TryParse(r.GetAttribute("r"), out var n) ? n : rowIndex + 1;
                while (rowIndex < rn - 1) { rows.Add([]); rowIndex++; }
                row = [];
                rowIndex = rn;
                if (r.IsEmptyElement) { rows.Add(row); row = null; }
            }
            else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "row" && row is not null)
            {
                rows.Add(row);
                row = null;
            }
            else if (r.NodeType == XmlNodeType.Element && r.LocalName == "c" && row is not null)
            {
                var col = ColumnIndex(r.GetAttribute("r")) ?? row.Count;
                var type = r.GetAttribute("t");
                var style = int.TryParse(r.GetAttribute("s"), out var st) ? st : 0;
                string? raw = null;
                if (!r.IsEmptyElement)
                {
                    // 讀到 </c> 為止（停在 </c>，外層迴圈的 Read 才會正確往下）
                    var depth = r.Depth;
                    var text = new StringBuilder();
                    r.Read();
                    while (!r.EOF && !(r.NodeType == XmlNodeType.EndElement && r.Depth == depth))
                    {
                        if (r.NodeType == XmlNodeType.Element && (r.LocalName == "v" || (r.LocalName == "t" && type == "inlineStr")))
                            text.Append(r.ReadElementContentAsString());
                        else if (!r.Read()) break;
                    }
                    raw = text.ToString();
                }
                var value = type switch
                {
                    "s" => int.TryParse(raw, out var si) && si >= 0 && si < shared.Count ? shared[si] : null,
                    "b" => raw == "1" ? "TRUE" : raw == "0" ? "FALSE" : raw,
                    "e" => null, // #N/A、#DIV/0! 之類
                    "str" or "inlineStr" => raw,
                    _ => dateStyles.Contains(style) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial)
                        ? FromSerial(serial) : raw,
                };
                while (row.Count < col) row.Add(null);
                if (row.Count == col) row.Add(string.IsNullOrEmpty(value) ? null : value);
                else row[col] = string.IsNullOrEmpty(value) ? null : value;
            }
        }
        return rows;
    }

    /// <summary>"BC12" → 54（從 0 開始）。</summary>
    internal static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        var n = 0; var any = false;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') { n = n * 26 + (ch - 'A' + 1); any = true; }
            else break;
        }
        return any ? n - 1 : null;
    }

    /// <summary>Excel 日期序號 → yyyy-MM-dd（有時間就帶時間）。</summary>
    internal static string FromSerial(double serial)
    {
        var dt = new DateTime(1899, 12, 30).AddDays(serial);
        var hasTime = Math.Abs(serial - Math.Floor(serial)) > 1e-9;
        return hasTime ? dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
