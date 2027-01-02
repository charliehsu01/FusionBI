using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FusionBI.Application.Common;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Uploads;
using Microsoft.Extensions.Options;

namespace FusionBI.Infrastructure.Persistence;

/// <summary>
/// 自訂資料集的存放：說明（名稱、擁有者、分享）存在後台資料庫；資料存成 {資料目錄}/uploads/{id}.json.gz（壓縮，省磁碟空間）。
/// 預覽用的暫存檔放在 uploads/tmp/，2 小時後自動清掉。
/// </summary>
public sealed partial class UploadStore(IDocumentStorage docs, IOptions<StorageOptions> storage) : IUploadStore
{
    private static readonly TimeSpan TempLifetime = TimeSpan.FromHours(2);

    private string Dir => Path.Combine(storage.Value.DataDirectory, "uploads");
    private string TempDir => Path.Combine(Dir, "tmp");

    public async Task<IReadOnlyList<UploadedDataset>> ListAsync(CancellationToken ct) =>
        (await docs.ListAsync(DocKinds.Upload, ct))
            .Select(d => JsonSerializer.Deserialize<UploadedDataset>(d.Content, FusionJson.Options))
            .Where(d => d is not null).Select(d => d!).ToList();

    public Task<UploadedDataset?> GetAsync(string id, CancellationToken ct) =>
        SafeId().IsMatch(id) ? docs.ReadAsync<UploadedDataset>(DocKinds.Upload, id, ct) : Task.FromResult<UploadedDataset?>(null);

    public Task SaveAsync(UploadedDataset dataset, CancellationToken ct) => docs.WriteAsync(DocKinds.Upload, dataset.Id, dataset, ct);

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        await docs.DeleteAsync(DocKinds.Upload, id, ct);
        var file = DataFile(id);
        if (File.Exists(file)) File.Delete(file);
    }

    public async Task<List<JsonObject>> ReadRowsAsync(string id, CancellationToken ct)
    {
        var file = DataFile(id);
        if (!File.Exists(file)) throw new FileNotFoundException("自訂資料集的資料檔不見了，請重新上傳。");
        await using var fs = File.OpenRead(file);
        await using var gz = new GZipStream(fs, CompressionMode.Decompress);
        var node = await JsonNode.ParseAsync(gz, cancellationToken: ct);
        return node is JsonArray arr ? arr.OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()).ToList() : [];
    }

    public async Task WriteRowsAsync(string id, IReadOnlyList<JsonObject> rows, CancellationToken ct)
    {
        Directory.CreateDirectory(Dir);
        var file = DataFile(id);
        var tmp = file + ".tmp";
        await using (var fs = File.Create(tmp))
        await using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        await using (var w = new Utf8JsonWriter(gz))
        {
            w.WriteStartArray();
            foreach (var r in rows) r.WriteTo(w);
            w.WriteEndArray();
        }
        File.Move(tmp, file, overwrite: true); // 寫完才換上，中途失敗不會留下壞掉的檔案
    }

    public async Task<string> SaveTempAsync(byte[] bytes, string fileName, CancellationToken ct)
    {
        Directory.CreateDirectory(TempDir);
        CleanupTemp();
        var token = Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(Path.Combine(TempDir, token + ".bin"), bytes, ct);
        await File.WriteAllTextAsync(Path.Combine(TempDir, token + ".name"), Path.GetFileName(fileName), ct);
        return token;
    }

    public async Task<(byte[] Bytes, string FileName)?> ReadTempAsync(string token, CancellationToken ct)
    {
        if (!TokenPattern().IsMatch(token)) return null;
        var bin = Path.Combine(TempDir, token + ".bin");
        if (!File.Exists(bin)) return null;
        var name = Path.Combine(TempDir, token + ".name");
        return (await File.ReadAllBytesAsync(bin, ct), File.Exists(name) ? await File.ReadAllTextAsync(name, ct) : "upload.csv");
    }

    public Task DeleteTempAsync(string token, CancellationToken ct)
    {
        if (TokenPattern().IsMatch(token))
            foreach (var ext in new[] { ".bin", ".name" })
            {
                var f = Path.Combine(TempDir, token + ext);
                if (File.Exists(f)) File.Delete(f);
            }
        return Task.CompletedTask;
    }

    private void CleanupTemp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(TempDir))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TempLifetime) File.Delete(f);
        }
        catch (IOException) { /* 清不掉下次再清 */ }
    }

    private string DataFile(string id) =>
        SafeId().IsMatch(id) ? Path.Combine(Dir, id + ".json.gz") : throw new ArgumentException("資料集 id 不合法。");

    [GeneratedRegex("^u_[0-9a-f]{6,32}$")]
    private static partial Regex SafeId();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex TokenPattern();
}

/// <summary>個人資料庫連線的密碼：用資料保護金鑰加密，存在後台資料庫（和資料集說明分開）。</summary>
public sealed class UploadSecretStore(IDocumentStorage docs, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection,
    Microsoft.Extensions.Logging.ILogger<UploadSecretStore> logger) : IUploadSecretStore
{
    private readonly Microsoft.AspNetCore.DataProtection.IDataProtector _protector = protection.CreateProtector("FusionBI.UploadSecret.v1");

    private sealed record Secret(string Value);

    public async Task<string?> GetAsync(string datasetId, CancellationToken ct)
    {
        var doc = await docs.ReadAsync<Secret>(DocKinds.UploadSecret, datasetId, ct);
        if (doc is null) return null;
        try
        {
            return _protector.Unprotect(doc.Value);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            logger.LogWarning(ex, "無法解密資料集 {Id} 的資料庫密碼（金鑰可能已更換），請擁有者重新輸入。", datasetId);
            return null;
        }
    }

    public async Task SaveAsync(string datasetId, string? secret, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(secret)) await docs.DeleteAsync(DocKinds.UploadSecret, datasetId, ct);
        else await docs.WriteAsync(DocKinds.UploadSecret, datasetId, new Secret(_protector.Protect(secret)), ct);
    }
}

