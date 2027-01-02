using System.Security.Claims;
using FusionBI.Application.Audit;

namespace FusionBI.Api.Infrastructure;

/// <summary>
/// 事件紀錄：請求成功後，依 API 路徑記下「誰對什麼做了什麼」。
/// 只記有意義的動作（登入、開啟報表、修改、分享、發佈、上傳、AI…），不記每一次查詢或畫面刷新。
/// 登入由登入端點自己記（登入前還不知道是誰）。
/// </summary>
public static class AuditMiddleware
{
    /// <summary>METHOD 路徑樣板 → (分類, 動作, 目標種類)</summary>
    internal static readonly Dictionary<string, (string Category, string Action, string? TargetType)> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["POST /api/auth/logout"] = ("登入", "登出", null),
        ["POST /api/auth/password"] = ("使用者", "修改密碼", "user"),

        ["GET /api/reports/{id}"] = ("報表", "開啟報表", "report"),
        ["PUT /api/reports/{id}"] = ("報表", "修改報表", "report"),
        ["DELETE /api/reports/{id}"] = ("報表", "刪除報表", "report"),
        ["POST /api/reports/{id}/duplicate"] = ("報表", "另存副本", "report"),
        ["POST /api/platform/overview"] = ("報表", "重新建立平台總覽", null),
        ["PUT /api/reports/{id}/sharing"] = ("分享", "修改分享", "report"),
        ["POST /api/reports/{id}/publish"] = ("發佈", "發佈快照", "report"),
        ["GET /api/reports/{id}/snapshot"] = ("發佈", "查看快照", "report"),
        ["POST /api/reports/{id}/snapshot/ask"] = ("AI", "快照問 Copilot", "report"),

        ["POST /api/ai/ask"] = ("AI", "Copilot", null),
        ["POST /api/ai/generate-report"] = ("AI", "AI 產生報表", null),
        ["POST /api/ai/refine-brief"] = ("AI", "AI 整理需求", null),
        ["POST /api/ai/edit-html"] = ("AI", "AI 修改 HTML", null),

        ["POST /api/uploads/"] = ("資料", "上傳自訂資料集", "upload"),
        ["PATCH /api/uploads/{id}"] = ("資料", "修改自訂資料集", "upload"),
        ["DELETE /api/uploads/{id}"] = ("資料", "刪除自訂資料集", "upload"),
        ["POST /api/uploads/opendata/download"] = ("資料", "下載政府開放資料", null),
        ["POST /api/uploads/opendata/{key}/files"] = ("資料", "上傳瀏覽器下載的公開資料", null),
        ["POST /api/uploads/opendata/clear"] = ("資料", "清除公開資料集", null),
        ["POST /api/uploads/opendata/export"] = ("資料", "匯出離線包", null),
        ["POST /api/uploads/opendata/import"] = ("資料", "匯入離線包", null),
        ["POST /api/uploads/database"] = ("資料", "建立資料庫連線資料集", "upload"),
        ["PUT /api/uploads/{id}/database"] = ("資料", "修改資料庫連線", "upload"),
        ["POST /api/sources/"] = ("資料", "新增資料來源", "source"),
        ["PUT /api/sources/{id}"] = ("資料", "修改資料來源", "source"),
        ["DELETE /api/sources/{id}"] = ("資料", "刪除資料來源", "source"),

        ["POST /api/users/"] = ("使用者", "新增使用者", "user"),
        ["PUT /api/users/{id}"] = ("使用者", "修改使用者", "user"),
        ["DELETE /api/users/{id}"] = ("使用者", "刪除使用者", "user"),
        ["PUT /api/access/"] = ("權限", "修改角色權限", null),
        ["POST /api/access/import/apply"] = ("權限", "匯入角色權限", null),

        ["POST /api/migrations/"] = ("轉移", "上傳 Tableau 工作簿", "migration"),
        ["POST /api/migrations/sample"] = ("轉移", "用範例工作簿試試", "migration"),
        ["POST /api/migrations/{id}/calcs/ai"] = ("AI", "AI 轉換計算欄位", "migration"),
        ["POST /api/migrations/{id}/dashboards/{index:int}/layout/ai"] = ("AI", "AI 調整版面", "migration"),
        ["POST /api/migrations/{id}/generate"] = ("轉移", "產生轉移報表", "migration"),
        ["DELETE /api/migrations/{id}"] = ("轉移", "刪除轉移紀錄", "migration"),
    };

    public static IApplicationBuilder UseAuditLog(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var scope = new AuditScope();
        AuditScope.Current = scope;
        try
        {
            await next(http);
        }
        finally
        {
            AuditScope.Current = null;
        }
        if (scope.Handled || http.Response.StatusCode >= 400) return;
        var e = ToEvent(http, scope);
        if (e is not null) http.RequestServices.GetRequiredService<IAuditLog>().Record(e);
    });

    internal static AuditEvent? ToEvent(HttpContext http, AuditScope scope)
    {
        if (http.GetEndpoint() is not RouteEndpoint route) return null;
        var pattern = "/" + (route.RoutePattern.RawText ?? "").TrimStart('/');
        var key = $"{http.Request.Method} {pattern}";
        string category, action;
        string? targetType;
        if (Rules.TryGetValue(key, out var rule))
            (category, action, targetType) = rule;
        else if (SettingsChange(http.Request.Method, pattern) is { } section)
        {
            // 設定：目標是設定的哪一塊（llm、branding、login…）
            category = "設定";
            action = "修改設定";
            targetType = "settings";
            scope.TargetId ??= section;
        }
        else
            return null;

        var user = http.User;
        var id = http.Request.RouteValues.TryGetValue("id", out var v) ? v?.ToString() : null;
        return new AuditEvent(
            DateTimeOffset.UtcNow,
            category,
            scope.Action ?? action,
            targetType,
            scope.TargetId ?? id,
            user.FindFirstValue(ClaimTypes.NameIdentifier),
            user.FindFirstValue(ClaimTypes.Name),
            scope.Model,
            scope.Detail);
    }

    /// <summary>/api/settings 底下的修改（不含「測試連線」）→ 設定的哪一塊。</summary>
    internal static string? SettingsChange(string method, string pattern)
    {
        if (method is not ("PUT" or "POST" or "DELETE")) return null;
        if (!pattern.StartsWith("/api/settings/", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = pattern["/api/settings/".Length..];
        if (rest.EndsWith("/test", StringComparison.OrdinalIgnoreCase) || rest.Contains("check-cookie", StringComparison.OrdinalIgnoreCase)) return null;
        return rest.Split('/')[0];
    }
}
