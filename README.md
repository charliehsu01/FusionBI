# FusionBI

> 這是我的個人 side project，用來練習 **.NET 10（Clean Architecture、Minimal API）**、**Vue 3 + TypeScript**、**DuckDB**、**MCP（Model Context Protocol）** 與 **LLM 應用**的整合。歡迎參考、fork 或提出建議；不保證可以直接用在正式環境，使用前請自行評估安全性與穩定性。

**English summary** — FusionBI is a hobby project: a Power BI–style reporting tool that pulls data from **MCP servers**, REST APIs (OpenAPI / Swagger), databases and uploaded CSV / Excel files, joins them across sources in an in-memory **DuckDB**, and lets you build reports by hand or with an **AI Copilot** (OpenAI, Azure OpenAI, Azure AI Foundry or Anthropic Claude). Saved reports run deterministically without AI. It also covers sharing with per-user permissions, token-based iframe embedding, read-only "Ask" Copilot on published views, and snapshots with an expiry. Backend: C# / .NET 10; frontend: Vue 3 + Vite; deploys to IIS or Docker. The UI and docs are in Traditional Chinese. Licensed under MIT.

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

## 功能

| 區域 | 功能 |
|---|---|
| 報表畫布 | 多頁面、12 欄格線、15 種視覺效果（直條 / 堆疊 / 橫條 / 折線 / 區域 / 圓形 / 環圈 / 散佈 / 熱力圖 / 甘特圖 / 卡片 / 資料表 / 交叉分析篩選器 / **HTML 區塊**：用範本自由排版 KPI 卡片、排行榜、直條、進度條、熱度格子、時間軸等，在沙箱中顯示、不能執行 script / **文字方塊**：自訂文字的標題、標籤、註解，可調字級、粗體、對齊、顏色與背景，畫布上雙擊直接修改，可用 `{{start_date}}` 帶入參數）、焦點模式、匯出 CSV、閱讀 / 編輯模式 |
| 自訂資料集 | 每個使用者都能上傳 **CSV / Excel（.xlsx）** 當資料集：自動判斷編碼（UTF-8 / Big5）、分隔符號、標題在哪一列；Excel 可選工作表，日期格式會正確轉換。匯入前先預覽，可改欄位名稱、型別（文字 / 數字 / 日期 / 是非）或不匯入；前導 0 的代碼（員編、郵遞區號）保持文字，民國日期、千分位、金額符號、百分比自動辨識。之後可以「取代」或「附加」新資料。權限：預設只有自己（和管理員）看得到，可以分享給指定的人；管理員可以設成全體共用。上傳的資料集和 MCP 來源一樣可以融合、做報表、給 Copilot 用；沒有權限的人執行報表時會看到清楚的提示。單檔上限與每人空間在「設定 → 一般」調整（預設 50 MB / 500 MB） |
| REST API（OpenAPI） | 公司內部系統有 Swagger 文件就能直接當資料來源：**設定 → 資料來源 → REST API（OpenAPI / Swagger）**，填規格檔網址（例如 `/swagger/v1/swagger.json`，要回傳 JSON）或上傳 JSON / YAML 檔，按「讀取規格」後勾選要開放的 **GET** 端點，每個端點就是一個資料集；端點的路徑與查詢參數變成報表參數（型別、必填、預設值、選項都從規格帶入），回應欄位從規格先帶出來。驗證支援 API Key（標頭或網址參數）、Bearer token、Basic，金鑰加密存檔、畫面遮罩，也可以寫 `${環境變數}`。支援頁碼 / 位移 / 游標分頁（自動讀完所有頁，有列數與頁數上限）、資料位置（例如 `/data/items`）、單一端點預覽。安全：只呼叫 GET；網址一律是 API 伺服器 + 規格路徑，參數會編碼、只放規格宣告過的參數；不跟著轉址；回應上限 50 MB；金鑰不會送到瀏覽器、AI 或 log |
| 資料位置 | MCP tool 回傳的 JSON 有好幾層（例如 `{"data":{"data":[...]}}`、`{"result":"<JSON 文字>"}`）時，系統會自動找出資料列；回傳裡有好幾組資料、自動拿錯時，可以在「工具」頁、加入資料集的預覽，或報表「資料」窗格按 **資料位置 → 變更**，像選資料夾一樣挑要用哪一層（物件是資料夾、清單是表格），右邊即時預覽。存成 dataset 的 `dataPath`（JSON Pointer，例如 `/data/data`）；包成 JSON 文字的層會自動解開 |
| 內建組件 | **熱力圖**（列 × 欄 × 值，單色漸層或正負兩色、自訂顏色與範圍、依合計排序、點格子交叉篩選）與**甘特圖**（工作起訖、分組泳道、進度、狀態上色、里程碑、前置工作箭頭、今天線、日 / 週 / 月 / 季刻度、上下捲動與縮放）。每個組件有自己的欄位角色與專屬設定，屬性面板由後端的組件登錄表（`VisualComponents`）自動產生，AI 也依同一份定義產生；繪圖程式在 `web/src/visuals`。範例報表「組件示範：熱力圖與甘特圖」 |
| 報表主題 | 「常用 → 主題」打開浮動面板（不佔右側窗格，改了立刻看到）：預設組合（深色、海洋、森林、暖陽、極簡）、頁面 / 卡片背景、文字、強調色、圖表配色、卡片圓角；即時套用，隨報表儲存，發佈的常駐畫面與嵌入畫面也會套用。HTML 區塊可用 `var(--fb-accent)` 等主題變數 |
| 篩選 | 報表參數、報表層級篩選、交叉分析篩選器、**點選圖表交叉篩選**，篩選會沿模型關聯傳遞（一 → 多） |
| 嵌入其他系統 | 讓 ERP、入口網站等系統用 iframe 嵌入報表：管理員在 **設定 → 嵌入** 新增系統、取得 API 金鑰（只顯示一次，只存雜湊），設定**可以來換 token 的位址**（對方後端的 IP、IP 範圍或主機名稱）和 **token 有效時間**。對方系統的後端只要帶金鑰呼叫 `POST /api/embed/token`（不用帶內容）就拿到一個只能用一次的 token，iframe 打開 `/embed/{報表}?token=…` 後換成只能看這份報表的唯讀連線，可以一直開著、持續更新（閒置太久或超過最長時間才失效）。可以嵌入全部報表；直接打開網址看不到報表。串接說明見 [docs/embed.md](docs/embed.md) |
| 視覺效果窗格 | 上方切換類型；下面分兩頁：**資料欄位**（要顯示哪些資料：DuckDB SQL 查詢、X / Y / 圖例、組件的欄位角色、交叉篩選欄位）和 **樣式**（怎麼顯示：標題與副標題、隱藏標題列、卡片底色；圖表的每個系列顏色、圖例位置、資料標籤、X / Y 軸標題、格線、平滑或直線；卡片 / 表格 / 篩選器 / 組件的專屬樣式；數值格式；寬高與順序）。樣式只影響這張圖（存在 `style`），整份報表的風格請用「主題」。 |
| 資料窗格 | 報表資料表與欄位、tool 參數、報表參數、從 MCP 目錄加入資料（同一個資料集可換參數加入多次） |
| 引導建立報表 | 建立報表或新增頁面時，先填 **報告對象、報告目的、報告說明**，再挑 **版面風格**（選填）：經營總覽、趨勢追蹤、排行比較、交叉分析、專案進度、精簡摘要，右邊即時預覽版面縮圖；不選就由 AI 自動編排。選好資料後 AI 會先做 **提示詞優化**——對照實際欄位整理成「要回答的問題、關鍵指標、每張圖放什麼」的製作指示，你可以直接修改再產生。指定版面時視覺效果依位置排好寬高並套用建議配色；AI 自由編排時，伺服器會整理版面（每列排滿 12 欄、同列等高）。產生的視覺效果都可以再編輯；「常用 → 整理版面」可隨時重新對齊 |
| 報表設計規範 | AI 產生報表時遵守的設計規範（版面、圖表選擇、標題寫法、數字格式），等同系統內建的「報表設計 skill」。管理員可在 **設定 → AI 模型 → 報表設計規範** 改成公司自己的規範（存在資料庫）；留空使用內建規範 |
| 精緻風格 | 預設的報表樣式：淺色柔和背景、圓角卡片與柔和陰影、標題下的灰色副標題、平滑曲線與漸層面積、圓角漸層長條、甜甜圈中間顯示合計、柔和底色的標題列（textStyle.background = `soft`）。**KPI 卡片**可顯示圖示、漲跌幅與趨勢小圖：KPI 填 x（期間欄位）且 SQL 依期間回傳多列，最後一列是目前的值（設定在「樣式 → 卡片」）。新增 **儀表**（gauge：比率對目標）與 **排行條**（barlist：名稱 + 數值 + 細進度條）兩種組件。想要樸素的樣式可在「主題 → 整體風格」改成經典。內建範例報表「精緻風格範例：銷售營運總覽」示範所有元素 |
| 美化檢查 | 從「建立報表 / 新增頁面」產生時，規格通過驗證後 AI 會再以設計師角度檢查一次（標題寫重點、每張圖有副標題、KPI 樣式、數字格式、圖表類型、配色），並參考實際試跑的資料調整；美化後的版本有問題時會自動改回通過驗證的版本。會多花一些時間，Copilot 會顯示目前進度，完成後視覺效果依序淡入 |
| Copilot | **焦點詢問**：從圖表的 ✨、資料點右鍵或反白文字帶入聚焦內容再提問。**問資料**：AI 自行查目錄 → 向多個 MCP 來源取資料 → DuckDB 融合 → 回答並附圖表，可釘選到報表。**建立 / 修改報表**（Agent 模式）：產生規格並自動試跑、修正；新增的內容放在你目前所在的頁面，完成後停在有變動的那一頁。進入報表時預設打開 Copilot。**參考圖片**：貼上、拖曳或選擇截圖（最多 4 張），AI 會照圖片的版面、圖表類型與配色設計報表（需要能看圖的模型，例如 GPT-4o / GPT-4.1 / GPT-5 或 Claude；圖片只用於當次對話，不會存檔） |
| 工具 | 瀏覽所有 MCP 資料集、依參數表單填寫 tool 參數、預覽資料、在結果上跑 SQL |
| 治理 | 圖形化顯示資料集與跨來源關聯、設定欄位說明與指標定義（AI 會讀取）；**匯入定義**（Excel / CSV 資料字典、FusionBI YAML、dbt schema.yml、Toolbox tools.yaml，先預覽差異再合併或覆蓋）、匯出 Excel 範本 / YAML |
| 設定 | 資料來源（Streamable HTTP / 舊版 SSE / stdio、測試連線）、AI 模型（OpenAI / Azure OpenAI / Azure AI Foundry / Claude，測試連線含工具呼叫檢查）、快取與上限 |
| 品牌 | **設定 → 品牌**：換成公司自己的網站名稱與圖示（6 種內建圖示，或上傳 PNG / JPEG / WebP / SVG logo，200 KB 以下）。存檔後立即生效：登入頁、標題列、瀏覽器分頁與小圖示、常駐畫面。設定存在後台資料庫，同一份程式部署到不同地方可以各自設定 |
| 報表權限與分享 | 每個人只看得到自己建立的報表、別人分享給自己的報表與內建示範報表；系統管理員看得到全部（這個功能上線前就存在的報表歸系統管理員）。報表的「常用 → 分享」可以分享給多個人，各自選「只能看」或「可以編輯」，也可以分享給「所有人」。「只能看」的人打開就是閱讀模式（可以問 Copilot、另存副本）；「可以編輯」的人能修改內容，但只有擁有者與管理員能刪除報表、修改分享對象。權限一律由後端檢查，存檔時不採用前端送來的擁有者 / 分享設定 |
| 唯讀 Copilot | 閱讀模式、只能看的報表、常駐畫面、快照與 iframe 嵌入都可以問 Copilot，但只有 Ask 模式：回答問題、附上臨時圖表，不會修改報表。用 token 開的畫面只能查這份報表已有的資料集（不能查其他來源），快照畫面只根據發佈當時的結果回答；每個系統 + 來源位址每小時最多問 30 次。嵌入網址加 `&copilot=0` 可以不顯示 |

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
| **一般員工** | 從管理員設定好的連線挑資料集、建立 / 編輯 / 發佈報表、使用 Copilot、編輯資料模型；看不到連線網址、參數與金鑰，也進不了設定頁 |

