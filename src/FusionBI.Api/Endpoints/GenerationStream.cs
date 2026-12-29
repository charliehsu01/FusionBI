using System.Text.Json;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Ai;
using FusionBI.Application.Common;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace FusionBI.Api.Endpoints;

/// <summary>
/// 產生報表的進度串流（Server-Sent Events）：每完成一個步驟送一個 step 事件，最後送 result 或 error。
/// 畫面上的任務清單靠它即時打勾；不支援串流的呼叫端（沒有 Accept: text/event-stream）照舊拿一般 JSON。
/// </summary>
internal static class GenerationStream
{
    public static async Task RunAsync(HttpContext http, CancellationToken ct, ILogger logger,
        Func<Func<GenerationStep, Task>, Task<GenerateReportResult>> generate)
    {
        var res = http.Response;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.Headers.CacheControl = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no"; // 反向代理不要緩衝
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        var gate = new SemaphoreSlim(1, 1);

        async Task Send(string evt, object data)
        {
            await gate.WaitAsync(CancellationToken.None);
            try
            {
                var node = JsonSerializer.SerializeToNode(data, json);
                if (node is not null && UiLanguage.Current != UiLanguage.TraditionalChinese)
                    JsonTranslator.Translate(node, UiLanguage.Current, problem: evt == "error");
                await res.WriteAsync($"event: {evt}\ndata: {node?.ToJsonString(json) ?? "null"}\n\n", CancellationToken.None);
                await res.Body.FlushAsync(CancellationToken.None);
            }
            finally
            {
                gate.Release();
            }
        }

        await res.StartAsync(ct);
        try
        {
            var result = await generate(step => Send("step", step));
            await Send("result", result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 使用者離開或取消：不用再回應
        }
        catch (Exception ex)
        {
            var (title, detail) = ex switch
            {
                LlmNotConfiguredException => ("AI 模型尚未設定", ex.Message),
                LlmProviderException => ("AI 模型呼叫失敗", ex.Message),
                ArgumentException or KeyNotFoundException => ("請求內容不正確", ex.Message),
                _ => ("伺服器發生錯誤", ex.Message),
            };
            if (ex is not (LlmProviderException or LlmNotConfiguredException or ArgumentException)) logger.LogError(ex, "產生報表失敗");
            else logger.LogInformation("產生報表失敗：{Message}", ex.Message);
            try { await Send("error", new { title, detail }); } catch (IOException) { /* 連線已斷 */ }
        }
    }
}
