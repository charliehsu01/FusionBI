# FusionBI

Power BI 風格的報表工具：連接多個 **MCP 資料來源**（Google MCP Toolbox for Databases、Tableau MCP、其他 MCP server），在 **DuckDB** 中跨來源融合；用自然語言**問答**或讓 AI **組合報表**（Azure OpenAI 或 Anthropic Claude）。報表存檔後依規格**固定產生**，不再經過 AI。

![架構](docs/architecture.svg)

## 功能

| 區域 | 功能 |
|---|---|
| 報表畫布 | 多頁面、12 欄格線、11 種視覺效果（直條 / 堆疊 / 橫條 / 折線 / 區域 / 圓形 / 環圈 / 散佈 / 卡片 / 資料表 / 交叉分析篩選器）、焦點模式、匯出 CSV、閱讀 / 編輯模式 |
| 篩選 | 報表參數、報表層級篩選、交叉分析篩選器、**點選圖表交叉篩選**，篩選會沿模型關聯傳遞（一 → 多） |
| 視覺效果窗格 | 切換類型、SQL 編輯、X / Y / 圖例欄位、交叉篩選欄位、格式、版面 |
| 資料窗格 | 報表資料表與欄位、tool 參數（JSON）、報表參數、從 MCP 目錄加入資料 |
| Copilot | **問資料**：AI 自行查目錄 → 向多個 MCP 來源取資料 → DuckDB 融合 → 回答並附圖表，可釘選到報表。**建立 / 修改報表**：產生規格並自動試跑、修正 |
| 資料檢視 | 瀏覽所有 MCP 資料集、預覽資料、在結果上跑 SQL |
| 模型檢視 | 圖形化顯示資料集與跨來源關聯、設定欄位說明與指標定義（AI 會讀取） |
| 設定 | 資料來源（Streamable HTTP / 舊版 SSE / stdio、測試連線）、AI 模型（Azure OpenAI / Claude，測試連線）、快取與上限 |

## 快速開始

需要：**.NET 10 SDK**、**Node.js 22+**（前端與 MCP server 都用到 npx）。

```bash
cp .env.example .env    # 填入 ANTHROPIC_API_KEY 或 Azure OpenAI（也可以之後在設定頁填）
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
| **一般員工** | 從管理員設定好的連線挑資料集、建立 / 編輯 / 發佈報表、使用 Copilot、編輯資料模型；看不到連線網址、參數與金鑰，也進不了設定頁 |

- 管理員在「設定 → 使用者」新增員工帳號（可自動產生初始密碼），員工第一次登入時會被要求改成自己的密碼；之後也可以從右上角選單「修改密碼」。
- 帳號存在 `data/users.json`（只存 PBKDF2 雜湊，已列入 .gitignore）。停用帳號、調整角色或重設密碼會立即讓對方的登入失效。
- 連續登入失敗 5 次會鎖定 5 分鐘。系統至少會保留一位啟用中的管理員。
- 忘記管理員密碼：停止服務後刪除 `data/users.json`，重新啟動會重新建立預設管理員 `admin` / `FusionBI@admin`（報表與設定不受影響）。
- **Microsoft Entra ID 單一登入**：管理員在「設定 → 單一登入」填入 Azure 應用程式註冊的租用戶 / 用戶端識別碼並啟用（預設 SPA 模式，不需要用戶端密碼；也可切換成需要密碼的 Web 模式），登入頁就會出現「使用 Microsoft 帳號登入」。僅限一般員工，**系統管理員一律用帳號密碼登入**。可設定自動建立帳號、限制 email 網域；設定立即生效。完整步驟見 [docs/entra-id.md](docs/entra-id.md)。

### 內建的範例資料來源（demo 用）

系統內建三個範例資料來源，**全部在伺服器本機執行，不需要網路與任何帳號**，標示「🔒 內建範例」：不能修改或刪除，不需要時可以停用。

| 資料來源 | 怎麼運作 | 說明 |
|---|---|---|
| **Google MCP Toolbox（本機 SQLite 銷售資料庫）** | 真正的 MCP server，FusionBI 以 `npx @toolbox-sdk/server --stdio` 在本機啟動 | 查詢本機的 `data/samples/toolbox/sales.db`（設定檔 `tools.yaml`）。tools：`get_orders`、`list_products`、`sales_by_month`。第一次啟動時 npx 需要下載套件 |
| **Tableau CRM 客戶（本機模擬資料）** | 讀取本機 JSON 檔，模擬 Tableau 的資料 | `data/samples/tableau/`，用來示範跨來源融合；要接真正的 Tableau 見下方「練習 Tableau MCP」 |
| **政府開放資料（本機 CSV / JSON 資料夾）** | 讀取本機資料夾，每個檔案就是一個資料集 | 把 [政府資料開放平臺](https://data.gov.tw/) 下載的 CSV 放進 `data/opendata/` |

範例報表把 Toolbox 的訂單、產品和模擬 Tableau 的客戶在 DuckDB 中 JOIN，點選圖表或交叉分析篩選器會連動篩選。

正式的資料來源（公司資料庫的 MCP Toolbox、Tableau Cloud / Server、其他 MCP server）由**系統管理員**在「設定 → 資料來源 → 新增資料來源」設定；一般員工只能使用，看不到連線網址與金鑰。

### 手動融合（不需要 AI）

AI 只是輔助，所有融合都能手動完成：

- **模型關聯**：「模型」頁用下拉選單把不同來源的欄位連起來；篩選會沿關聯傳遞。
- **合併資料表**：報表「資料」窗格 →「合併」：選左右兩張表、JOIN 方式（內部 / 左外部 / 右外部 / 完整外部 / 上下附加）、對應鍵與輸出欄位，產生一張新的資料表（DuckDB VIEW），可預覽。
- **欄位模式視覺效果**：「視覺效果」窗格選「欄位模式」：選資料表、類別（可依日/月/季/年分組）、值與彙總方式（加總 / 平均 / 計數 / 相異計數 / 最小 / 最大）、排序與前 N 筆，自動產生 SQL。
- 進階使用者可切到「SQL 模式」直接寫 DuckDB SQL。

### 練習 Tableau MCP

依 [docs/tableau-setup.md](docs/tableau-setup.md)：申請免費的 Tableau Developer 沙箱或 Tableau Cloud 試用 → 建立 PAT → 把密碼放進 `.env` → 在設定頁用「Tableau MCP（本機啟動）」範本連線。

### 接上你自己的資料

- **Google MCP Toolbox**：用「Google MCP Toolbox（本機啟動）」範本指向你的 `tools.yaml`，或用 HTTP 範本連到 `http://127.0.0.1:5000/mcp`。
- **模型**：在「模型」頁把不同來源的資料集用欄位連起來，並寫下指標定義（AI 會讀取）。

