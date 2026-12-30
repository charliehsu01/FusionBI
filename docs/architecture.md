# FusionBI 架構說明

![架構](architecture.svg)

一句話：**MCP 負責取資料，DuckDB 負責融合與計算，報表負責呈現，LLM 只負責輔助。**
三者分開，任何一層都可以替換：換一個 MCP server、換一個 LLM 供應商，或完全不用 AI，報表都照常運作。

## 1. 核心概念

| 名詞 | 意思 | 例子 |
|---|---|---|
| **資料來源** | 一個 MCP server（或本機資料夾），由系統管理員在「設定 → 資料來源」建立 | 公司的 Google MCP Toolbox、Tableau Cloud |
| **資料集** | 資料來源上的一個 tool（Tableau 是一個已發佈的資料來源，本機資料夾是一個檔案） | `get_orders`、`list_products` |
| **資料表** | 資料集加上一組參數，加入報表後就是一張資料表，SQL 裡用它的名稱查詢 | `orders`（`get_orders`，2026 年）、`orders_2`（`get_orders`，2025 年） |
| **資料模型** | 資料表之間的關聯、欄位說明、指標定義；篩選會沿關聯傳遞，AI 也會讀 | `orders.customer_id` → `customers.customer_id` |
| **報表規格** | 一份 JSON：用了哪些資料表、每個視覺效果的 SQL 與圖表設定 | `data/reports/{id}.json` |

同一個資料集可以加入多次、每次用不同參數，每一份都是獨立的資料表。

## 2. 三層分工

### ① MCP：取資料

```mermaid
flowchart LR
    DB[(資料庫<br/>BigQuery、SQL Server…)] --- TB[Google MCP Toolbox]
    TC[(Tableau Cloud / Server)] --- TM[Tableau MCP]
    FS[(CSV / JSON 資料夾)]
    OT[其他 MCP server]
    subgraph FB["FusionBI 後端"]
        P[MCP Client 連線池<br/>Streamable HTTP · SSE · stdio]
        C[目錄快取<br/>資料集、欄位、範例]
        D[資料快取<br/>預設 5 分鐘]
    end
    TB --> P
    TM --> P
    OT --> P
    FS --> D
    P --> C
    P --> D
```

- **連線方式**：
  - **Streamable HTTP**：目前的 MCP 標準。
  - **舊版 HTTP+SSE**：網址通常結尾是 `/sse`。選 HTTP 時，伺服器若拒絕，會自動改用 SSE 重試。
  - **stdio**：由 FusionBI 在本機啟動 MCP server 程序。
- **目錄**：
  - 為了知道每個資料集有哪些欄位，系統會用範例參數實際呼叫一次 tool，從結果推斷欄位與型別，並留下幾筆範例。
  - 結果存在 `cache/catalog/`，之後開啟立即顯示，超過 30 分鐘才在背景更新。
  - 慢的資料來源不會擋住其他來源。
- **參數往下傳**：報表參數（例如開始 / 結束日期）會代入 tool 參數，讓資料庫只回傳需要的範圍。
- **取回的資料**：
  - 結果快取預設 5 分鐘（設定可調），相同參數不會重複呼叫。
  - 原始資料不會複製到 FusionBI 長期保存。
- **權限**：只能呼叫 MCP 端開放的 tool。資料庫建議使用唯讀帳號，Tableau 用 `INCLUDE_TOOLS` 只開放讀取。

### ② DuckDB：融合與計算

```mermaid
flowchart LR
    T1[orders] --> R
    T2[customers] --> R
    T3[orders_2] --> R
    subgraph R["記憶體內 DuckDB（每次查詢建立，查完丟棄）"]
        direction TB
        RAW["__raw_{表名}：原始資料"] --> F["{表名}：套用篩選後<br/>（篩選沿資料模型關聯傳遞）"]
        F --> V["合併資料表 / 衍生表（VIEW）<br/>JOIN · UNION"]
        V --> Q[每個視覺效果一段 SELECT]
    end
    Q --> OUT[查詢結果 → 圖表]
```

- 每次執行報表，都建立一個新的記憶體內 DuckDB，把用到的資料表載入，執行完就丟棄，不保存任何資料庫檔案。
- **跨來源融合全在這裡**：JOIN、UNION、彙總，以及「合併資料表」和「衍生表」（都是 SQL VIEW）。
- **篩選**：報表參數、篩選列、交叉篩選都先套到資料表上，並沿資料模型的關聯從「一」端傳到「多」端。
- **只載入用到的資料表**：單次查詢（例如查某張表的欄位）只載入 SQL 引用到的資料表與衍生表。
- **沙箱**：載入資料後立刻 `SET enable_external_access = false` 並鎖定設定。使用者與 AI 的 SQL 必須是單一 `SELECT` / `WITH`，碰不到檔案系統、網路或原始資料庫。

