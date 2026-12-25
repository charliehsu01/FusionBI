# Tableau MCP 練習手順

FusionBI 透過官方的 [Tableau MCP](https://github.com/tableau/tableau-mcp)（`@tableau/mcp-server`）讀取 Tableau 已發佈資料來源。
以下是**免費**取得 Tableau 環境、連上 FusionBI、做出跨來源報表的完整步驟。

> 想先不申請帳號試試看？內建的資料來源「**範例：Superstore 銷售**」（模擬 Tableau MCP 伺服器）（`data/samples/tableau-mcp/server.mjs`）
> 提供和官方相同的 tool 與回傳格式，資料是固定亂數產生的 Superstore 訂單與業績目標。打開範例報表「Tableau MCP 範例：拆解與融合」，
> 或在「建立報表 → 加入資料集」選它練習第 6 節的查詢建構器與工作簿檢視。模擬伺服器的資料來源與檢視 ID 是固定的，
> 換成真正的 Tableau 時，用查詢建構器重新挑選資料來源即可（ID 會不同）。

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
   - `INCLUDE_TOOLS`：預設只開放讀取類 tool（`list-datasources,get-datasource-metadata,query-datasource,list-workbooks,list-views,get-view-data`）。後三個是讀取「工作簿檢視」用的，拿掉的話只會列出已發佈資料來源
3. 按「測試連線」，應該看到 `list-datasources`、`query-datasource` 等 tools → 儲存。

> 需要 Node.js（Tableau MCP 官方建議 22.7.5 以上）。第一次會由 npx 下載套件，稍等一下。

## 6. 把 Tableau 拆成多個資料集

「建立報表 / 加入資料集」時，Tableau 底下會分成兩組：

- **已發佈資料來源**：點一下會打開「**查詢建構器**」。勾選維度（依什麼分組，日期可以選年 / 季 / 月 / 週 / 日）、量值（加總、平均、相異計數…），
  需要的話加上日期篩選（可以綁報表的開始 / 結束日期，讓看報表的人自己調整）或「只包含」某些值，按「預覽」確認後「加入這個資料集」。
  加入後可以調整欄位再加入下一個，**同一個資料來源可以拆成好幾張表**（例如「各區月營收」「類別營收」「客戶清單」）。
  欄位名稱會自動轉成英文別名（例如 `Order Date` → `order_date`），之後寫 SQL 比較方便，也可以自己改。
- **工作簿檢視**：Tableau 工作簿裡的每張工作表都是一個資料集，拿到的是那張圖背後的彙總資料（`get-view-data`），
  適合直接沿用 Tableau 上已經做好的分析。需要 `INCLUDE_TOOLS` 包含 `list-views`、`get-view-data`。

### Tableau MCP 的回傳格式（FusionBI 都能讀）

依 [tableau/tableau-mcp](https://github.com/tableau/tableau-mcp) 的原始碼，取資料的 tool 會回傳下列幾種格式，FusionBI 會自動辨識：

| Tool | 情況 | 回傳內容 | FusionBI 的處理 |
|---|---|---|---|
| `query-datasource` | 一般 | `{"data":[{...},...], "mcp":{"resultInfo":...}}` 物件 | 取 `data` 陣列；`mcp.resultInfo.truncated` 為 true（被 `MAX_RESULT_LIMIT` 截斷）時寫入警告記錄 |
| `get-view-data` | 預設 | CSV 文字，外面再包一層 JSON 字串 | 解開後當 CSV 讀，`1,234`、`$1,234`、`12.5%` 這類格式化數字會轉成數值 |
| `get-view-data` | Tableau 2026.3（REST API 3.30）以上且開啟 all-data | `[{sheetName, columns, rows, sheetStatus}]` 陣列（儀表板的每張工作表） | 合併成一張表；多張工作表時加上 `sheet` 欄位（SQL 用 `WHERE sheet = '...'` 挑選）；`sheetStatus = ERROR` 的工作表略過，全部失敗才回報錯誤 |
| `get-view-data` | Tableau MCP 設定了 `MCP_S3_BUCKET`（view-data-file-mode） | `resource_link`：S3 上 CSV 檔的短效下載網址 | 自動下載再解析（只接受 https，上限 200 MB；網址過期會提示重新整理） |

## 7. 練習：Tableau × Google Toolbox 融合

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