## 敏感資料與環境變數

- 設定頁中的金鑰、PAT 會加密後存到 `data/settings.json`（**已列入 .gitignore**，金鑰環 `data/keys/` 也是）。
- 更建議的做法：把密碼放在專案根目錄的 **`.env`**（已 ignore，範本見 `.env.example`），設定頁只填 **`${變數名稱}`**，例如 Tableau 的 `PAT_VALUE` 填 `${TABLEAU_PAT_VALUE}`。
- AI 金鑰留空時會自動讀取 `ANTHROPIC_API_KEY`、`AZURE_OPENAI_ENDPOINT` / `AZURE_OPENAI_API_KEY` / `AZURE_OPENAI_DEPLOYMENT`。
- MCP 參數中的 `{dataDir}` 代表 data 資料夾的絕對路徑。

## 發佈與常駐顯示

報表本身就是一份 JSON 規格（`data/reports/{id}.json`），存檔後每次開啟都依規格固定產生。在報表功能區按「**發佈 / 常駐**」：

| 方式 | 網址 / 檔案 | 說明 |
|---|---|---|
| 即時常駐儀表板 | `/view/{id}?refresh=300` | 全螢幕唯讀，每 300 秒重新向 MCP 取資料，適合電視牆 |
| 快照（固定結果） | `/view/{id}?mode=snapshot`、`/api/reports/{id}/snapshot` | 發佈時把所有頁面的結果存成 `data/snapshots/{id}.json`，之後不再查詢 |
| 獨立 HTML | `/api/reports/{id}/export.html` | 單一 HTML 檔，資料與 ECharts 都內嵌，離線也能開 |

## 運作方式

