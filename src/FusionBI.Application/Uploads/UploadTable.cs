using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FusionBI.Application.Uploads;

/// <summary>使用者在預覽時對某一欄的調整：改名、改型別、不匯入。</summary>
public sealed record ColumnChoice(string Source, string? Name = null, string? Type = null, bool Include = true);

public sealed record InferredColumn(string Source, string Name, string Type, int Blank, int Invalid);

/// <summary>轉換後的表格：欄位與有型別的資料列。</summary>
public sealed record TypedTable(IReadOnlyList<InferredColumn> Columns, List<JsonObject> Rows, IReadOnlyList<string> Warnings);

/// <summary>
/// 原始表格 → 有型別的資料：選標題列、整理欄名（空白補名、重複加編號）、推斷型別（數字 / 日期 / 是非 / 文字），再依使用者的調整轉換。
/// </summary>
public static partial class UploadTable
{
    public static readonly string[] Types = ["string", "number", "date", "boolean"];

    public static TypedTable Build(RawTable raw, int headerRow, IReadOnlyList<ColumnChoice>? choices)
    {
        var all = raw.Rows;
        var h = Math.Clamp(headerRow, 1, Math.Max(1, all.Count)) - 1;
        var header = h < all.Count ? all[h] : [];
        var data = all.Skip(h + 1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();

        // 欄數：標題或資料中最寬的一列，去掉右邊全空的欄
        var width = Math.Max(header.Count, data.Count == 0 ? 0 : data.Max(r => r.Count));
        while (width > 0 && string.IsNullOrWhiteSpace(At(header, width - 1)) && data.All(r => string.IsNullOrWhiteSpace(At(r, width - 1)))) width--;

        var sources = UniqueNames(Enumerable.Range(0, width).Select(i => At(header, i)?.Trim()).ToList());
        var warnings = new List<string>();
        var columns = new List<(int Index, InferredColumn Col)>();
        for (var i = 0; i < width; i++)
        {
            var choice = choices?.FirstOrDefault(c => c.Source == sources[i]);
            if (choice is { Include: false }) continue;
            var values = data.Select(r => At(r, i)).ToList();
            var type = choice?.Type is { } t && Types.Contains(t) ? t : Infer(values);
            columns.Add((i, new InferredColumn(sources[i], string.IsNullOrWhiteSpace(choice?.Name) ? sources[i] : choice!.Name!.Trim(), type, values.Count(string.IsNullOrWhiteSpace), 0)));
        }
        // 改名後也不能重複
        var finalNames = UniqueNames(columns.Select(c => c.Col.Name).ToList());

        var rows = new List<JsonObject>(data.Count);
        var invalid = new int[columns.Count];
        foreach (var r in data)
        {
            var o = new JsonObject();
            for (var k = 0; k < columns.Count; k++)
            {
                var text = At(r, columns[k].Index);
                var (node, ok) = Convert(text, columns[k].Col.Type);
                if (!ok) invalid[k]++;
                o[finalNames[k]] = node;
            }
            rows.Add(o);
        }

        var result = columns.Select((c, k) => c.Col with { Name = finalNames[k], Invalid = invalid[k] }).ToList();
        foreach (var c in result.Where(c => c.Invalid > 0))
            warnings.Add($"「{c.Name}」有 {c.Invalid:N0} 個值不是{TypeLabel(c.Type)}，已改成空白。");
        if (data.Count == 0) warnings.Add("標題列下面沒有資料。");
        return new TypedTable(result, rows, warnings);
    }

    public static string TypeLabel(string type) => type switch
    {
        "number" => "數字",
        "date" => "日期",
        "boolean" => "是非",
        _ => "文字",
    };

    private static string? At(IReadOnlyList<string?> row, int i) => i < row.Count ? row[i] : null;

    /// <summary>空白補「欄位N」，重複的加 _2、_3。</summary>
    internal static List<string> UniqueNames(List<string?> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            var baseName = string.IsNullOrWhiteSpace(names[i]) ? $"欄位{i + 1}" : names[i]!.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (baseName.Length > 64) baseName = baseName[..64];
            var name = baseName; var n = 2;
            while (!used.Add(name)) name = $"{baseName}_{n++}";
            result.Add(name);
        }
        return result;
    }

