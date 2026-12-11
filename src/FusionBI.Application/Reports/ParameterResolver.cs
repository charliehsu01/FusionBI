using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Domain.Reports;

namespace FusionBI.Application.Reports;

/// <summary>解析報表參數（含相對日期），並把 {{param}} 代入 dataset 參數。</summary>
public static partial class ParameterResolver
{
    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex Template();

    [GeneratedRegex(@"\$([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex SqlParam();

    [GeneratedRegex(@"^today\s*([+-])\s*(\d+)$")]
    private static partial Regex RelativeDay();

    public static Dictionary<string, JsonNode?> Resolve(
        IReadOnlyList<ReportParameter> definitions,
        IReadOnlyDictionary<string, JsonNode?>? values,
        DateOnly today)
    {
        var result = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var p in definitions)
        {
            JsonNode? v = values is not null && values.TryGetValue(p.Name, out var given) && !IsEmpty(given)
                ? given!.DeepClone()
                : p.Default?.DeepClone();

            if (v is JsonValue jv && jv.TryGetValue<string>(out var s))
            {
                if (p.Type == ParameterType.Number &&
                    double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    v = JsonValue.Create(d);
                else if (p.Type == ParameterType.Date)
                    v = JsonValue.Create(ResolveDate(s, today));
            }
            result[p.Name] = v;
        }
        return result;
    }

    private static bool IsEmpty(JsonNode? n) =>
        n is null || (n is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s));

    /// <summary>支援 today、today-30、today+7、month_start、year_start、quarter_start 或 YYYY-MM-DD。</summary>
    public static string ResolveDate(string input, DateOnly today)
    {
        var t = input.Trim().ToLowerInvariant();
        DateOnly? d = t switch
        {
            "today" => today,
            "month_start" => new DateOnly(today.Year, today.Month, 1),
            "quarter_start" => new DateOnly(today.Year, ((today.Month - 1) / 3 * 3) + 1, 1),
            "year_start" => new DateOnly(today.Year, 1, 1),
            "year_end" => new DateOnly(today.Year, 12, 31),
            _ => null,
        };
        if (d is null)
        {
            var m = RelativeDay().Match(t);
            if (m.Success)
            {
                var n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                d = today.AddDays(m.Groups[1].Value == "-" ? -n : n);
            }
        }
        return d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? input;
    }

    /// <summary>遞迴代入 {{param}}。整個字串就是 {{param}} 時保留參數原本型別。</summary>
    public static JsonNode? ApplyTemplate(JsonNode? node, IReadOnlyDictionary<string, JsonNode?> parameters)
    {
        switch (node)
        {
            case JsonObject obj:
                var o = new JsonObject();
                foreach (var (k, v) in obj) o[k] = ApplyTemplate(v, parameters);
                return o;
            case JsonArray arr:
                return new JsonArray(arr.Select(x => ApplyTemplate(x, parameters)).ToArray());
            case JsonValue val when val.TryGetValue<string>(out var s):
                var whole = Template().Match(s);
                if (whole.Success && whole.Length == s.Length)
                    return parameters.TryGetValue(whole.Groups[1].Value, out var pv) ? pv?.DeepClone() : null;
                return JsonValue.Create(Template().Replace(s, m =>
                    parameters.TryGetValue(m.Groups[1].Value, out var p) && p is not null
                        ? (p is JsonValue pj && pj.TryGetValue<string>(out var ps) ? ps : p.ToJsonString())
                        : ""));
            default:
                return node?.DeepClone();
        }
    }

    public static JsonObject ApplyTemplate(JsonObject args, IReadOnlyDictionary<string, JsonNode?> parameters) =>
        (JsonObject)ApplyTemplate((JsonNode)args, parameters)!;

    /// <summary>找出 SQL 中引用的 $param，轉成 DB 參數值。</summary>
    public static Dictionary<string, object?> SqlParameters(string sql, IReadOnlyDictionary<string, JsonNode?> parameters, out List<string> missing)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        missing = [];
        foreach (var name in SqlParam().Matches(sql).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
        {
            if (parameters.TryGetValue(name, out var v)) result[name] = ToClr(v);
            else missing.Add(name);
        }
        return result;
    }

    public static object? ToClr(JsonNode? v)
    {
        if (v is not JsonValue jv) return v?.ToJsonString();
        if (jv.TryGetValue<bool>(out var b)) return b;
        if (jv.TryGetValue<long>(out var l)) return l;
        if (jv.TryGetValue<double>(out var d)) return d;
        if (jv.TryGetValue<string>(out var s))
        {
            if (s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt;
            return s;
        }
        return jv.ToJsonString();
    }
}
