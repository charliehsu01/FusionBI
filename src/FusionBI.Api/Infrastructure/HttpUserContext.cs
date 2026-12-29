using System.Security.Claims;
using FusionBI.Api.Endpoints;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Users;

namespace FusionBI.Api.Infrastructure;

/// <summary>目前登入的使用者（從 cookie 的身分取得）。沒有 HTTP 請求時（背景、測試）回傳 null，視為系統。</summary>
public sealed class HttpUserContext(IHttpContextAccessor accessor) : IUserContext
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User is { Identity.IsAuthenticated: true } p ? p : null;

    public string? UserId => Principal?.FindFirstValue(ClaimTypes.NameIdentifier);

    public string? DisplayName =>
        accessor.HttpContext?.Items[AuthEndpoints.CurrentUserKey] is AppUser u && !string.IsNullOrWhiteSpace(u.DisplayName)
            ? u.DisplayName
            : Principal?.FindFirstValue(ClaimTypes.Name);

    public bool IsAdmin => Principal?.IsInRole(nameof(UserRole.Admin)) == true;

    public bool SeesAllTools => IsAdmin || Principal?.IsInRole(nameof(UserRole.ToolAdmin)) == true;
}