```
建立 / 修改報表（只有這一步用 AI）
  自然語言 → LLM（tool calling）→ 報表規格 → 驗證 → 試跑 → 錯誤回饋給 LLM 修正 → 存成 data/reports/{id}.json

開啟報表（不經過 AI，結果固定）
  規格 ──► 依 datasets 平行呼叫各 MCP tool（有快取）
       ──► 全部載入一個記憶體內 DuckDB：__raw_{name}（原始）與 {name}（篩選後）
       ──► 套用篩選，沿關聯傳遞到「多」端
       ──► SET enable_external_access = false
       ──► 每個視覺效果執行自己的 SQL（跨來源 JOIN 在這裡）
```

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
│   │   ├── Llm/                  Azure OpenAI、Anthropic Claude（統一 tool calling）
│   │   └── Persistence/          JSON 檔案儲存（原子寫入）、Data Protection 加密機密
│   └── FusionBI.Api/             ASP.NET Core Minimal API、ProblemDetails、健康檢查、提供前端
├── web/                          Vue 3 + TypeScript + Pinia + Vue Router + ECharts
├── tests/FusionBI.UnitTests/     xUnit
├── data/                         模型、報表、範例資料（settings.json / keys / snapshots 不進版控）
├── docs/                         架構圖、Tableau 練習手順
├── Dockerfile / docker-compose.yml
└── .github/workflows/ci.yml
```

相依方向：`Api → Infrastructure → Application → Domain`。新增資料來源類型 = 實作 `IDataSourceConnector` 並在 `Infrastructure/DependencyInjection.cs` 註冊；新增 LLM 供應商 = 實作 `ILlmClient`。

## 安全

- **機密加密**：AI 金鑰、Tableau PAT、HTTP 標頭中標記為機密的值，以 ASP.NET Core Data Protection 加密後寫入 `data/settings.json`；API 只回傳遮罩值。正式環境建議把金鑰環改存 Azure Key Vault / 憑證（`DependencyInjection.cs`）。
- **SQL 沙箱**：視覺效果 SQL 只允許單一 SELECT / WITH，並在關閉外部存取、鎖定設定的記憶體內 DuckDB 執行，碰不到檔案系統、網路或原始資料庫。
- **最小權限**：真正存取資料庫的只有 tools.yaml 中預先定義的 tool（建議 Toolbox 用唯讀帳號）；Tableau 用 `INCLUDE_TOOLS` 只開放讀取 tool。
- **資料量上限**：每次 tool 呼叫的列數上限、每個視覺效果的列數上限可在設定調整。
- **登入與權限**：所有 `/api` 都需要登入（HttpOnly Cookie，SameSite=Lax，7 天滑動到期）。資料來源設定、AI 設定與使用者管理只有管理員能存取（後端強制，不只是前端隱藏）。正式環境請使用 HTTPS（cookie 會自動帶 Secure）。Microsoft Entra ID 登入使用 OpenID Connect 授權碼 + PKCE，ID token 以 Microsoft 公開金鑰驗證簽章、issuer、audience、nonce 與有效期限（`src/FusionBI.Infrastructure/Auth/EntraIdClient.cs`）。
- 一般員工可以呼叫管理員設定好的連線上的任何 tool；若某個 MCP server 含有會寫入資料的 tool，請在 MCP 端（例如 tools.yaml、Tableau `INCLUDE_TOOLS`）只開放唯讀 tool。

## 開發

```bash
dotnet build FusionBI.sln
dotnet test FusionBI.sln
cd web && npm run typecheck && npm run build   # 輸出到 src/FusionBI.Api/wwwroot
```

## 部署

前端與後端**同一個站台**部署：ASP.NET Core 同時提供 API 與前端畫面（同網域，登入 cookie 直接可用、不需要 CORS）。
同一份部署包可以放在站台根目錄或 IIS 虛擬目錄（例如 `/FusionBI/`），不用重新建置。

- **IIS（Windows Server）**：`bash publish-iis.sh`（Mac）或 `.\publish-iis.ps1`（Windows）產生 `publish/FusionBI-iis.zip`，完整步驟見 [docs/iis-deploy.md](docs/iis-deploy.md)。
- **Docker**：`docker compose up -d --build`，開 http://localhost:8080 。資料保存在 `fusionbi-data` volume。

資料位置：本機開發用專案的 `data/`；正式環境（IIS）預設是**站台資料夾裡的 `App_Data`**（`appsettings.Production.json`，IIS 預設禁止從網址存取）。部署包不含 `App_Data`，覆蓋更新不會動到報表、設定與帳號；第一次啟動時資料夾若是空的，會自動放入範例資料。

## API

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/healthz` | 健康檢查（不需登入） |
| GET / POST | `/api/auth/me`、`/api/auth/login`、`/api/auth/logout`、`/api/auth/setup` | 登入狀態、登入登出、第一次建立管理員 |
| POST | `/api/auth/password` | 修改自己的密碼 |
| POST | `/api/auth/entra/spa/start`、`/api/auth/entra/spa/complete` | Microsoft Entra ID 登入（SPA 模式：瀏覽器 PKCE，後端驗證 ID token） |
| GET | `/api/auth/entra/login`、`/api/auth/entra/callback` | Microsoft Entra ID 登入（Web 模式：後端以用戶端密碼換取） |
| PUT / POST | `/api/settings/entra`、`/api/settings/entra/test` | 單一登入設定與測試（管理員） |
| GET / POST / PUT / DELETE | `/api/users/…` | 使用者管理（管理員） |
| GET | `/api/status` | 版本、AI 模型、資料來源 |
| GET | `/api/settings/` | 設定（機密已遮罩，管理員） |
| PUT / POST | `/api/settings/llm`、`/api/settings/llm/test` | 儲存 / 測試 AI 模型 |
| POST / PUT / DELETE | `/api/sources/…` | 資料來源 CRUD；`POST /api/sources/test` 測試連線；`POST /api/sources/preview` 預覽資料 |
| GET | `/api/catalog?refresh=` | 所有資料來源的資料集與欄位 |
| GET / PUT | `/api/model` | 語意模型（關聯、說明、指標定義） |
| GET / PUT / DELETE | `/api/reports/{id}` | 報表規格 |
| POST | `/api/reports/{id}/run`、`/api/reports/run-draft` | 執行報表（參數、篩選、頁面） |
| POST | `/api/reports/query` | 單次 SQL 查詢 |
| POST | `/api/ai/ask` | 自然語言問答 |
| POST | `/api/ai/generate-report` | 自然語言產生 / 修改報表 |
| POST | `/api/reports/{id}/publish` | 發佈快照 |
| GET | `/api/reports/{id}/snapshot`、`/api/reports/{id}/export.html` | 快照 JSON、獨立 HTML |
