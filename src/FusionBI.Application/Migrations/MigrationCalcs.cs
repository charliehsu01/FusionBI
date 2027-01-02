using System.Text.RegularExpressions;

namespace FusionBI.Application.Migrations;

/// <summary>計算欄位的轉換：依相依順序用規則轉換，AI 與管理員改寫的結果保留。</summary>
public static partial class MigrationCalcs
{
    [GeneratedRegex(@"\[((?:[^\]]|\]\])+)\]")]
    private static partial Regex BracketRef();

    /// <summary>公式引用的欄位名稱（不含 [Parameters].[…] 的參數）。</summary>
    public static IEnumerable<string> References(string formula) =>
        BracketRef().Matches(formula).Select(x => x.Groups[1].Value.Replace("]]", "]", StringComparison.Ordinal))
            .Where(n => n != "Parameters").Distinct();

    /// <summary>建立這個資料來源用的轉換器：欄位名稱 → 衍生資料表的欄位；聚合的計算欄位直接帶入運算式。</summary>
    public static TableauCalcConverter Converter(TabDatasource ds, IEnumerable<CalcMapping> calcs, IReadOnlyDictionary<string, string> paramNames)
    {
        var mine = calcs.Where(c => c.Datasource == ds.Name).ToDictionary(c => c.Name, StringComparer.Ordinal);
        return new TableauCalcConverter(name =>
        {
            if (mine.TryGetValue(name, out var c))
            {
                if (c.Sql is null || c.Status is CalcStatus.Unsupported or CalcStatus.NeedsAi) return null;
                var type = ds.Calcs.FirstOrDefault(x => x.Name == name)?.DataType ?? "string";
                return c.Aggregate
                    ? new TableauCalcConverter.FieldInfo(name, type, Aggregate: true, InlineSql: c.Sql)
                    : new TableauCalcConverter.FieldInfo(MigrationReportBuilder.CalcColumn(ds, c), type);
            }
            var f = ds.Fields.FirstOrDefault(x => x.Name == name) ?? ds.Fields.FirstOrDefault(x => x.Caption == name);
            return f is null ? null : new TableauCalcConverter.FieldInfo(f.Name, f.DataType);
        }, p => paramNames.TryGetValue(p, out var n) ? n : null);
    }

    /// <summary>
    /// 重新轉換所有用規則轉換的計算欄位（第一次解析、或 AI 轉好一個之後讓依賴它的也能轉）。
    /// AI、管理員改寫與不轉換的保留原樣。
    /// </summary>
    public static void Recompute(MigrationRecord record, IReadOnlyDictionary<string, string> paramNames)
    {
        foreach (var ds in record.Manifest.Datasources)
        {
            foreach (var calc in ds.Calcs)
            {
                if (record.Calcs.Any(c => c.Datasource == ds.Name && c.Name == calc.Name)) continue;
                record.Calcs.Add(new CalcMapping { Datasource = ds.Name, Name = calc.Name, Caption = calc.Caption, Formula = calc.Formula, Status = CalcStatus.NeedsAi });
            }
            var pending = record.Calcs.Where(c => c.Datasource == ds.Name && c.Status is CalcStatus.Rule or CalcStatus.NeedsAi).ToList();
            foreach (var c in pending) { c.Status = CalcStatus.NeedsAi; c.Sql = null; }
            // 依相依順序：每一輪轉換依賴都已經有 SQL 的，直到沒有新的
            var progress = true;
            while (progress)
            {
                progress = false;
                var converter = Converter(ds, record.Calcs, paramNames);
                foreach (var c in pending.Where(c => c.Status == CalcStatus.NeedsAi).ToList())
                {
                    var r = converter.Convert(c.Formula);
                    if (r.Status == CalcStatus.NeedsAi && DependsOnPending(ds, c, record)) continue;
                    c.Status = r.Status;
                    c.Sql = r.Sql;
                    c.Aggregate = r.Aggregate;
                    c.Note = r.Note;
                    if (r.Status == CalcStatus.Rule) progress = true;
                }
            }
            foreach (var c in pending.Where(c => c.Status == CalcStatus.NeedsAi && c.Note is null))
            {
                var deps = References(c.Formula).Select(n => record.Calcs.FirstOrDefault(x => x.Datasource == ds.Name && x.Name == n))
                    .OfType<CalcMapping>().Where(x => x.Sql is null).Select(x => x.Caption).ToList();
                c.Note = deps.Count > 0 ? $"用到還沒轉換的計算欄位：{string.Join("、", deps)}" : "需要 AI 轉換";
                if (deps.Count > 0)
                {
                    var r = Converter(ds, record.Calcs, paramNames).Convert(c.Formula);
                    c.Aggregate = r.Aggregate || deps.Any(d => record.Calcs.First(x => x.Datasource == ds.Name && x.Caption == d).Aggregate);
                }
            }
        }
    }

    private static bool DependsOnPending(TabDatasource ds, CalcMapping c, MigrationRecord record) =>
        References(c.Formula).Any(n => record.Calcs.Any(x => x.Datasource == ds.Name && x.Name == n && x.Name != c.Name && x.Status == CalcStatus.NeedsAi));
}
