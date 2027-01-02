# FusionBI

> 這是我的個人 side project，用來練習 **.NET 10（Clean Architecture、Minimal API）**、**Vue 3 + TypeScript**、**DuckDB**、**MCP（Model Context Protocol）** 與 **LLM 應用**的整合。歡迎參考、fork 或提出建議；不保證可以直接用在正式環境，使用前請自行評估安全性與穩定性。

**English summary** — FusionBI is a hobby project: a Power BI–style reporting tool that pulls data from **MCP servers**, REST APIs (OpenAPI / Swagger), databases and uploaded CSV / Excel files, joins them across sources in an in-memory **DuckDB**, and lets you build reports by hand or with an **AI Copilot** (OpenAI, Azure OpenAI, Azure AI Foundry or Anthropic Claude). Saved reports run deterministically without AI. It also covers sharing with per-user permissions, token-based iframe embedding, read-only "Ask" Copilot on published views, and snapshots (sign-in required, 1/3/7-day expiry, configurable watermark). Backend: C# / .NET 10; frontend: Vue 3 + Vite; deploys to IIS or Docker. The UI is available in Traditional Chinese, Simplified Chinese and English (switch with the globe button; Copilot answers in the selected language); the docs are in Traditional Chinese. Licensed under MIT.

| 技術 | 用在哪裡 |
|---|---|
| C# / .NET 10、ASP.NET Core Minimal API | 後端 API、Clean Architecture 分層（Domain / Application / Infrastructure / Api） |
| Vue 3、TypeScript、Vite、Pinia、ECharts | 前端報表編輯器與視覺效果 |
| DuckDB（記憶體內） | 跨來源融合、SQL 計算（沙箱：只允許 SELECT，碰不到檔案與網路） |
| MCP（Streamable HTTP / SSE / stdio） | 取資料：每個 MCP tool = 一個資料集 |
| SQLite / SQL Server | 後台資料（報表、設定、帳號、快照） |
| OpenAI / Azure / Claude | Copilot：問資料、產生與修改報表 |

Power BI 風格的報表工具：連接多個 **MCP 資料來源**（Google MCP Toolbox for Databases、Tableau MCP、其他 MCP server），在 **DuckDB** 中跨來源融合；用自然語言**問答**或讓 AI **組合報表**（OpenAI、Azure OpenAI、Azure AI Foundry 或 Anthropic Claude）。報表存檔後依規格**固定產生**，不再經過 AI。

![架構](docs/architecture.svg)

**分工**：MCP 負責取資料（每個資料集 = 一張資料表）→ DuckDB 在記憶體中負責跨來源融合與計算 → 報表負責呈現；LLM 只輔助寫 SQL 與選圖，不設定 AI 也能完整使用。完整說明見 **[docs/architecture.md](docs/architecture.md)**。

## 重點功能

- **多種資料來源，在 DuckDB 裡融合**：MCP server（Google MCP Toolbox、Tableau MCP 等）、REST API（OpenAPI / Swagger）、SQL Server / Oracle 直接連線、上傳 CSV / Excel；不同來源的資料可以 JOIN 在同一張圖裡。
- **Power BI 風格的報表編輯器**：多頁面、15 種視覺效果（含熱力圖、甘特圖、HTML 區塊、KPI 卡片）、主題、交叉篩選、閱讀 / 編輯模式；視覺效果用 DuckDB SQL 設定。
- **AI Copilot（選用）**：用自然語言問資料、產生或修改報表、參考截圖設計版面；產生後會自動試跑與美化檢查。存檔後的報表依規格固定產生，不再經過 AI，不設定 AI 也能完整使用。
- **資料治理**：跨來源關聯、欄位說明與指標定義（AI 會讀取），可匯入 Excel 資料字典、dbt、Toolbox 的定義。
- **角色與工具權限（RBAC）**：工具管理員建立角色、把人加進角色、勾選每個角色能用哪些工具；員工只看得到、只能使用自己角色開放的工具，報表、工具頁與 Copilot 都套用。
- **報表分享**：每份報表有擁有者，可分享給多人或所有人（只能看 / 可以編輯）；一般員工看不到連線設定與金鑰。
- **發佈與嵌入**：即時常駐畫面與 iframe 嵌入用一次性 token 開啟；快照（保存 1 / 3 / 7 天，有浮水印）登入後就能看，不用 token；畫面上的 Copilot 只有 Ask 模式，只能查那份報表的資料。
- **登入**：本機帳號、Microsoft Entra ID、公司內部登入；系統管理員也可以用單一登入，但系統一定會保留至少一位能用帳號密碼登入的管理員，避免被鎖在外面。
- **公開資料集**：管理員上傳的 CSV / Excel，所有人都能看、都能拿來做報表，不受角色限制。
- **多語系**：繁體中文、簡體中文、英文，右上角地球圖示切換（預設跟著瀏覽器語言）；後端錯誤訊息與 Copilot 的回答也會用選的語言。發佈 / 嵌入網址可以加 `&lang=en` 固定語言。
- **品牌**：網站名稱與圖示可以在後台換成自己的；快照浮水印在「設定 → 快照」。
- **部署**：同一個站台提供 API 與前端，支援 IIS（含虛擬目錄）與 Docker；後台資料存 SQLite 或 SQL Server，覆蓋更新不會動到資料。