- 管理員在「設定 → 使用者」新增員工帳號（可自動產生初始密碼），員工第一次登入時會被要求改成自己的密碼；之後也可以從右上角選單「修改密碼」。
- 帳號存在 `data/users.json`（只存 PBKDF2 雜湊，已列入 .gitignore）。停用帳號、調整角色或重設密碼會立即讓對方的登入失效。
- 連續登入失敗 5 次會鎖定 5 分鐘。系統至少會保留一位啟用中的管理員。
- 忘記管理員密碼：停止服務後刪除 `data/users.json`，重新啟動會重新建立預設管理員 `admin` / `FusionBI@admin`（報表與設定不受影響）。
- **登入方式**：管理員在「設定 → 登入方式」選擇一般員工用**本機帳號密碼**、**Microsoft Entra ID** 或**公司內部登入**，按「套用登入方式」立即生效。使用單一登入時可以選擇是否仍允許一般員工用帳號密碼、是否打開登入頁就直接轉過去。**系統管理員一律用帳號密碼登入**，入口固定是 **`/admin-login`**（「登入方式」頁最上方有完整網址可以複製，建議加入書籤），單一登入設定錯了也不會被鎖在外面。舊版有啟用 Entra ID 的設定會自動當作「Entra ID，並允許帳號密碼」。
- **Microsoft Entra ID**：填入 Azure 應用程式註冊的租用戶 / 用戶端識別碼（預設 SPA 模式，不需要用戶端密碼；也可切換成需要密碼的 Web 模式）。可設定自動建立帳號、限制 email 網域。完整步驟見 [docs/entra-id.md](docs/entra-id.md)。
- **公司內部登入**（自訂 token 驗證，給公司自己建置的登入中心）：
  1. 員工按「使用公司帳號登入」→ 轉到公司登入頁，網址帶上 FusionBI 的回傳網址（參數名稱可設定，例如 `returnUrl`、`service`；也可以在網址裡寫 `{returnUrl}` 指定位置）。
  2. 登入中心把 token 放在 **cookie**（名稱可設定，要和 FusionBI 在同一個上層網域，例如 `.company.com`；已經登入的人按登入會直接進來），或放在導回網址的**參數 / 表單欄位**。
  3. FusionBI 後端用 token 呼叫公司的**驗證 API**：GET / POST、網址、標頭、內容都可以設定，寫 `{token}`、`{ip}`、`${環境變數}`（例如 `Authorization: Bearer {token}`、`X-Api-Key: ${SSO_API_KEY}`）。標記為機密的標頭加密儲存。
  4. 從回傳的 JSON 取出帳號、姓名、email（欄位用 `data.user.empNo` 這種路徑指定），也可以設定「成功欄位 = 值」（例如 `code = 0`）與錯誤訊息欄位。
  5. 第一次登入自動建立一般員工帳號（或只允許管理員事先建立、帳號名稱等於公司帳號的人）；可設定公司登出頁，員工登出時一併登出。
  
  設定頁有兩種測試：**貼一個 token 測試**（看驗證 API 實際回傳什麼、點一下就能把欄位設成帳號欄位），以及**實際登入測試**（真的走一次公司登入頁再導回設定頁，顯示收到的 token 與回應，不會用那個身分登入）。登入成功後 FusionBI 發自己的登入 cookie（7 天滑動到期），之後不再呼叫驗證 API。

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

