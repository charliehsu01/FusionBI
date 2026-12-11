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
| 設定 | 資料來源（HTTP / stdio、範本、測試連線）、AI 模型（Azure OpenAI / Claude，測試連線）、快取與上限 |

## 快速開始

需要：**.NET 10 SDK**、**Node.js 22+**（前端與 MCP server 都用到 npx）。

```bash
cp .env.example .env    # 填入 ANTHROPIC_API_KEY 或 Azure OpenAI（也可以之後在設定頁填）
bash dev.sh             # macOS / Linux；Windows 用 ./dev.ps1
```

開啟 http://localhost:5173 ，範例報表「銷售總覽」會直接顯示。

### 預設的範例資料來源（demo 用）

第一次啟動會自動建立三個資料來源，不需任何帳號即可練習：

| 資料來源 | 類型 | 說明 |
|---|---|---|
| **Google MCP Toolbox（SQLite 銷售資料庫）** | 真正的 MCP（stdio） | 由 FusionBI 以 `npx @toolbox-sdk/server --stdio` 啟動，設定檔 `data/samples/toolbox/tools.yaml`、資料庫 `sales.db`。tools：`get_orders`、`list_products`、`sales_by_month` |
| **Tableau CRM 客戶（模擬資料）** | 範例 JSON | 模擬 Tableau 的客戶主檔，用來示範跨來源融合。可換成真正的 Tableau MCP（見下方） |
| **CoinGecko 加密貨幣行情** | 公開遠端 MCP（HTTP，免金鑰） | `https://mcp.api.coingecko.com/mcp`，需網路，有共用速率限制 |

範例報表把 Toolbox 的訂單、產品和模擬 Tableau 的客戶在 DuckDB 中 JOIN，點選圖表或交叉分析篩選器會連動篩選。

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
│   │   ├── Mcp/                  MCP client（Streamable HTTP、stdio）與連線池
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
- 目前沒有登入機制；部署到多人環境前請放在反向代理 / SSO 之後，或加上 ASP.NET Core Authentication。

## 開發

```bash
dotnet build FusionBI.sln
dotnet test FusionBI.sln
cd web && npm run typecheck && npm run build   # 輸出到 src/FusionBI.Api/wwwroot
```

部署：`docker compose up -d --build`，開 http://localhost:8080 。資料保存在 `fusionbi-data` volume。

## API

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/healthz` | 健康檢查 |
| GET | `/api/status` | 版本、AI 模型、資料來源 |
| GET | `/api/settings/` | 設定（機密已遮罩） |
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