### ③ 報表：呈現

- **編輯**：每個視覺效果都是一段 DuckDB SQL（手寫或由 Copilot 產生），再對應 X / Y / 圖例或組件的欄位角色。
- **閱讀**：篩選列、報表參數、點選圖表交叉篩選、匯出 CSV。
- **發佈**：常駐儀表板（定時重新取資料）、快照（固定結果），都用 token 開啟，也可以用 iframe 嵌入其他系統。
- 報表就是一份 JSON 規格，每次開啟都依規格重新取資料、重新計算，**不經過 AI，結果可重現**。
- **內建組件**（熱力圖、甘特圖）：有自己專屬欄位角色與設定的視覺效果，規格用 `roles`（角色 → SQL 輸出欄位）和 `options` 描述：

  ```json
  { "type": "heatmap", "sql": "SELECT region, month, SUM(amount) AS sales …",
    "roles": { "row": "region", "column": "month", "value": "sales" },
    "options": { "scale": "diverging", "midpoint": 0 } }
  ```

  | 放在哪裡 | 做什麼 |
  |---|---|
  | `FusionBI.Domain/Reports/VisualComponents.cs` | 組件登錄表：角色、設定、預設值、範圍。驗證規格、給 AI 的說明、`GET /api/visuals` 都由它產生 |
  | `web/src/visuals/*.ts` | 繪圖（規格 + 查詢結果 → ECharts 設定），不依賴 Vue |
  | `ComponentRoles` / `ComponentOptions` | 查詢結果欄位對應到組件角色、格式設定：都依登錄表自動產生 |

  新增一種組件：在登錄表加一筆定義、在 `web/src/visuals` 寫一個繪圖函式並登記，屬性面板、驗證、AI 與匯出就都有了。
  需要特殊版面、一次性的呈現，仍然可以用自由排版的 HTML 區塊。

## 3. LLM：只輔助，不是必要

```mermaid
flowchart LR
    CAT[目錄：欄位、說明、少量範例<br/>資料模型：關聯、指標定義] --> LLM[LLM<br/>Claude / Azure OpenAI]
    U[使用者的問題或需求] --> LLM
    LLM -->|SQL| DUCK[DuckDB 實際執行]
    LLM -->|圖表類型、X / Y 欄位| VIS[視覺效果]
    DUCK -->|查詢結果前 40 列| LLM
```

| 用途 | LLM 做什麼 | LLM 看得到什麼 |
|---|---|---|
| **建立 / 修改報表** | 產生報表規格（資料表、SQL、圖表類型、X / Y），系統驗證並試跑，錯誤回饋給 LLM 修正 | 目錄（欄位、說明、每個資料集約 2 筆範例）、資料模型 |
| **問資料（Copilot）** | 自己決定要查哪些資料表、寫 SQL，透過 `run_query` 執行，再用 `show_visual` 出圖 | 上面這些，加上**自己查詢結果的前 40 列** |

- **數字一律來自 DuckDB**：LLM 只能透過工具查詢，不能自己編數字。
- **不會拿到整份原始資料**，只看到欄位、少量範例和查詢結果摘要。
- 開啟已存好的報表**不會**呼叫 LLM。
- 不設定 AI 也能完成所有報表：合併資料表、手寫 SQL。

## 4. 一次報表執行的完整流程

```mermaid
sequenceDiagram
    participant B as 瀏覽器
    participant API as FusionBI API
    participant L as DatasetLoader（快取）
    participant M as MCP server
    participant D as DuckDB（記憶體內）
    B->>API: 開啟報表（參數、篩選、頁面）
    API->>L: 依規格取所有資料表（平行）
    L->>M: tools/call（參數已代入報表參數）
    M-->>L: 資料列（快取 5 分鐘）
    L-->>API: 每張資料表的資料
    API->>D: 載入 → 套篩選、沿關聯傳遞 → 建立衍生表 → 關閉外部存取
    loop 每個視覺效果
        API->>D: SELECT …
        D-->>API: 結果（每個視覺效果有列數上限）
    end
    API-->>B: 各視覺效果的結果 → ECharts 繪圖
```

## 5. 使用者與權限

