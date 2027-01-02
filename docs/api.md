# API

所有 `/api` 都需要登入，標註「不需登入」或嵌入用的除外；設定類端點只有系統管理員能用。回到 [README](../README.md)。

**語言**：請求帶標頭 `X-FusionBI-Lang: zh-TW | zh-CN | en`（或網址 `?lang=`）時，回傳 JSON 裡的錯誤、警告與驗證訊息（`title`、`detail`、`error`、`warnings`…）會翻成那個語言，AI 也用那個語言回答；不帶就是繁體中文。資料與報表內容不會翻譯。

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/healthz` | 健康檢查（不需登入） |
| GET / POST | `/api/auth/me`、`/api/auth/login`、`/api/auth/logout`、`/api/auth/setup` | 登入狀態、登入登出、第一次建立管理員 |
| POST | `/api/auth/password` | 修改自己的密碼 |
| POST | `/api/auth/entra/spa/start`、`/api/auth/entra/spa/complete` | Microsoft Entra ID 登入（SPA 模式：瀏覽器 PKCE，後端驗證 ID token） |
| GET | `/api/auth/entra/login`、`/api/auth/entra/callback` | Microsoft Entra ID 登入（Web 模式：後端以用戶端密碼換取） |
| PUT / POST | `/api/settings/entra`、`/api/settings/entra/test` | 單一登入設定與測試（管理員） |
| GET / POST | `/api/auth/sso/login`、`/api/auth/sso/callback` | 公司內部登入：轉到公司登入頁、登入中心導回 |
| GET / POST | `/api/samples/reports`、`/api/samples/reports/{id}/restore` | 首頁示範報表清單、還原成內建版本 |
| POST | `/api/embed/token` | 其他系統的後端用 API 金鑰換嵌入 token（標頭 X-Api-Key，不用帶內容） |
| POST / GET / POST | `/api/embed/{id}/session`、`/api/embed/{id}/report`、`/api/embed/{id}/run` | 嵌入畫面：token 換連線、讀報表、執行（只限這份報表、唯讀） |
| PUT / POST / PUT / POST / DELETE | `/api/settings/embed`、`/api/settings/embed/apps`、`…/apps/{id}`、`…/apps/{id}/key`、`…/apps/{id}` | 嵌入設定與系統管理（管理員） |
| PUT | `/api/settings/login` | 登入方式（管理員） |
| PUT / POST / GET | `/api/settings/company-sso`、`/api/settings/company-sso/test`、`/api/settings/company-sso/probe/{id}` | 公司內部登入設定、用 token 測試、實際登入測試的結果（管理員） |
| GET / POST / PUT / DELETE | `/api/users/…` | 使用者管理（管理員；角色可設為 `admin`、`toolAdmin`、`member`） |
| GET / POST / POST | `/api/access/import/template`、`/api/access/import/preview`、`/api/access/import/apply` | 匯入組織成員：下載範本、上傳 CSV / Excel 預覽、套用（只加入成員、自動建立不存在的角色；`createAccounts` 只有系統管理員有效） |
| GET / PUT | `/api/access/` | 角色與工具權限：讀取角色、所有資料來源的工具清單與使用者；整批儲存角色（系統管理員或工具管理員） |
| GET | `/api/status` | 版本、AI 模型、資料來源 |
| GET | `/api/settings/` | 設定（機密已遮罩，管理員） |
| PUT / POST | `/api/settings/llm`、`/api/settings/llm/test` | 儲存 / 測試 AI 模型 |
| POST / PUT / DELETE | `/api/sources/…` | 資料來源 CRUD；`POST /api/sources/test` 測試連線；`POST /api/sources/preview` 預覽資料 |
| GET | `/api/catalog?refresh=` | 所有資料來源的資料集與欄位 |
| GET / PUT | `/api/model` | 語意模型（關聯、說明、指標定義） |
| GET / PUT / DELETE | `/api/reports/{id}` | 報表規格 |
| POST | `/api/reports/{id}/run`、`/api/reports/run-draft` | 執行報表（參數、篩選、頁面） |
| POST | `/api/reports/query` | 單次 SQL 查詢 |
| POST | `/api/ai/ask` | 自然語言問答（報表沒有資料集時直接回覆請先加入資料集，不呼叫 AI） |
| GET | `/api/ai/models` | 目前的人在 Copilot 可以選哪些模型（`canPick`、`defaultModel`、`current`、`models`）。AI 請求帶 `X-FusionBI-Model` 標頭選模型；一般使用者一律用預設模型，報表管理員只能用允許的模型，系統管理員可以用全部，不能用的會改用預設 |
| POST | `/api/ai/generate-report` | 自然語言產生 / 修改報表 |
| POST | `/api/reports/{id}/publish` | 發佈快照（內容 `{"keepDays": 7}`：1、3、7 天，最多 7 天） |
| GET | `/api/reports/{id}/snapshot` | 快照 JSON（過期回 410） |
| POST | `/api/reports/{id}/snapshot/ask` | 登入後看快照時的唯讀 Copilot：只根據快照結果回答（`question`、`history`、`focus`、`parameters`） |
| GET | `/api/reports/{id}/snapshot-info` | 快照狀態：發佈時間、到期時間、是否過期 |
| PUT | `/api/reports/{id}/sharing` | 修改分享對象（擁有者或管理員） |
| GET / POST | `/api/embed/{id}/snapshot`、`/api/embed/{id}/copilot`、`/api/embed/{id}/ask` | 嵌入畫面的快照、Copilot 是否可用、唯讀提問 |
| GET | `/api/settings/database/summary` | 切換資料庫前：目前有幾份報表、快照、自訂資料集、使用者會被搬過去，以及留在 `uploads/` 的資料檔 |
| POST | `/api/settings/database/migrate` | 資料庫轉移：把目前的資料複製到目標（`provider`、`connectionString`、`schema`）並逐筆檢查，不切換 |
| PUT / DELETE | `/api/settings/branding`、`/api/settings/branding/logo` | 品牌設定（管理員）：`name`、`icon`、`customLogo` |
| PUT | `/api/settings/snapshot` | 快照設定（管理員）：`watermark`（浮水印，可用 {site} {time} {user} {report}；空字串 = 不加；不帶 = 不變）、`watermarkSize`（字的大小 10–40） |
| GET | `/api/auth/logo`、`/api/auth/favicon` | 品牌 logo、分頁小圖示（不需登入） |
| POST | `/api/sources/openapi-inspect`、`/api/sources/openapi-preview` | 讀取 OpenAPI 規格、預覽端點資料（管理員） |