    /// <summary>全部（非空白）值都符合才判定為該型別；有前導 0 的代碼（郵遞區號、員編）保持文字。</summary>
    internal static string Infer(IReadOnlyList<string?> values)
    {
        var present = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        if (present.Count == 0) return "string";
        if (present.All(IsBool) && present.Any(v => !(v is "0" or "1"))) return "boolean";
        if (present.All(v => TryNumber(v, out _) && !LeadingZero(v))) return "number";
        if (present.All(v => TryDate(v, out _))) return "date";
        return "string";
    }

    private static bool LeadingZero(string v) => v.Length > 1 && v[0] == '0' && char.IsDigit(v[1]);

    private static bool IsBool(string v) => v.ToLowerInvariant() is "true" or "false" or "yes" or "no" or "y" or "n" or "是" or "否" or "1" or "0";

    internal static (JsonNode? Node, bool Ok) Convert(string? text, string type)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, true);
        var v = text.Trim();
        switch (type)
        {
            case "number":
                return TryNumber(v, out var d) ? (Math.Abs(d % 1) < 1e-12 && Math.Abs(d) < 9e15 ? JsonValue.Create((long)d) : JsonValue.Create(d), true) : (null, false);
            case "date":
                return TryDate(v, out var iso) ? (JsonValue.Create(iso), true) : (null, false);
            case "boolean":
                return v.ToLowerInvariant() switch
                {
                    "true" or "yes" or "y" or "是" or "1" => (JsonValue.Create(true), true),
                    "false" or "no" or "n" or "否" or "0" => (JsonValue.Create(false), true),
                    _ => (null, false),
                };
            default:
                return (JsonValue.Create(text), true);
        }
    }

    /// <summary>1,234.5、-12、$1,200、NT$300、(500) 都算數字；12% 轉成 0.12。</summary>
    internal static bool TryNumber(string v, out double d)
    {
        var s = v.Replace(",", "").Replace(" ", "");
        var negative = s.StartsWith('(') && s.EndsWith(')');
        if (negative) s = s[1..^1];
        s = CurrencyPrefix().Replace(s, "");
        var percent = s.EndsWith('%');
        if (percent) s = s[..^1];
        if (s.Length == 0 || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || !double.IsFinite(d))
        {
            d = 0;
            return false;
        }
        if (percent) d /= 100;
        if (negative) d = -d;
        return true;
    }

    [GeneratedRegex(@"^(NT\$|US\$|\$|＄|€|£|¥|￥)")]
    private static partial Regex CurrencyPrefix();

    [GeneratedRegex(@"^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})(?:[ T](\d{1,2}):(\d{2})(?::(\d{2})(?:\.\d+)?)?)?$")]
    private static partial Regex IsoLike();

    [GeneratedRegex(@"^(\d{2,3})[-/.](\d{1,2})[-/.](\d{1,2})$")]
    private static partial Regex RocDate();

    [GeneratedRegex(@"^(\d{4})年(\d{1,2})月(\d{1,2})日$")]
    private static partial Regex ChineseDate();

    /// <summary>2026-03-01、2026/3/1、2026-03-01 08:30、2026年3月1日、民國 115/03/01 → yyyy-MM-dd（有時間帶時間）。</summary>
    internal static bool TryDate(string v, out string iso)
    {
        iso = "";
        int y, mo, day, hh = 0, mi = 0, ss = 0;
        var hasTime = false;
        if (IsoLike().Match(v) is { Success: true } m)
        {
            (y, mo, day) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
            if (m.Groups[4].Success)
            {
                hasTime = true;
                (hh, mi) = (int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value));
                ss = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : 0;
            }
        }
        else if (ChineseDate().Match(v) is { Success: true } c)
            (y, mo, day) = (int.Parse(c.Groups[1].Value), int.Parse(c.Groups[2].Value), int.Parse(c.Groups[3].Value));
        else if (RocDate().Match(v) is { Success: true } r && int.Parse(r.Groups[1].Value) is >= 1 and <= 200)
            (y, mo, day) = (int.Parse(r.Groups[1].Value) + 1911, int.Parse(r.Groups[2].Value), int.Parse(r.Groups[3].Value));
        else return false;

        if (mo is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), mo) || hh > 23 || mi > 59 || ss > 59 || y is < 1900 or > 2200) return false;
        iso = hasTime && (hh, mi, ss) != (0, 0, 0)
            ? $"{y:D4}-{mo:D2}-{day:D2} {hh:D2}:{mi:D2}:{ss:D2}"
            : $"{y:D4}-{mo:D2}-{day:D2}";
        return true;
    }
}
