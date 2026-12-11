# Tableau MCP 練習手順

FusionBI 透過官方的 [Tableau MCP](https://github.com/tableau/tableau-mcp)（`@tableau/mcp-server`）讀取 Tableau 已發佈資料來源。
以下是**免費**取得 Tableau 環境、連上 FusionBI、做出跨來源報表的完整步驟。

## 1. 取得免費的 Tableau Cloud 站台（二選一）

| 方式 | 期限 | 適合 |
|---|---|---|
| **Tableau Developer Program 開發者沙箱** | 個人開發站台（內容可能被清除，非正式用途） | 長期練習 API / MCP |
| **Tableau Cloud 免費試用** | 約 14 天 | 快速體驗完整功能 |

- 開發者沙箱：到 <https://www.tableau.com/community/developer-program> 加入 Tableau Developer Program，申請「developer sandbox site」，依 email 指示啟用。
- 免費試用：到 <https://www.tableau.com/free-trial-tableau> 申請 Tableau Cloud 試用，收信啟用後設定站台名稱。

> 啟用後網址長得像 `https://prod-apnortheast-a.online.tableau.com/#/site/你的站台名稱/home`，
> 其中 `https://prod-apnortheast-a.online.tableau.com` 是 **SERVER**、`你的站台名稱` 是 **SITE_NAME**。

## 2. 發佈一個練習用資料來源

1. 在 Tableau Cloud 首頁 →「新增 → 上傳工作簿」或「新增 → 資料來源」。
2. 最簡單的做法：用 Tableau Cloud 內建的範例（例如 **Superstore**），或上傳本專案的 `data/samples/tableau/tableau_crm_customers.json` 轉成的 CSV，發佈成「已發佈資料來源」。
3. 確認你的帳號有 **API 存取權限**（沒有的話 Tableau MCP 會回 403）。

## 3. 建立 Personal Access Token（PAT）

1. Tableau Cloud 右上角頭像 →「我的帳戶設定」。
2. 「個人存取權杖」→ 輸入權杖名稱（例如 `fusionbi`）→「建立」。
3. 複製**權杖密碼**（只顯示一次）。

> PAT 15 天沒使用會失效；同一個 PAT 不要同時給多個程式用（後登入的會踢掉前一個 session）。

## 4. 把密碼放進 .env（不會上傳到 GitHub）

在專案根目錄建立 `.env`（可複製 `.env.example`）：

```bash
TABLEAU_PAT_VALUE=剛剛複製的權杖密碼
```

## 5. 在 FusionBI 新增 Tableau 資料來源

1. 「設定 → 資料來源 → 新增資料來源 → **Tableau MCP（本機啟動）**」。
2. 填入：
   - `SERVER`：例如 `https://prod-apnortheast-a.online.tableau.com`
   - `SITE_NAME`：你的站台名稱
   - `PAT_NAME`：`fusionbi`
   - `PAT_VALUE`：保留預設的 `${TABLEAU_PAT_VALUE}`（從 .env 讀取）
   - `INCLUDE_TOOLS`：預設只開放讀取類 tool
3. 按「測試連線」，應該看到 `list-datasources`、`query-datasource` 等 tools → 儲存。

> 需要 Node.js（Tableau MCP 官方建議 22.7.5 以上）。第一次會由 npx 下載套件，稍等一下。

## 6. 練習：Tableau × Google Toolbox 融合

1. 「資料」頁：點 Tableau 底下的資料來源，確認能預覽資料。
2. 「模型」頁：新增關聯，例如 `get_orders.customer_id`（Google Toolbox）→ Tableau 資料來源的客戶 ID 欄位。
3. 報表 → Copilot →「建立 / 修改報表」：
   > 用 Tableau 的客戶資料和 Google Toolbox 的訂單，做一份各區域、各客群的營收分析
4. 確認畫面 → 儲存 →「發佈 / 常駐」。

## 常見問題

| 症狀 | 原因 / 解法 |
|---|---|
| 測試連線逾時 | 第一次 npx 下載較久，把逾時調高到 180 秒；確認 `node -v` |
| 403 Forbidden | 帳號沒有 API 存取權限，或站台啟用了 IP 篩選 |
| 401 / 登入失敗 | PAT 名稱或密碼錯誤、PAT 過期；`SITE_NAME` 要填網址中的站台 ID |
| 欄位推斷失敗 | 資料來源需要 VizQL Data Service；先在 Tableau 確認資料來源可正常開啟 |