## 敏感資料與環境變數

- 設定頁中的金鑰、PAT 會加密後存到後台資料庫 `data/fusionbi.db`（**已列入 .gitignore**，金鑰環也在裡面）。
- 更建議的做法：把密碼放在專案根目錄的 **`.env`**（已 ignore，範本見 `.env.example`），設定頁只填 **`${變數名稱}`**，例如 Tableau 的 `PAT_VALUE` 填 `${TABLEAU_PAT_VALUE}`。
- AI 金鑰留空時會自動讀取 `OPENAI_API_KEY`、`ANTHROPIC_API_KEY`、`AZURE_OPENAI_ENDPOINT` / `AZURE_OPENAI_API_KEY` / `AZURE_OPENAI_DEPLOYMENT`。
- **OpenAI**：填 platform.openai.com 的 API 金鑰與模型（預設 `gpt-6.2-sol`；也可以選 `gpt-6.3-astra`、`gpt-6.1-terra`、`gpt-6-luna` 或自行輸入）。API 位址可改成相容 OpenAI 的內部閘道；組織 / 專案識別碼選填。環境變數 `OPENAI_API_KEY` / `OPENAI_MODEL` / `OPENAI_BASE_URL`。
- **Azure AI Foundry**：端點貼 Foundry 資源網址（`https://{資源}.services.ai.azure.com`），選模型類型（GPT / DeepSeek / Llama 等走 OpenAI 相容，Claude 走 Anthropic）與部署名稱。驗證可用 API 金鑰，或 Microsoft Entra ID（服務主體，或在 Azure 上執行時用受控識別），環境變數 `AZURE_FOUNDRY_ENDPOINT` / `AZURE_FOUNDRY_API_KEY` / `AZURE_FOUNDRY_MODEL`、`AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET`。
- MCP 參數中的 `{dataDir}` 代表 data 資料夾的絕對路徑。