每個功能的完整說明見 **[docs/features.md](docs/features.md)**。

## 快速開始

需要：**.NET 10 SDK**、**Node.js 22+**（前端與 MCP server 都用到 npx）。

```bash
cp .env.example .env    # 填入 OPENAI_API_KEY、ANTHROPIC_API_KEY 或 Azure OpenAI（也可以之後在設定頁填）
bash dev.sh             # 啟動（macOS / Linux；Windows 用 ./dev.ps1）
bash restart.sh         # 先停止舊的程序再啟動
bash stop.sh            # 停止
```

Windows 可雙擊 `restart.bat`，停止本專案的舊程序並重新啟動前後端。若連接埠被其他程式佔用，請先手動處理。

開啟 http://localhost:5173 ，用預設管理員帳號登入：

| 帳號 | 預設密碼 |
|---|---|
| `admin` | `FusionBI@admin` |

**第一次登入會要求立刻修改密碼**（改完之前其他功能都無法使用，後端也會擋）。預設帳密只在第一次啟動、還沒有任何帳號時建立；想換成別的預設值，可在 `.env` 設定 `FUSIONBI_ADMIN_USERNAME` / `FUSIONBI_ADMIN_PASSWORD`。

### 帳號與角色

| 角色 | 可以做什麼 |
|---|---|
| **系統管理員** | 設定 MCP 資料來源連線、AI 模型與金鑰、新增 / 停用員工帳號、重設密碼，以及一般員工能做的所有事 |
| **工具管理員** | 一般員工能做的事，加上「權限」頁：新增角色、把使用者加進角色、決定每個角色能用哪些工具；看得到全部工具，但看不到連線網址與金鑰，也不能新增連線 |
| **報表管理員** | 一般員工能做的事，加上可以在 Copilot 切換系統管理員允許的 AI 模型（「設定 → AI 模型 → 模型使用權限」勾選） |
| **一般員工** | 從管理員設定好的連線挑資料集、建立 / 編輯 / 發佈報表、使用 Copilot、編輯資料模型；看不到連線網址、參數與金鑰，也進不了設定頁 |

- **第一次登入自動建立帳號**：用新的帳號密碼、Microsoft 帳號或公司帳號第一次登入，就自動建立成一般員工。新帳號沒有任何角色、看不到工具，由工具管理員在「權限」頁分配（也可以用匯入名單一次分好）。管理員也可以在「設定 → 使用者」先建立帳號（可自動產生初始密碼，第一次登入要改密碼）；之後可以從右上角選單「修改密碼」。
- **角色與工具權限**：一般員工只看得到自己角色開放的工具（可以開放單一工具，或整個資料來源，之後新增的工具也自動開放）；**還沒加入任何角色的人看不到任何工具**。內建範例與上傳的 CSV / Excel 不受角色限制。分享來的報表用到沒開放的工具時，那些圖顯示「沒有權限」。權限在後端檢查：目錄、取資料、資料位置、Copilot 查詢都會套用。
- 帳號存在後台資料庫（只存 PBKDF2 雜湊，資料庫檔不進版控）。停用帳號、調整角色或重設密碼會立即讓對方的登入失效。
- 連續登入失敗 5 次會鎖定 5 分鐘。系統至少會保留一位啟用中的管理員。
- 忘記管理員密碼：其他管理員可以在「設定 → 使用者」幫你重設。沒有其他管理員時，停止服務、**先備份資料庫**，再刪除帳號資料（SQLite：`sqlite3 data/fusionbi.db "DELETE FROM fb_documents WHERE kind='users';"`，正式環境的路徑是 `App_Data/fusionbi.db`；SQL Server 對自己 schema 的 `fb_documents` 執行同樣的語法），重新啟動會建立預設管理員 `admin` / `FusionBI@admin`。這會刪掉**所有帳號**（報表、設定與資料來源不受影響），員工帳號要重新建立。
- **登入方式**：一般員工可以用本機帳號密碼、Microsoft Entra ID 或公司內部登入（自訂 token 驗證）；用單一登入的人被設成系統管理員後也可以繼續用單一登入；**有密碼的系統管理員隨時能從 `/admin-login` 用帳號密碼進來**，系統也會保留至少一位這樣的管理員，單一登入設定錯了也不會被鎖在外面。設定步驟見 [docs/login.md](docs/login.md)。

