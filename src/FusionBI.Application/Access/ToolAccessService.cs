using FusionBI.Application.Abstractions;
using FusionBI.Application.Uploads;
using FusionBI.Domain.Settings;
using FusionBI.Domain.Sources;

namespace FusionBI.Application.Access;

/// <summary>沒有權限使用某個工具（API 回 403；報表執行時顯示在那張圖上）。</summary>
public sealed class ToolAccessException(string message) : Exception(message);

/// <summary>
/// 目前使用者能用哪些工具（RBAC）。系統管理員、工具管理員與系統自己（例如嵌入畫面，權限由 token 限制在一份報表）不受限制。
/// </summary>
public sealed class ToolAccessService(ISettingsStore settings, IUserContext user)
{
    public async Task<ToolScope> ScopeAsync(CancellationToken ct)
    {
        if (user.UserId is null || user.SeesAllTools) return ToolScope.All;
        return AccessRules.ScopeFor((await settings.GetAsync(ct)).Access, user.UserId);
    }

    public static string DeniedMessage(DataSourceConnection source, string tool) =>
        $"沒有權限使用「{source.Name}」的工具「{tool}」。請工具管理員把它加到你的角色。";

    public async Task EnsureAsync(DataSourceConnection source, string tool, CancellationToken ct)
    {
        if (!(await ScopeAsync(ct)).Allows(source, tool)) throw new ToolAccessException(DeniedMessage(source, tool));
    }
}