| 角色 | 可以做什麼 |
|---|---|
| 系統管理員 | 設定 MCP 資料來源連線、AI 模型與金鑰、單一登入、使用者帳號，以及一般員工能做的所有事 |
| 一般員工 | 從管理員設定好的連線挑資料集、建立 / 編輯 / 發佈報表、使用 Copilot、編輯資料模型；看不到連線網址與金鑰 |

- **登入**：
  - 帳號密碼（PBKDF2 雜湊），或 Microsoft Entra ID（OpenID Connect，預設 SPA 模式，不需要用戶端密碼）。
  - 系統管理員可以用帳號密碼或單一登入；至少保留一位有密碼的管理員，`/admin-login` 永遠可以用帳號密碼進來。
- **權限檢查在後端**：所有 `/api` 都需要登入，管理功能由後端政策強制，前端隱藏只是體驗。

## 6. 資料存放

後台資料（設定、帳號、資料模型、報表、發佈快照、加密金鑰環）存在資料庫：預設是**本機 SQLite**，一個檔案 `fusionbi.db`，
放在資料夾裡（本機開發是專案的 `data/`，IIS 正式環境是站台資料夾的 `App_Data`），不需要另外安裝資料庫；
也可以在「設定 → 資料庫」改成**遠端 SQL Server**。

| 方式 | 適合 | 存放位置 |
|---|---|---|
| 本機 SQLite（預設） | 單台伺服器 | 資料夾中的 `fusionbi.db`（另有 `-wal` / `-shm` 暫存檔） |
| 遠端 SQL Server | 多台伺服器共用、交給 DBA 備份 | 資料庫中的 `fusionbi.fb_documents` 資料表（schema 可設定） |

資料夾中的其他內容：

| 檔案 / 資料夾 | 內容 | 進 git |
|---|---|---|
| `fusionbi.db` | 後台資料庫（SQLite） | ❌ |
| `database.json` | 改用 SQL Server 時的連線設定（可能含密碼） | ❌ |
| `reports/`、`model.json` | 範例報表與資料模型：**第一次啟動時匯入資料庫**，之後只是種子資料 | ✅（範例） |
| `samples/`、`opendata/` | 範例資料來源、本機檔案資料集 | ✅（範例） |
| `cache/` | MCP 目錄快取（可刪除，自動重建，不放資料庫） | ❌ |

- 程式碼透過 `IDocumentStorage`（`src/FusionBI.Infrastructure/Persistence/DocumentStorage.cs`）存取，資料庫只有一張表
  `fb_documents(kind, id, content, version, updated_at)`，用 ADO.NET 直接存取（不用 EF Core、沒有 migration）。
- 資料庫設定放在資料夾的 `database.json`（資料庫的設定不能存在資料庫裡）。優先順序：環境變數 `FUSIONBI_DB_PROVIDER` / `FUSIONBI_DB_CONNECTION`
  → `database.json` → `appsettings` 的 `Database` 區段 → 預設（資料夾中的 SQLite）。連線字串可以用 `${環境變數}` 放密碼。
- **SQL Server 的 schema**：資料表放在專案自己的 schema，預設 `fusionbi`（`fusionbi.fb_documents`），和同一個資料庫裡其他系統的資料表分開。
  可在設定頁、`database.json` 的 `schema`、環境變數 `FUSIONBI_DB_SCHEMA` 或 `appsettings` 的 `Database:Schema` 修改；
  只能用英文字母、數字與底線。schema 不存在時自動建立（帳號需要 `CREATE SCHEMA` 權限，或請 DBA 先建好並授權）。
  舊版把資料表放在 `dbo.fb_documents`：升級後第一次啟動會用 `ALTER SCHEMA … TRANSFER` 整張搬到新的 schema（資料不變）；
  要維持原樣可以把 schema 設成 `dbo`。多台伺服器共用同一個資料庫時，請一起升級。
- **舊版升級**：以前的版本把資料存成資料夾裡的 JSON 檔（`settings.json`、`users.json`、`keys/`、`reports/`…）。新版第一次啟動時資料庫是空的，
  會自動把這些檔案匯入（加密的金鑰也能照常解密），原本的 JSON 檔保留當備份；匯入只做一次，之後改那些檔案不會再有作用。
