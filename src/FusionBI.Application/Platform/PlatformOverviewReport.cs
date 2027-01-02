using System.Text.Json.Nodes;
using FusionBI.Domain.Reports;
using FusionBI.Domain.Sources;

namespace FusionBI.Application.Platform;

/// <summary>
/// 內建的「平台總覽」報表：用「平台資料」看整個平台的使用狀況。
/// 第一次啟動時建立，沒有擁有者（歸系統管理員），所以只有系統管理員看得到；刪掉之後不會再自動建立。
/// </summary>
public static class PlatformOverviewReport
{
    public const string Id = "platform-overview";

    public static ReportSpec Build()
    {
        var n = 0;
        WidgetSpec W(WidgetType type, string title, string sql, int width, int height, string? x = null, string[]? y = null,
            string? field = null, string? series = null) => new()
        {
            Id = $"w{++n}", Type = type, Title = title, Sql = sql, Width = width, Height = height, X = x, Y = y?.ToList(),
            Field = field, Series = series,
        };
        WidgetSpec Kpi(string title, string sql) => W(WidgetType.Kpi, title, sql, 3, 2, y: [title]);

        var overview = new ReportPage
        {
            Id = "p1", Name = "總覽",
            Widgets =
            [
                Kpi("使用者", """SELECT COUNT(*) AS "使用者" FROM users WHERE NOT disabled"""),
                Kpi("報表", """SELECT COUNT(*) AS "報表" FROM reports"""),
                Kpi("近 7 天活躍人數", """SELECT COUNT(DISTINCT user_id) AS "近 7 天活躍人數" FROM events WHERE date >= CURRENT_DATE - INTERVAL 7 DAY AND user_id IS NOT NULL"""),
                Kpi("有效快照", """SELECT COUNT(*) AS "有效快照" FROM snapshots WHERE status = '有效'"""),
                W(WidgetType.Line, "每日登入與報表開啟（近 30 天）", """
                    SELECT date AS "日期",
                           COUNT(*) FILTER (WHERE category = '登入' AND action <> '登入失敗' AND action <> '登出') AS "登入",
                           COUNT(*) FILTER (WHERE action = '開啟報表' AND COALESCE(target_id, '') <> 'platform-overview') AS "報表開啟"
                    FROM events
                    WHERE date >= CURRENT_DATE - INTERVAL 30 DAY
                    GROUP BY 1 ORDER BY 1
                    """, 8, 4, "日期", ["登入", "報表開啟"]),
                W(WidgetType.Donut, "使用者角色", """
                    SELECT role AS "角色", COUNT(*) AS "人數" FROM users WHERE NOT disabled GROUP BY 1 ORDER BY 2 DESC
                    """, 4, 4, "角色", ["人數"]),
                W(WidgetType.Hbar, "最常被開啟的報表（近 30 天）", """
                    SELECT title AS "報表", views_30d AS "開啟次數" FROM reports WHERE views_30d > 0 ORDER BY 2 DESC LIMIT 10
                    """, 6, 5, "報表", ["開啟次數"]),
                W(WidgetType.Table, "近 30 天沒人開啟的報表", """
                    SELECT title AS "報表", owner_name AS "擁有者", strftime(CAST(saved_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "最後儲存", strftime(CAST(last_viewed_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "最後開啟", visuals AS "視覺效果"
                    FROM reports WHERE views_30d = 0 ORDER BY saved_at
                    """, 6, 5),
                W(WidgetType.Table, "很久沒登入的使用者", """
                    SELECT display_name AS "使用者", username AS "帳號", role AS "角色", strftime(CAST(last_login_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "最後登入", days_since_login AS "幾天沒登入"
                    FROM users WHERE NOT disabled AND (last_login_at IS NULL OR days_since_login >= 30)
                    ORDER BY days_since_login DESC NULLS FIRST
                    """, 12, 4),
            ],
        };

        var sharing = new ReportPage
        {
            Id = "p2", Name = "分享與發佈",
            Widgets =
            [
                Kpi("分享給所有人的報表", """SELECT COUNT(DISTINCT report_id) AS "分享給所有人的報表" FROM report_shares WHERE shared_with = '所有人'"""),
                Kpi("分享筆數", """SELECT COUNT(*) AS "分享筆數" FROM report_shares"""),
                Kpi("有效快照", """SELECT COUNT(*) AS "有效快照" FROM snapshots WHERE status = '有效'"""),
                Kpi("近 30 天快照查看", """SELECT COALESCE(SUM(views_30d), 0) AS "近 30 天快照查看" FROM snapshots"""),
                W(WidgetType.Hbar, "分享最多的人", """
                    SELECT owner_name AS "擁有者", COUNT(*) AS "分享筆數" FROM report_shares GROUP BY 1 ORDER BY 2 DESC LIMIT 10
                    """, 5, 5, "擁有者", ["分享筆數"]),
                W(WidgetType.Table, "分享給所有人的報表", """
                    SELECT report_title AS "報表", owner_name AS "擁有者", permission AS "權限"
                    FROM report_shares WHERE shared_with = '所有人' ORDER BY 1
                    """, 7, 5),
                W(WidgetType.Table, "所有分享", """
                    SELECT report_title AS "報表", owner_name AS "擁有者", shared_with AS "分享給", permission AS "權限"
                    FROM report_shares ORDER BY 1, 3
                    """, 7, 5),
                W(WidgetType.Table, "快照", """
                    SELECT report_title AS "報表", owner_name AS "擁有者", strftime(CAST(published_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "發佈時間", strftime(CAST(expires_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "到期時間", status AS "狀態", views_30d AS "近 30 天查看"
                    FROM snapshots ORDER BY published_at DESC
                    """, 5, 5),
            ],
        };

        var data = new ReportPage
        {
            Id = "p3", Name = "資料與 AI",
            Widgets =
            [
                Kpi("自訂資料集", """SELECT COUNT(*) AS "自訂資料集" FROM uploads"""),
                Kpi("自訂資料集容量（MB）", """SELECT ROUND(COALESCE(SUM(size_kb), 0) / 1024, 1) AS "自訂資料集容量（MB）" FROM uploads"""),
                Kpi("近 30 天 AI 使用", """SELECT COUNT(*) AS "近 30 天 AI 使用" FROM events WHERE category = 'AI' AND date >= CURRENT_DATE - INTERVAL 30 DAY"""),
                Kpi("報表用到的資料來源", """SELECT COUNT(DISTINCT source_id) AS "報表用到的資料來源" FROM dataset_usage"""),
                W(WidgetType.Hbar, "各模型的 AI 使用次數（近 30 天）", """
                    SELECT COALESCE(model, '（沒有記錄模型）') AS "模型", COUNT(*) AS "次數"
                    FROM events WHERE category = 'AI' AND date >= CURRENT_DATE - INTERVAL 30 DAY
                    GROUP BY 1 ORDER BY 2 DESC
                    """, 6, 4, "模型", ["次數"]),
                W(WidgetType.Hbar, "AI 功能的使用次數（近 30 天）", """
                    SELECT action AS "功能", COUNT(*) AS "次數"
                    FROM events WHERE category = 'AI' AND date >= CURRENT_DATE - INTERVAL 30 DAY
                    GROUP BY 1 ORDER BY 2 DESC
                    """, 6, 4, "功能", ["次數"]),
                W(WidgetType.Hbar, "自訂資料集容量排行（KB）", """
                    SELECT name AS "資料集", size_kb AS "容量（KB）" FROM uploads ORDER BY 2 DESC LIMIT 10
                    """, 6, 5, "資料集", ["容量（KB）"]),
                W(WidgetType.Table, "自訂資料集", """
                    SELECT name AS "資料集", kind AS "類型", owner_name AS "擁有者", visibility AS "分享範圍", rows AS "列數", used_by_reports AS "用到的報表", strftime(CAST(updated_at AS TIMESTAMP), '%Y-%m-%d %H:%M') AS "最後更新"
                    FROM uploads ORDER BY used_by_reports DESC, name
                    """, 6, 5),
                W(WidgetType.Table, "資料集用途：哪些報表用到哪些資料", """
                    SELECT source_name AS "資料來源", dataset AS "資料集", report_title AS "報表", owner_name AS "報表擁有者"
                    FROM dataset_usage ORDER BY 1, 2, 3
                    """, 12, 5),
            ],
        };

        var log = new ReportPage
        {
            Id = "p4", Name = "事件紀錄",
            Widgets =
            [
                new WidgetSpec { Id = $"w{++n}", Type = WidgetType.Slicer, Title = "分類", Field = "events.category", Width = 3, Height = 2, SlicerStyle = new SlicerStyle { Layout = "dropdown" } },
                new WidgetSpec { Id = $"w{++n}", Type = WidgetType.Slicer, Title = "使用者", Field = "events.display_name", Width = 3, Height = 2, SlicerStyle = new SlicerStyle { Layout = "dropdown" } },
                new WidgetSpec { Id = $"w{++n}", Type = WidgetType.Slicer, Title = "動作", Field = "events.action", Width = 3, Height = 2, SlicerStyle = new SlicerStyle { Layout = "dropdown" } },
                Kpi("事件筆數", """SELECT COUNT(*) AS "事件筆數" FROM events"""),
                W(WidgetType.Stacked, "每日事件（依分類）", """
                    SELECT date AS "日期", category AS "分類", COUNT(*) AS "筆數" FROM events GROUP BY 1, 2 ORDER BY 1
                    """, 12, 4, "日期", ["筆數"], series: "分類"),
                W(WidgetType.Table, "最近的事件（最多 1000 筆）", """
                    SELECT strftime(CAST(event_time AS TIMESTAMP), '%Y-%m-%d %H:%M:%S') AS "時間", display_name AS "使用者", category AS "分類", action AS "動作", target_name AS "目標", model AS "AI 模型", detail AS "說明"
                    FROM events ORDER BY event_time DESC LIMIT 1000
                    """, 12, 7),
            ],
        };

        DatasetSpec D(string tool) => new() { Name = tool, Source = PlatformSource.Id, Tool = tool, Args = new JsonObject() };
        return new ReportSpec
        {
            Id = Id,
            Title = "平台總覽",
            Description = "整個平台的使用狀況：使用者、報表、分享、快照、自訂資料集、AI 使用與事件紀錄（只有系統管理員看得到）。",
            Datasets =
            [
                D(PlatformDataService.Users), D(PlatformDataService.Reports), D(PlatformDataService.Shares), D(PlatformDataService.Snapshots),
                D(PlatformDataService.Uploads), D(PlatformDataService.Usage), D(PlatformDataService.Events),
            ],
            Pages = [overview, sharing, data, log],
        };
    }
}