## 發佈與常駐顯示

報表本身就是一份 JSON 規格（存在後台資料庫；`data/reports/` 裡的是範例），存檔後每次開啟都依規格固定產生。在報表功能區按「**發佈 / 常駐**」：

| 方式 | 網址 / 檔案 | 說明 |
|---|---|---|
| 即時常駐儀表板 | `/view/{id}?refresh=300&token=…` | 全螢幕唯讀，每 300 秒重新向 MCP 取資料，適合電視牆。一律要帶 token（token 的取得方式同嵌入），不看是否登入；管理員在「發佈」視窗選一個系統，按「開啟 / 複製」就會自動帶上 token |
| 快照（固定結果） | `/view/{id}?mode=snapshot&token=…`、`/api/reports/{id}/snapshot` | 發佈時把所有頁面的結果存進後台資料庫，之後不再查詢。可選保存 1 / 7 / 30 / 90 天或不過期（預設 7 天）；過期後畫面顯示「快照已過期」，擁有者重新發佈即可（網址不變） |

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

## 安全

- **機密加密**：AI 金鑰、Tableau PAT、HTTP 標頭中標記為機密的值，以 ASP.NET Core Data Protection 加密後寫入後台資料庫；API 只回傳遮罩值。正式環境建議把金鑰環改存 Azure Key Vault / 憑證（`DependencyInjection.cs`）。
- **SQL 沙箱**：視覺效果 SQL 只允許單一 SELECT / WITH，並在關閉外部存取、鎖定設定的記憶體內 DuckDB 執行，碰不到檔案系統、網路或原始資料庫。
- **最小權限**：真正存取資料庫的只有 tools.yaml 中預先定義的 tool（建議 Toolbox 用唯讀帳號）；Tableau 用 `INCLUDE_TOOLS` 只開放讀取 tool。
- **資料庫直接連線**：密碼以 Data Protection 加密後存檔、API 只回傳遮罩（也可以寫 `${環境變數}`）；只執行管理員開放的資料表與自訂查詢，資料表一律 `SELECT`（名稱加引號），自訂查詢存檔與執行前都檢查是單一 `SELECT` / `WITH`（擋下 INSERT / UPDATE / DELETE / MERGE / DDL / EXEC / SELECT INTO / FOR UPDATE / OPENROWSET / DBMS_ 等）；參數一律用驅動的參數綁定，不拼接進 SQL；每次最多取回設定的列數並有逾時。這是第二道防線——**請用唯讀帳號連線**。列出資料表與預覽查詢只有管理員能用。
- **資料量上限**：每次 tool 呼叫的列數上限、每個視覺效果的列數上限可在設定調整。
- **登入與權限**：所有 `/api` 都需要登入（HttpOnly Cookie，SameSite=Lax，7 天滑動到期）。資料來源設定、AI 設定與使用者管理只有管理員能存取（後端強制，不只是前端隱藏）。正式環境請使用 HTTPS（cookie 會自動帶 Secure）。Microsoft Entra ID 登入使用 OpenID Connect 授權碼 + PKCE，ID token 以 Microsoft 公開金鑰驗證簽章、issuer、audience、nonce 與有效期限（`src/FusionBI.Infrastructure/Auth/EntraIdClient.cs`）。公司內部登入的驗證 API 只由後端呼叫，預設必須是 https（測試時可以在設定中允許 http）；導回 FusionBI 的位置只接受站內路徑（不會被拿來轉址到外部網站）；用網址參數帶 token 時，登入必須從 FusionBI 出發（防止別人把自己的 token 做成連結讓你登入成他的帳號），導回後 token 不會留在網址上（`src/FusionBI.Infrastructure/Auth/CompanySsoClient.cs`）。
- **報表權限**：每份報表有擁有者，只能看到自己的、別人分享的與示範報表；所有報表 API 都在後端檢查權限，沒有權限的報表回 404（不透露存在與否）。
- **嵌入與發佈畫面**：一律用一次性 token 開啟，換成只能看那一份報表的唯讀連線；畫面上的 Copilot 只能詢問（Ask 模式），只查那份報表已有的資料集，並有每小時次數上限；快照過期後就不能再看。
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

