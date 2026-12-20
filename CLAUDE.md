# FusionBI — 給 Claude Code 的專案說明

Power BI 風格的 BI 工具：多個 MCP 資料來源（Google MCP Toolbox、Tableau MCP…）→ DuckDB 融合 → 報表；AI（Azure OpenAI / Claude）負責問答與產生報表規格。架構見 docs/architecture.md，使用方式見 README.md。

## 架構原則（修改時務必維持）

1. **分層相依**：`Api → Infrastructure → Application → Domain`。Application 只依賴 `Application/Abstractions` 中的介面，不可直接引用 DuckDB、HttpClient 具體實作或檔案系統。
2. **報表執行不呼叫 LLM**（`ReportExecutionService`）。LLM 只出現在 `Application/Ai`（`AskService`、`ReportAuthoringService`），結果可重現。
3. **AI 的數字必須來自查詢**：問答 agent 只能透過 `run_query` / `show_visual` 工具取得數據。
4. **SQL 安全邊界**：使用者 / AI 的 SQL 必須通過 `SqlGuard.IsSingleSelect`，且只在 `DuckDbFusionEngine` 中、`enable_external_access = false` 之後執行。
5. **機密**：`SecretPair.Secret = true` 與 API 金鑰經 `SettingsStore` 加密；API 回應一律經 `SettingsService` 遮罩。
6. **權限**：所有 `/api` 預設需要登入（`Program.cs` 的 `RequireAuthorization()`）。新增會改動資料來源連線、AI 設定或使用者的端點，必須加 `.RequireAuthorization(Policies.Admin)`；前端隱藏只是體驗，後端才是防線。
7. **規格格式變動**要同步：`Domain/Reports/ReportSpec.cs`、`SpecValidator`、`Application/Ai/SpecSchema.cs`（給 LLM 的 schema 與規則）、`web/src/api/types.ts`、README。

## 擴充點

- 新資料來源類型：實作 `IDataSourceConnector`（`Infrastructure/Connectors`），在 `Infrastructure/DependencyInjection.cs` 註冊，前端 `utils/catalog.ts` 加標籤 / 圖示、`SourceEditor.vue` 加範本。
- 新 LLM 供應商：實作 `ILlmClient`（`Infrastructure/Llm`），在 `LlmClientFactory` 與 `Domain/Settings` 加設定。
- 新視覺效果：`WidgetType` enum、`SpecSchema.VisualTypes`、前端 `ChartVisual.vue` / `VisualHost.vue`、`Icon.vue`、`VisualizationsPane.vue`。
- HTML 區塊的範本引擎只有一份：`Application/Reports/HtmlTemplate.cs`（後端套資料，前端只用沙箱 iframe 顯示）。輸出一律經 `HtmlTemplate.Document`（CSP 禁止 script）；資料值一律跳脫，不要新增「不跳脫」的語法。

## 指令

```bash
bash dev.sh                               # API :5080 + 前端 :5173
dotnet build FusionBI.sln && dotnet test FusionBI.sln
cd web && npm run typecheck && npm run build
```

## 慣例

- C#：file-scoped namespace、primary constructor、nullable 開啟、`FusionJson.Options`（camelCase、enum 字串）。
- 錯誤：例外由 `ApiExceptionHandler` 轉成 ProblemDetails；驗證錯誤用 `Validation.Problem(errors)`。
- 前端：Vue 3 `<script setup lang="ts">`、Pinia store（`stores/app.ts`、`stores/report.ts`）、不使用 UI 套件，樣式變數在 `styles/global.css`，配色仿 Power BI。
- 介面與錯誤訊息一律繁體中文。
