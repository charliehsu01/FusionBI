using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace FusionBI.Api.Infrastructure;

/// <summary>把例外統一轉成 RFC 7807 ProblemDetails，前端可直接顯示 detail。</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            LlmNotConfiguredException => (StatusCodes.Status409Conflict, "AI 模型尚未設定"),
            LlmProviderException => (StatusCodes.Status502BadGateway, "AI 模型呼叫失敗"),
            FusionBI.Application.Users.UserRuleException => (StatusCodes.Status400BadRequest, "帳號設定不正確"),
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

public sealed class StorageHealthCheck(IOptions<StorageOptions> storage) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var dir = storage.Value.DataDirectory;
        return Task.FromResult(Directory.Exists(dir)
            ? HealthCheckResult.Healthy(dir)
            : HealthCheckResult.Unhealthy($"資料目錄不存在：{dir}"));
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