## 使用資料

### 內建的範例資料來源（demo 用）

系統內建幾個範例資料來源，**全部在伺服器本機執行，不需要任何帳號**，標示「🔒 內建範例」：不能修改或刪除，不需要時可以停用。
**內建的範例報表都只用本機的模擬資料**（銷售資料、營運監控、專案時程、模擬 Tableau），安裝好就能開來練習與實驗，不需要網路。首頁的「**示範報表**」區會把它們列成卡片，可以直接開啟瀏覽。**示範報表不能修改**（伺服器會拒絕儲存）：想動手改，請按「複製一份來改」或報表裡的「另存副本」，在自己的副本上編輯。只有系統管理員能移除示範報表，被移除或以前被改過的，管理員可以在首頁一鍵還原成內建版本。

畫面上這些來源一律標示「🔒 內建範例」，不顯示 Toolbox / Tableau 等連線類型，避免誤會成連到外部服務（底下「怎麼運作」是給管理員參考的技術細節）。

| 資料來源 | 怎麼運作 | 說明 |
|---|---|---|
| **範例：銷售資料** | 讀取本機 CSV 檔，每個檔案就是一個資料集 | `data/samples/sales/`：`orders`（747 筆訂單）、`products`（10 項產品）、`store_sales`（咖啡連鎖 8 家門市 2025 全年 8,056 筆明細）。範例報表「精緻風格範例」「銷售總覽」「組件示範」都用它 |
| **範例：營運監控** | 讀取本機 CSV 檔 | `data/samples/operations/`：庫存與週轉天數的月趨勢、對目標、依事業部兩期比較。搭配範例報表「營運監控看板範例」 |
| **範例：CRM 客戶** | 讀取本機 JSON 檔，模擬 Tableau 的資料 | `data/samples/tableau/`，用來示範跨來源融合；要接真正的 Tableau 見下方「練習 Tableau MCP」 |
| **範例：Superstore 銷售** | 以 `node data/samples/tableau-mcp/server.mjs` 在本機啟動的 MCP server，tool 名稱、參數與回傳格式和官方 tableau-mcp 相同 | 不需要 Tableau 帳號就能練習：`query-datasource`（VizQL：維度、彙總、日期函數、篩選、排序）把一個資料來源拆成多個資料集，以及 `get-view-data` 的三種回傳格式。搭配範例報表「Tableau MCP 範例：拆解與融合」 |
| **政府開放資料（本機 CSV / JSON 資料夾）** | 讀取本機資料夾，每個檔案就是一個資料集 | 把 [政府資料開放平臺](https://data.gov.tw/) 下載的 CSV 放進 `data/opendata/` |

範例報表「銷售總覽」把本機銷售資料的訂單、產品和模擬 Tableau 的客戶在 DuckDB 中 JOIN，點選圖表或交叉分析篩選器會連動篩選；
「Tableau MCP 範例：拆解與融合」示範用 `query-datasource` 把一個 Tableau 資料來源拆成多張表、和另一個資料來源（業績目標）JOIN 算達成率，以及讀取工作簿檢視。

正式的資料來源（公司資料庫的 MCP Toolbox、Tableau Cloud / Server、其他 MCP server）由**系統管理員**在「設定 → 資料來源 → 新增資料來源」設定；一般員工只能使用，看不到連線網址與金鑰。

### 手動融合（不需要 AI）

AI 只是輔助，所有融合都能手動完成：

- **模型關聯**：「治理」頁用下拉選單把不同來源的欄位連起來；篩選會沿關聯傳遞。
- **合併資料表**：報表「資料」窗格 →「合併」：選左右兩張表、JOIN 方式（內部 / 左外部 / 右外部 / 完整外部 / 上下附加）、對應鍵與輸出欄位，產生一張新的資料表（DuckDB VIEW），可預覽。
- **用 SQL 設定視覺效果**：「資料欄位」寫一段 DuckDB SQL（可 JOIN 任意資料表），執行後選 X 軸、勾選 Y 軸；不熟 SQL 的話可以請 Copilot 寫查詢。範例報表和 Copilot 產生的報表都是這種寫法。
- 進階使用者可切到「SQL 模式」直接寫 DuckDB SQL。

### 練習 Tableau MCP

先用內建的「範例：Superstore 銷售」（模擬 Tableau MCP 伺服器）熟悉流程（不需帳號），再接真正的 Tableau：
依 [docs/tableau-setup.md](docs/tableau-setup.md)：申請免費的 Tableau Developer 沙箱或 Tableau Cloud 試用 → 建立 PAT → 把密碼放進 `.env` → 在設定頁用「Tableau MCP（本機啟動）」範本連線。

### 接上你自己的資料

- **資料庫直接連線（SQL Server / Oracle）**：在「設定 → 資料來源 → 新增資料來源」選「資料庫直接連線」，填主機、資料庫（Oracle 是服務名稱）、帳號密碼，按「測試連線」。
  接著決定開放什麼：按「從資料庫讀取清單」勾選**資料表 / 檢視表**（整張取回），或寫**自訂查詢**（只能 `SELECT` / `WITH`，可以帶參數：SQL Server 寫 `@start_date`、Oracle 寫 `:start_date`，按「從 SQL 找出參數」自動加入）。
  每個開放的資料表或查詢就是一個資料集，員工只看得到開放的部分；報表 SQL 在 DuckDB 上執行，不會直接打到公司資料庫。
  SQL Server 帳號留空 = Windows 驗證（IIS 應用程式集區的身分）；自行簽發的憑證在「其他連線參數」加 `TrustServerCertificate=True`。Oracle 使用官方純 .NET 驅動，伺服器不用安裝 Oracle Client。
- **Google MCP Toolbox**：用「Google MCP Toolbox（本機啟動）」範本指向你的 `tools.yaml`，或用 HTTP 範本連到 `http://127.0.0.1:5000/mcp`。
- **資料模型**：在「治理」頁把不同來源的資料集用欄位連起來，並寫下指標定義（AI 會讀取）。

## 發佈、快照與嵌入

報表本身就是一份 JSON 規格（存在後台資料庫；`data/reports/` 裡的是範例），存檔後每次開啟都依規格固定產生。在報表功能區按「**發佈 / 常駐**」：

| 方式 | 網址 / 檔案 | 說明 |
|---|---|---|
| 即時常駐儀表板 | `/view/{id}?refresh=300&token=…` | 全螢幕唯讀，每 300 秒重新向 MCP 取資料，適合電視牆。一律要帶 token（token 的取得方式同嵌入），不看是否登入；管理員在「發佈」視窗選一個系統，按「開啟 / 複製」就會自動帶上 token |
| 快照（固定結果） | `/view/{id}?mode=snapshot`（要登入，能檢視這份報表的人才看得到；不用 token） | 發佈時把所有頁面的結果存進後台資料庫，之後不再查詢。可選保存 1 / 3 / 7 天（預設 7 天，最多 7 天）；畫面有浮水印（預設是網站名稱、快照時間與看的人，管理員可在「設定 → 快照」改文字、字的大小或關掉）；過期後畫面顯示「快照已過期」，擁有者重新發佈即可（網址不變） |

要讓其他系統（ERP、入口網站）用 iframe 嵌入報表，見 [docs/embed.md](docs/embed.md)：管理員在「設定 → 嵌入」新增系統、取得 API 金鑰，對方後端換 token 後打開嵌入網址。

## 運作方式

```
① MCP 取資料
  資料來源（MCP server）→ 資料集（tool）＋參數 ＝ 一張資料表
  目錄（欄位、範例）存在磁碟快取；取回的資料快取 5 分鐘；報表參數往下傳成 tool 參數

② DuckDB 融合計算（記憶體內，每次查詢建立、查完丟棄）
  載入 __raw_{name}（原始）與 {name}（篩選後，篩選沿關聯傳遞到「多」端）
  → 合併資料表 / 衍生表（JOIN、UNION）→ SET enable_external_access = false
  → 每個視覺效果執行自己的 SELECT

③ 報表：依規格固定產生，開啟時不經過 AI

LLM（選用）：讀目錄與資料模型 → 產生 SQL、圖表類型、X / Y 與報表規格 → 系統驗證並試跑，錯誤回饋給 LLM 修正
```

詳細流程圖、各層職責與設計取捨見 [docs/architecture.md](docs/architecture.md)。

報表規格範例（節錄）：

```jsonc
{
  "datasets": [
    // Google Toolbox：tools.yaml 中的 tool
    { "name": "orders", "source": "bigquery", "tool": "get_orders",
      "args": { "start_date": "{{start_date}}", "end_date": "{{end_date}}" } },
    // Tableau：VizQL 查詢，fieldAlias 讓 SQL 好寫
    { "name": "customers", "source": "tableau", "tool": "query-datasource",
      "args": { "datasourceLuid": "…", "query": { "fields": [
        { "fieldCaption": "Customer ID", "fieldAlias": "customer_id" },
        { "fieldCaption": "Segment", "fieldAlias": "segment" } ] } } }
  ],
  "pages": [{ "id": "p1", "name": "總覽", "widgets": [{
    "id": "v1", "type": "bar", "title": "各客群營收",
    "sql": "SELECT c.segment, SUM(o.amount) AS revenue FROM orders o JOIN customers c USING (customer_id) GROUP BY ALL ORDER BY revenue DESC",
    "x": "segment", "y": ["revenue"], "field": "customers.segment", "format": "currency", "width": 6, "height": 4
  }]}]
}
```

`field` 設定後，點選圖表上的類別就會以 `customers.segment` 篩選整份報表。

## 安全

- **機密加密**：AI 金鑰、Tableau PAT、HTTP 標頭中標記為機密的值，以 ASP.NET Core Data Protection 加密後寫入後台資料庫；API 只回傳遮罩值。正式環境建議把金鑰環改存 Azure Key Vault / 憑證（`DependencyInjection.cs`）。
- **SQL 沙箱**：視覺效果 SQL 只允許單一 SELECT / WITH，並在關閉外部存取、鎖定設定的記憶體內 DuckDB 執行，碰不到檔案系統、網路或原始資料庫。
- **最小權限**：真正存取資料庫的只有 tools.yaml 中預先定義的 tool（建議 Toolbox 用唯讀帳號）；Tableau 用 `INCLUDE_TOOLS` 只開放讀取 tool。
- **資料庫直接連線**：密碼以 Data Protection 加密後存檔、API 只回傳遮罩（也可以寫 `${環境變數}`）；只執行管理員開放的資料表與自訂查詢，資料表一律 `SELECT`（名稱加引號），自訂查詢存檔與執行前都檢查是單一 `SELECT` / `WITH`（擋下 INSERT / UPDATE / DELETE / MERGE / DDL / EXEC / SELECT INTO / FOR UPDATE / OPENROWSET / DBMS_ 等）；參數一律用驅動的參數綁定，不拼接進 SQL；每次最多取回設定的列數並有逾時。這是第二道防線——**請用唯讀帳號連線**。列出資料表與預覽查詢只有管理員能用。
- **資料量上限**：每次 tool 呼叫的列數上限、每個視覺效果的列數上限可在設定調整。
- **登入與權限**：所有 `/api` 都需要登入（HttpOnly Cookie，SameSite=Lax，7 天滑動到期）。資料來源設定、AI 設定與使用者管理只有管理員能存取（後端強制，不只是前端隱藏）。正式環境請使用 HTTPS（cookie 會自動帶 Secure）。Microsoft Entra ID 登入使用 OpenID Connect 授權碼 + PKCE，ID token 以 Microsoft 公開金鑰驗證簽章、issuer、audience、nonce 與有效期限（`src/FusionBI.Infrastructure/Auth/EntraIdClient.cs`）。公司內部登入的驗證 API 只由後端呼叫，預設必須是 https（測試時可以在設定中允許 http）；導回 FusionBI 的位置只接受站內路徑（不會被拿來轉址到外部網站）；用網址參數帶 token 時，登入必須從 FusionBI 出發（防止別人把自己的 token 做成連結讓你登入成他的帳號），導回後 token 不會留在網址上（`src/FusionBI.Infrastructure/Auth/CompanySsoClient.cs`）。
- **報表權限**：每份報表有擁有者，只能看到自己的、別人分享的與示範報表；所有報表 API 都在後端檢查權限，沒有權限的報表回 404（不透露存在與否）。
- **嵌入與常駐畫面**：一律用一次性 token 開啟（快照則要登入、依報表的檢視權限），換成只能看那一份報表的唯讀連線；畫面上的 Copilot 只能詢問（Ask 模式），只查那份報表已有的資料集，並有每小時次數上限；快照過期後就不能再看。
- 一般員工可以呼叫管理員設定好的連線上的任何 tool；若某個 MCP server 含有會寫入資料的 tool，請在 MCP 端（例如 tools.yaml、Tableau `INCLUDE_TOOLS`）只開放唯讀 tool。

## 敏感資料與環境變數

- 設定頁中的金鑰、PAT 會加密後存到後台資料庫 `data/fusionbi.db`（**已列入 .gitignore**，金鑰環也在裡面）。
- 更建議的做法：把密碼放在專案根目錄的 **`.env`**（已 ignore，範本見 `.env.example`），設定頁只填 **`${變數名稱}`**，例如 Tableau 的 `PAT_VALUE` 填 `${TABLEAU_PAT_VALUE}`。
- AI 金鑰留空時會自動讀取 `OPENAI_API_KEY`、`ANTHROPIC_API_KEY`、`AZURE_OPENAI_ENDPOINT` / `AZURE_OPENAI_API_KEY` / `AZURE_OPENAI_DEPLOYMENT`。
- **OpenAI**：填 platform.openai.com 的 API 金鑰與模型（預設 `gpt-6.2-sol`；也可以選 `gpt-6.3-astra`、`gpt-6.1-terra`、`gpt-6-luna` 或自行輸入）。API 位址可改成相容 OpenAI 的內部閘道；組織 / 專案識別碼選填。環境變數 `OPENAI_API_KEY` / `OPENAI_MODEL` / `OPENAI_BASE_URL`。
- **Azure AI Foundry**：端點貼 Foundry 資源網址（`https://{資源}.services.ai.azure.com`），選模型類型（GPT / DeepSeek / Llama 等走 OpenAI 相容，Claude 走 Anthropic）與部署名稱。驗證可用 API 金鑰，或 Microsoft Entra ID（服務主體，或在 Azure 上執行時用受控識別），環境變數 `AZURE_FOUNDRY_ENDPOINT` / `AZURE_FOUNDRY_API_KEY` / `AZURE_FOUNDRY_MODEL`、`AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET`。
- MCP 參數中的 `{dataDir}` 代表 data 資料夾的絕對路徑。

## 專案結構（Clean Architecture）

```
FusionBI.sln
├── src/
│   ├── FusionBI.Domain/          領域模型：ReportSpec、DataSourceConnection、SemanticModel、驗證（無相依）
│   ├── FusionBI.Application/     使用案例：報表執行、目錄、AI 問答 / 產生報表、設定；只依賴抽象介面
│   │   └── Abstractions/         IDataSourceConnector、IFusionEngine、ILlmClient、IReportRepository…
│   ├── FusionBI.Infrastructure/  介面實作
│   │   ├── Mcp/                  MCP client（Streamable HTTP、舊版 HTTP+SSE、stdio）與連線池
│   │   ├── Connectors/           Google Toolbox、Tableau、一般 MCP、範例資料
│   │   ├── Fusion/               DuckDB 融合引擎
│   │   ├── Llm/                  OpenAI、Azure OpenAI、Foundry、Anthropic Claude（統一 tool calling）
│   │   └── Persistence/          後台資料庫（SQLite / SQL Server）、Data Protection 加密機密
│   └── FusionBI.Api/             ASP.NET Core Minimal API、ProblemDetails、健康檢查、提供前端
├── web/                          Vue 3 + TypeScript + Pinia + Vue Router + ECharts
├── tests/FusionBI.UnitTests/     xUnit
├── data/                         範例報表、模型與資料；fusionbi.db（後台資料庫，不進版控）
├── docs/                         架構說明與架構圖、IIS 部署、Entra ID、Tableau 練習手順
├── Dockerfile / docker-compose.yml
└── .github/workflows/ci.yml
```

相依方向：`Api → Infrastructure → Application → Domain`。新增資料來源類型 = 實作 `IDataSourceConnector` 並在 `Infrastructure/DependencyInjection.cs` 註冊；新增 LLM 供應商 = 實作 `ILlmClient`。

## 開發

```bash
dotnet build FusionBI.sln
dotnet test FusionBI.sln
cd web && npm run typecheck && npm run build   # 輸出到 src/FusionBI.Api/wwwroot
```

## 部署與更新版本

前端與後端**同一個站台**部署：ASP.NET Core 同時提供 API 與前端畫面（同網域，登入 cookie 直接可用、不需要 CORS）。
同一份部署包可以放在站台根目錄或 IIS 虛擬目錄（例如 `/FusionBI/`），不用重新建置。

- **IIS（Windows Server）**：`bash publish-iis.sh`（Mac）或 `.\publish-iis.ps1`（Windows）產生 `publish/FusionBI-iis.zip`，完整步驟見 [docs/iis-deploy.md](docs/iis-deploy.md)。
- **Docker**：`docker compose up -d --build`，開 http://localhost:8080 。資料保存在 `fusionbi-data` volume。

後台資料預設存在資料夾中的**本機 SQLite**（`fusionbi.db`），也可以在「設定 → 資料庫」改成**遠端 SQL Server**（資料表放在自己的 schema，預設 `fusionbi.fb_documents`，不會和同一個資料庫裡其他系統的資料表打架）。先用 SQLite 上線、之後再換 SQL Server 也可以：依序按「測試連線 → 資料庫轉移 → 儲存並切換」，「資料庫轉移」會把報表、帳號、設定等全部複製過去並逐筆檢查，原本的 SQLite 檔保留不動；舊版存成 JSON 檔的資料，第一次啟動會自動匯入（說明見 [docs/architecture.md](docs/architecture.md#改用-sqlite--sql-server)）。

資料位置：本機開發用專案的 `data/`；正式環境（IIS）預設是**站台資料夾裡的 `App_Data`**（`appsettings.Production.json`，IIS 預設禁止從網址存取）。部署包不含 `App_Data`，覆蓋更新不會動到報表、設定與帳號；第一次啟動時資料夾若是空的，會自動放入範例資料；之後更新版本時，內建範例（`samples/` 底下的範例資料與範例報表）會自動換成新版，不需要手動複製檔案——資料庫裡的範例報表只有在沒被修改過時才會更新，改過的保留。

**更新版本**：先備份 `App_Data`（重點是 `fusionbi.db`），再用 `publish-iis.ps1 -Deploy "D:\FusionBI"` 或手動放 `app_offline.htm` 後覆蓋。不要刪除站台資料夾、`.env` 或 `App_Data`；在伺服器上改過的 `appsettings.Production.json`、`web.config` 會被覆蓋，建議把設定改放 `.env` 或應用程式集區環境變數。啟動時資料庫結構與舊版設定會自動轉換。詳見 [docs/iis-deploy.md](docs/iis-deploy.md#六更新版本)。

## 文件

| 文件 | 內容 |
|---|---|
| [docs/features.md](docs/features.md) | 每個功能的完整說明 |
| [docs/architecture.md](docs/architecture.md) | 架構、資料流程、各層職責與設計取捨 |
| [docs/embed.md](docs/embed.md) | 嵌入其他系統（iframe、token 流程、網址參數） |
| [docs/login.md](docs/login.md) | 登入方式：Entra ID、公司內部登入、管理員入口 |
| [docs/entra-id.md](docs/entra-id.md) | Microsoft Entra ID 設定步驟 |
| [docs/iis-deploy.md](docs/iis-deploy.md) | IIS 部署與更新版本 |
| [docs/tableau-setup.md](docs/tableau-setup.md) | 練習 Tableau MCP |
| [docs/api.md](docs/api.md) | API 端點列表 |

## 授權

[MIT](LICENSE)。這是個人練習專案，按現狀提供，不提供任何保證。