後台資料預設存在資料夾中的**本機 SQLite**（`fusionbi.db`），也可以在「設定 → 資料庫」改成**遠端 SQL Server**（資料表放在自己的 schema，預設 `fusionbi.fb_documents`，不會和同一個資料庫裡其他系統的資料表打架）；舊版存成 JSON 檔的資料，第一次啟動會自動匯入（說明見 [docs/architecture.md](docs/architecture.md#改用-sqlite--sql-server)）。

資料位置：本機開發用專案的 `data/`；正式環境（IIS）預設是**站台資料夾裡的 `App_Data`**（`appsettings.Production.json`，IIS 預設禁止從網址存取）。部署包不含 `App_Data`，覆蓋更新不會動到報表、設定與帳號；第一次啟動時資料夾若是空的，會自動放入範例資料；之後更新版本時，內建範例（`samples/` 底下的範例資料與範例報表）會自動換成新版，不需要手動複製檔案——資料庫裡的範例報表只有在沒被修改過時才會更新，改過的保留。

## API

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
| POST | `/api/reports/{id}/publish` | 發佈快照（內容 `{"keepDays": 7}`：1、7、30、90，0 = 不過期） |
| GET | `/api/reports/{id}/snapshot` | 快照 JSON（過期回 410） |
| GET | `/api/reports/{id}/snapshot-info` | 快照狀態：發佈時間、到期時間、是否過期 |
| PUT | `/api/reports/{id}/sharing` | 修改分享對象（擁有者或管理員） |
| GET / POST | `/api/embed/{id}/snapshot`、`/api/embed/{id}/copilot`、`/api/embed/{id}/ask` | 嵌入畫面的快照、Copilot 是否可用、唯讀提問 |
| PUT / DELETE | `/api/settings/branding`、`/api/settings/branding/logo` | 品牌設定（管理員） |
| GET | `/api/auth/logo`、`/api/auth/favicon` | 品牌 logo、分頁小圖示（不需登入） |
| POST | `/api/sources/openapi-inspect`、`/api/sources/openapi-preview` | 讀取 OpenAPI 規格、預覽端點資料（管理員） |

## 授權

[MIT](LICENSE)。這是個人練習專案，按現狀提供，不提供任何保證。
