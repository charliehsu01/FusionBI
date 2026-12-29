using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Common;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace FusionBI.Api.Infrastructure;

/// <summary>
/// 介面語言：讀 X-FusionBI-Lang 標頭（或 ?lang=），設定 <see cref="UiLanguage.Current"/>。
/// 選的不是繁體中文時，把 /api 回傳 JSON 裡的錯誤、警告等訊息翻成那個語言。
/// 只翻訊息類欄位（error、detail、warnings…），報表內容、資料列不會動。
/// </summary>
public static class UiLanguageMiddleware
{
    public const string Header = "X-FusionBI-Lang";
    private const long MaxTranslateBytes = 8 * 1024 * 1024;

    public static IApplicationBuilder UseUiLanguage(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var raw = http.Request.Headers[Header].FirstOrDefault() ?? http.Request.Query["lang"].FirstOrDefault();
        var lang = UiLanguage.Normalize(raw);
        UiLanguage.Current = lang;
        if (lang == UiLanguage.TraditionalChinese || !http.Request.Path.StartsWithSegments("/api"))
        {
            await next();
            return;
        }

        var original = http.Response.Body;
        await using var buffer = new DecidingStream(original, () => IsJson(http.Response.ContentType));
        http.Response.Body = buffer;
        try
        {
            await next();
        }
        finally
        {
            http.Response.Body = original;
        }
        if (!buffer.Buffered) return;

        var bytes = buffer.TakeBuffer();
        if (bytes.Length > 0 && bytes.Length <= MaxTranslateBytes)
        {
            try
            {
                var node = JsonNode.Parse(bytes);
                if (node is not null)
                {
                    var problem = http.Response.ContentType?.Contains("problem+json", StringComparison.OrdinalIgnoreCase) == true;
                    var layouts = http.Request.Path.Value?.EndsWith("/layouts", StringComparison.OrdinalIgnoreCase) == true;
                    if (JsonTranslator.Translate(node, lang, problem, layouts))
                        bytes = JsonSerializer.SerializeToUtf8Bytes(node, http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions);
                }
            }
            catch (JsonException) { /* 不是 JSON：原樣送出 */ }
        }
        http.Response.ContentLength = bytes.Length;
        await original.WriteAsync(bytes);
    });

    private static bool IsJson(string? contentType) =>
        contentType is not null && (contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
                                    || contentType.StartsWith("application/problem+json", StringComparison.OrdinalIgnoreCase));

    /// <summary>第一次寫入時決定：JSON 先暫存起來翻譯；其他（檔案下載、SSE 串流）直接送出。</summary>
    private sealed class DecidingStream(Stream inner, Func<bool> shouldBuffer) : Stream
    {
        private MemoryStream? buffer;
        private bool decided;
        public bool Buffered => buffer is not null;

        public byte[] TakeBuffer() => buffer?.ToArray() ?? [];

        private Stream Target()
        {
            if (!decided)
            {
                decided = true;
                if (shouldBuffer()) buffer = new MemoryStream();
            }
            return (Stream?)buffer ?? inner;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { if (decided && buffer is null) inner.Flush(); }
        public override Task FlushAsync(CancellationToken ct) => decided && buffer is null ? inner.FlushAsync(ct) : Task.CompletedTask;
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => Target().Write(b, o, c);
        public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => Target().WriteAsync(b, o, c, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default) => Target().WriteAsync(b, ct);
        protected override void Dispose(bool disposing) { if (disposing) buffer?.Dispose(); base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { if (buffer is not null) await buffer.DisposeAsync(); await base.DisposeAsync(); }
    }
}
