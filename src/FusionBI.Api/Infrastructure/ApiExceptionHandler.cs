using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace FusionBI.Api.Infrastructure;

/// <summary>把例外統一轉成 RFC 7807 ProblemDetails，前端可直接顯示 detail。</summary>
public sealed partial class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        // 磁碟滿了或無法寫入：SQLite 會回報 disk I/O error（10）/ database or disk is full（13）
        if (IsDiskProblem(exception))
        {
            logger.LogCritical(exception, "後台資料庫無法寫入（磁碟空間不足或沒有寫入權限）：{Path}", context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                Exception = exception,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status503ServiceUnavailable,
                    Title = "後台資料庫無法讀寫",
                    Detail = "伺服器的磁碟空間可能不足，或資料夾沒有寫入權限。請清出磁碟空間後重新啟動服務；資料庫檔案不會因此損壞。",
                },
            });
        }

        var (status, title) = exception switch
        {
            LlmNotConfiguredException => (StatusCodes.Status409Conflict, "AI 模型尚未設定"),
            LlmProviderException => (StatusCodes.Status502BadGateway, "AI 模型呼叫失敗"),
            FusionBI.Application.Users.UserRuleException => (StatusCodes.Status400BadRequest, "帳號設定不正確"),
            FusionBI.Application.Uploads.UploadRuleException => (StatusCodes.Status400BadRequest, "無法匯入"),
            FusionBI.Application.Uploads.UnsupportedFileException => (StatusCodes.Status400BadRequest, "無法讀取檔案"),
            FusionBI.Application.Uploads.UploadAccessException => (StatusCodes.Status403Forbidden, "沒有權限"),
            FusionBI.Application.Access.ToolAccessException => (StatusCodes.Status403Forbidden, "沒有權限"),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "找不到資源"),
            ArgumentException => (StatusCodes.Status400BadRequest, "請求內容不正確"),
            OperationCanceledException => (499, "請求已取消"),
            _ => (StatusCodes.Status500InternalServerError, "伺服器發生錯誤"),
        };

        if (status >= 500) logger.LogError(exception, "未處理的例外：{Path}", context.Request.Path);
        else logger.LogInformation("請求失敗 {Status}：{Message}", status, exception.Message);

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = status == 500 && !context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()
                    ? "請查看伺服器記錄。"
                    : exception.Message,
            },
        });
    }
}

public sealed class StorageHealthCheck(IOptions<StorageOptions> storage, IDocumentStorage docs) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var dir = storage.Value.DataDirectory;
        if (!Directory.Exists(dir)) return HealthCheckResult.Unhealthy($"資料目錄不存在：{dir}");
        try
        {
            await docs.StampAsync(DocKinds.Settings, DocKinds.Main, ct);
            return HealthCheckResult.Healthy($"{docs.Name}：{dir}");
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or IOException)
        {
            return HealthCheckResult.Unhealthy($"後台資料庫（{docs.Name}）無法使用：{ex.Message}");
        }
    }
}

public sealed partial class ApiExceptionHandler
{
    internal static bool IsDiskProblem(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is IOException io && (io.HResult & 0xFFFF) == 28) return true; // ENOSPC
            if (e is System.Data.Common.DbException db &&
                (db.Message.Contains("disk I/O error", StringComparison.OrdinalIgnoreCase) ||
                 db.Message.Contains("database or disk is full", StringComparison.OrdinalIgnoreCase) ||
                 db.Message.Contains("No space left", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }
}

public static class Validation
{
    public static IResult Problem(IEnumerable<string> errors, string title = "驗證失敗") =>
        Results.Problem(new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = title,
            Detail = string.Join("\n", errors),
            Extensions = { ["errors"] = errors.ToArray() },
        });
}