- **資料庫轉移（從 SQLite 搬到 SQL Server）**：例如一開始用 SQLite 上線，之後改用公司的 SQL Server。到「設定 → 資料庫」選「遠端 SQL Server」、填連線字串，依序按
  **測試連線 → 資料庫轉移 → 儲存並切換**，然後重新啟動服務。
  - 「資料庫轉移」只複製資料、不切換：把目前資料庫的報表、發佈快照、自訂資料集、使用者、系統設定、資料來源連線、資料模型、加密金鑰全部複製到目標，
    再逐筆讀回來比對內容。目前的資料庫不會被修改，可以重複轉移（同 id 的會更新成目前的內容，目標裡其他的資料不動）。
  - 「儲存並切換」只改用哪個資料庫（寫入 `database.json`），不複製資料；這次還沒轉移、目標又是空的時會先提醒。
  - 測試連線時若目標已經有資料，會提醒同 id 的會被覆蓋、其他的會留著。
  - 原本的 SQLite 檔案保留不動，要退回只要刪掉 `database.json`（或切回 SQLite）再重新啟動。
  - 不會搬進資料庫的：自訂資料集的資料檔（資料夾的 `uploads/`，資料庫只存說明與權限）和 MCP 目錄快取（會自動重建）。單台伺服器不用處理；多台伺服器要共用 `uploads/` 資料夾，或把它一起複製過去。
  - 轉移之後到重新啟動之前做的修改不會帶過去，建議在沒人使用時，轉移、儲存並切換、重新啟動一次做完。反過來從 SQL Server 搬回 SQLite 也是同樣的步驟。
- 加密金鑰環存在資料庫，所以多台伺服器共用同一個 SQL Server 時，加密的金鑰與登入 cookie 都能互通。
- 報表存檔會檢查「開啟之後是否已被別人改過」，有的話先詢問要不要覆蓋（`ReportSpec.SavedAt`，衝突時 API 回 409）。

## 7. 程式結構

```mermaid
flowchart TB
    WEB["web/（Vue 3 + TypeScript + Pinia + ECharts）"] -->|HTTP /api| API
    subgraph BE["後端（.NET，Clean Architecture）"]
        API["FusionBI.Api<br/>Minimal API、登入、提供前端"] --> INF
        API --> APP
        INF["FusionBI.Infrastructure<br/>Mcp/ · Connectors/ · Fusion/（DuckDB）· Llm/ · Auth/ · Persistence/"] --> APP
        APP["FusionBI.Application<br/>報表執行、目錄、AI、設定、使用者<br/>只依賴 Abstractions 介面"] --> DOM
        DOM["FusionBI.Domain<br/>ReportSpec、DataSourceConnection、SemanticModel（無相依）"]
    end
```

| 擴充 | 做法 |
|---|---|
| 新資料來源類型 | 實作 `IDataSourceConnector`（`Infrastructure/Connectors`），在 `Infrastructure/DependencyInjection.cs` 註冊 |
| 新 MCP 連線方式 | 實作 `IMcpTransport`（`Infrastructure/Mcp`），在 `McpClientPool` 建立 |
| 新 LLM 供應商 | 實作 `ILlmClient`（`Infrastructure/Llm`），在 `LlmClientFactory` 註冊 |
| 換融合引擎 | 實作 `IFusionEngine`（目前是 `DuckDbFusionEngine`） |

## 8. 部署

- 前後端**同一個站台**：ASP.NET Core 同時提供 API 與前端畫面，同網域，不需要 CORS。可以放在站台根目錄或 IIS 虛擬目錄。
- **IIS**：`publish-iis.sh` / `publish-iis.ps1` 產生部署包，步驟見 [iis-deploy.md](iis-deploy.md)。
- **Docker**：`docker compose up -d --build`。

## 9. 設計取捨

| 決定 | 原因 | 代價 |
|---|---|---|
| 資料留在原地，每次查詢時才透過 MCP 取 | 不用同步、不用維護資料倉儲，權限由 MCP 端控管 | 每次取資料取決於來源速度；用快取和參數下推減輕 |
| DuckDB 記憶體內、每次重建 | 免安裝資料庫、沒有狀態要管理、查詢互相隔離 | 資料表要整份放進記憶體；大表建議在 MCP tool 的 SQL 先彙總或加日期條件 |
| 報表存成規格而不是結果 | 每次開啟都是最新資料、可重現、可版本控管 | 需要固定結果時用「快照」 |
| LLM 只產生 SQL 與規格 | 數字可驗證、結果可重現、不設定 AI 也能用 | AI 寫錯 SQL 時要靠試跑與錯誤回饋修正 |
| 設定與帳號用 JSON 檔 | 部署簡單、備份就是複製資料夾 | 不適合大量使用者同時改設定（目前規模足夠） |
