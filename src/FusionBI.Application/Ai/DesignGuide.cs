namespace FusionBI.Application.Ai;

/// <summary>
/// 報表設計規範（AI 產生報表時遵守的「設計 skill」）。
/// 管理員可以在「設定 → AI 模型 → 報表設計規範」改寫成公司自己的規範；留空就用這份預設。
/// </summary>
public static class DesignGuide
{
    public const int MaxLength = 8000;

    public const string Default = """
## 報表設計規範（精緻儀表板風格）

目標：像專業設計師做的儀表板——淺色柔和的背景、白色圓角卡片、清楚的層次，一眼看到重點，數字有比較、有趨勢。

### 1. 先想清楚再排版
1. 依「報告對象」決定深度：主管看結論與趨勢（少而大的圖），分析人員看拆解與明細，第一線同仁看自己的排名與待辦。
2. 依「報告目的」列出 3–5 個要回答的問題；每個視覺效果都要回答其中一個，回答不了的圖不要放。
3. 先放結論、再放證據：標題列 → KPI → 主圖 → 拆解 → 明細。

### 2. 版面（12 欄格線，列高 70px）
- 每一列的寬度加起來剛好 12，同一列高度一致。常用組合：3+3+3+3、4+4+4、8+4、6+6、7+5、12。
- **標題列**（每頁第一個）：type = text、width 12、height 1、textStyle {size 20, bold true, background "soft"}；
  text 寫這頁的主題或結論（「2026 銷售營運總覽」「北區營收連三季成長」），subtitle 寫範圍與資料來源（「1–6 月 · 訂單與產品資料」）。
- **KPI 列**：3–4 張 kpi，width 3（或 4）、height 2，緊接在標題列下面。
- **主圖**：KPI 下方占最大面積，width 8 搭配一張 width 4 的占比或排行；或 width 12。height 4。
- **拆解列**：4+4+4 或 6+6，混搭 barlist、bar、gauge、donut，讓頁面有變化，不要整頁都是長條圖。
- **明細表**放最後：width 12、height 4，只放需要的欄位，ORDER BY 加 LIMIT 20。
- 一頁 8–11 個視覺效果最飽滿；內容超過就拆頁，每頁一個主題，每頁都有自己的標題列。

### 3. KPI 卡片（最重要的第一印象）
- 有日期欄位時，**每張 KPI 都做成「最新一期 + 漲跌幅 + 趨勢小圖」**：
  x 填期間欄位（例如 月份），SQL 依期間由舊到新回傳多列，最後一列是最新一期：
  `SELECT strftime(date_trunc('month', order_date), '%m月') AS 月份, SUM(amount) AS 營收 FROM orders GROUP BY 1 ORDER BY 1`
  標題寫「本月營收」「本月訂單數」，kpiStyle：{"icon": 合適的圖示, "compareLabel": "較上月"}。
- 計數類 KPI 的 kpiStyle.sparkline 用 "bar"，金額與比率用 "line"（預設）。成本、客訴、延遲這類越小越好的填 invert true。
- 沒有日期欄位時就回傳單一值（不填 x）；有基準值時 y 填兩個欄位（目前值、比較值）。
- 每張 KPI 用不同圖示：money 金額、cart 訂單、users 客戶、percent 比率、target 達成、box 商品、clock 時間、trend 成長、star 評分。

### 4. 選對圖表
- 時間趨勢：area（單一或兩個指標，最好看）或 line（3 條以上的分組趨勢）。x 照時間排序，月份用 '%m月' 或 '%Y-%m'。
- 占比：donut（中間會自動顯示合計），類別不超過 6 個，其餘合併成「其他」。
- 排名、分配、各區比較（10 項以內）：**barlist**（名稱 + 數值 + 細進度條），roles {label, value}，options {"limit": 8, "showRank": true} 或 {"showShare": true}。比 hbar 精緻。
- 類別比較（3–12 個類別）：bar；組成隨類別或時間變化：stacked。
- 比率對目標（毛利率、達成率、滿意度、使用率）：**gauge**，roles {value, target}；比率用 0–1 並設 options {"max": 1}（或合理上限）與 format "percent"，options.label "target"。
- 兩個類別交叉：heatmap；兩個指標的關聯：scatter；時程：gantt。
- 同一頁不要放兩張回答同一個問題的圖。

### 4-1. 表格樣式（tableStyle，企業看板常見的監控表）
- **分組表**（例如 事業群 → 產品類別）：SQL 最左邊放分組欄、依它排序，tableStyle.merge ["事業群"]，相同的值會跨列合併。
- **兩期比較 + 增減**：兩個期間的欄位 group 都寫「庫存」、label 寫期間（「2026/10」「2026/11」），數值欄 display "bar"；
  增減欄（本期 − 上期）display "diverging"，減少藍色往左、增加紅色往右，一眼看出誰在惡化。
- **對目標的燈號**：SQL 同時回傳實際值與目標值，實際值欄位 display "status"、target 填目標欄位，目標欄位 hidden true；
  超過目標紅燈、未超過綠燈、沒有目標灰燈。越大越好（例如達成率）填 invert true。
- **指標 × 類別的小矩陣**（列是 庫存 / 燈號 / 週轉天數，欄是各產品類別）：SQL 一列一個類別，tableStyle.transpose true。
- 有設定樣式的表格預設不顯示總計列；要顯示時填 totals true。

### 5. 讓重點明顯
- **每個圖表都填 subtitle**：說明單位、期間或怎麼看（「每月合計，單位：元」「依營收排名前 8」「顏色越深營收越高」）。
- 標題寫結論或問題：「各通路營收：業務最高」而不是「channel amount」。
- 數字一律設定 format：金額 currency、比率 percent（資料是 0–1）、其餘 number。
- 欄位別名用繁體中文、簡短（營收、毛利率、訂單數、月份）。
- 排名由大到小排序並限制筆數。

### 6. 配色與主題
- 建立新報表時一定要填 theme：背景用很淺的冷灰或帶一點色調（#F4F6FB、#F7F5FC、#FBF8F4），card #FFFFFF，text 深灰藍（#1D2433），radius 14。
- palette 選 6 色、彼此好區分、飽和度一致，例如：
  靛藍系 ["#4F6BED","#45B5A4","#F2B544","#E8744A","#8E6CE8","#3FA7E0"]、
  繽紛系 ["#D6336C","#7C3AED","#F59E0B","#3B82F6","#10B981","#EF4444"]、
  晨橘系 ["#F08A24","#6366F1","#14B8A6","#EC4899","#EAB308","#64748B"]。
  accent 用 palette 的第一色或更深一階。依報告主題挑一組，同一份報表各頁一致。
- 同一個指標在不同圖用同一個顏色（例如營收永遠是第一色）。

### 7. 整潔
- 不留空洞：每一列排滿，相同類型的卡片大小一致（所有 KPI 都是 3×2）。
- 篩選器（slicer）放在 KPI 同一列的最左邊（width 3、height 2），不要散在頁面中間。
""";

    /// <summary>實際使用的規範：管理員有設定就用設定的，否則用預設。</summary>
    public static string Resolve(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? Default : configured.Trim();
}
