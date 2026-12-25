using System.Text.Json;
using FusionBI.Application.Common;
using FusionBI.Domain.Reports;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure.Persistence;

/// <summary>首頁「示範報表」的一張卡片。</summary>
/// <param name="Exists">資料庫裡還有這份報表（被刪掉就是 false，可以還原）。</param>
/// <param name="Edited">資料庫那份和內建範例不同（有人改過）。</param>
public sealed record SampleReportInfo(string Id, string Title, string? Description, int PageCount, int VisualCount, bool Exists, bool Edited);

/// <summary>
/// 內建的示範報表（samples/reports/*.json，版本更新時由 <see cref="DatabaseInitializer"/> 放進資料庫）。
/// 給首頁列出來、標出被改過或刪掉的，並能還原成內建的版本。
/// </summary>
public sealed class SampleReports(IDocumentStorage storage, IOptions<StorageOptions> options)
{
    private string Dir => Path.Combine(options.Value.DataDirectory, "samples", "reports");

    public async Task<IReadOnlyList<SampleReportInfo>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Dir)) return [];
        var list = new List<SampleReportInfo>();
        foreach (var file in Directory.EnumerateFiles(Dir, "*.json").Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var content = await File.ReadAllTextAsync(file, ct);
            ReportSpec? spec;
            try { spec = JsonSerializer.Deserialize<ReportSpec>(content, FusionJson.Options); }
            catch (JsonException) { continue; }
            if (spec is null) continue;
            var existing = await storage.GetAsync(DocKinds.Report, id, ct);
            // 和內建內容不同就是被改過（包括在編輯器裡存過一次）
            var edited = existing is not null && DatabaseInitializer.Hash(existing.Content) != DatabaseInitializer.Hash(content);
            list.Add(new SampleReportInfo(id, spec.Title, spec.Description, spec.Pages.Count, spec.AllWidgets.Count(), existing is not null, edited));
        }
        return list;
    }

    /// <summary>是不是內建的示範報表（示範報表不能修改，只能複製一份再改）。</summary>
    public bool IsSample(string id) =>
        Directory.Exists(Dir) && Directory.EnumerateFiles(Dir, "*.json")
            .Any(f => string.Equals(Path.GetFileNameWithoutExtension(f), id, StringComparison.Ordinal));

    /// <summary>還原成內建的版本（被刪掉的重新加回來；改過的覆蓋回原本內容）。之後新版本的範例也會照常更新。</summary>
    public async Task<bool> RestoreAsync(string id, CancellationToken ct)
    {
        var file = Directory.Exists(Dir)
            ? Directory.EnumerateFiles(Dir, "*.json").FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), id, StringComparison.Ordinal))
            : null;
        if (file is null) return false;
        var content = await File.ReadAllTextAsync(file, ct);
        await storage.PutAsync(DocKinds.Report, id, content, ct);
        var (seeded, _) = DatabaseInitializer.ReadSeeded((await storage.GetAsync(DocKinds.Meta, DatabaseInitializer.SeededId, ct))?.Content);
        seeded[id] = DatabaseInitializer.Hash(content);
        await storage.PutAsync(DocKinds.Meta, DatabaseInitializer.SeededId,
            JsonSerializer.Serialize(new { version = DatabaseInitializer.SeededVersion, reports = seeded }), ct);
        return true;
    }
}
