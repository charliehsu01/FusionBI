// 與後端 FusionBI.Domain / Application 的 DTO 對應（camelCase、enum 為 camelCase 字串）

export type Scalar = string | number | boolean | null
export type Row = Record<string, Scalar>
export type Json = Scalar | Json[] | { [k: string]: Json }

export type ParameterType = 'string' | 'number' | 'date'
export type WidgetType = 'kpi' | 'table' | 'bar' | 'hbar' | 'stacked' | 'line' | 'area' | 'pie' | 'donut' | 'scatter' | 'heatmap' | 'gantt' | 'gauge' | 'barlist' | 'slicer' | 'html' | 'text'
export type ValueFormat = 'number' | 'currency' | 'percent'
export type FilterOperator = 'in' | 'notIn' | 'between' | 'gte' | 'lte' | 'contains'

export interface ReportParameter {
  name: string
  type: ParameterType
  label?: string
  default?: Scalar
}

export interface DatasetSpec {
  name: string
  source: string
  tool: string
  args: Record<string, Json>
  /** 資料位置：回傳內容中當成資料表的那一層（例如 /data/data）；省略 = 自動 */
  dataPath?: string | null
}

/** tool 回傳內容的結構（資料位置選擇器） */
export interface DataShapeNode {
  path: string
  name: string
  kind: 'object' | 'array' | 'value'
  count: number | null
  preview: string | null
  /** 這一層原本是 JSON 文字，系統會自動解開 */
  fromString: boolean
  children: DataShapeNode[]
}
export interface DataShape {
  root: DataShapeNode
  /** 「自動」會拿的位置；null = 整份當成一列 */
  autoPath: string | null
  /** tool 實際回傳的文字（截斷） */
  raw?: string | null
}

export interface WidgetSpec {
  id: string
  type: WidgetType
  title: string
  sql: string
  x?: string
  y?: string[]
  series?: string
  field?: string
  format?: ValueFormat
  width: number
  height: number
  /** 舊版「欄位模式」的設定（已移除，只為了讀得懂舊報表；查詢一律用 sql） */
  query?: VisualQuery | null
  /** HTML 區塊的範本（type = html） */
  html?: string | null
  /** 文字區塊（type = text）的內容，可用 {{參數}} */
  text?: string
  textStyle?: TextStyle
  /** 內建組件（熱力圖、甘特圖）的欄位對應：角色 → SQL 輸出欄位 */
  roles?: Record<string, string> | null
  /** 內建組件的專屬設定 */
  options?: Record<string, Json> | null
  /** 交叉分析篩選器的排列方式、順序、單選 */
  slicerStyle?: SlicerStyle | null
  /** 標題下方的灰色說明（單位、期間、計算方式）；文字區塊顯示在主文字下方 */
  subtitle?: string | null
  /** KPI 卡片的圖示、比較說明與趨勢小圖 */
  kpiStyle?: KpiStyle | null
  /** 表格樣式：分組合併、轉置、欄位內長條、正負長條、目標燈號 */
  tableStyle?: TableStyle | null
  /** 這個視覺效果自己的顯示樣式（不影響報表主題） */
  style?: VisualStyle | null
}

export type LegendPosition = 'auto' | 'top' | 'bottom' | 'right' | 'none'

/** 單一視覺效果的顯示樣式（「樣式」窗格）。省略 = 照報表主題 / 預設 */
export interface VisualStyle {
  /** 隱藏標題列 */
  hideTitle?: boolean | null
  /** 卡片底色 #RRGGBB */
  background?: string | null
  /** 標題 / 副標題文字顏色 #RRGGBB（省略 = 主題） */
  titleColor?: string | null
  subtitleColor?: string | null
  /** 內文顏色：圖表座標軸、圖例、資料標籤，表格、KPI、交叉篩選器的文字 */
  textColor?: string | null
  /** 這張圖的配色（依系列順序） */
  colors?: string[] | null
  legend?: LegendPosition | null
  /** 在長條 / 資料點上顯示數值 */
  dataLabels?: boolean | null
  xTitle?: string | null
  yTitle?: string | null
  /** false = 隱藏格線 */
  gridLines?: boolean | null
  /** 折線 / 面積：平滑或直線；省略 = 依報表風格 */
  smooth?: boolean | null
}

export type KpiIcon = 'money' | 'cart' | 'users' | 'user' | 'chart' | 'trend' | 'target' | 'box' | 'clock' | 'star' | 'globe' | 'percent' | 'check' | 'alert' | 'file' | 'spark'

/**
 * KPI 樣式。KPI 有 x（時間欄位）且 SQL 回傳多列時：最後一列 = 目前的值、倒數第二列 = 比較基準、全部畫成趨勢小圖。
 * 沒有 x 但 y 有兩個欄位時：第二個欄位當比較基準。
 */
export interface KpiStyle {
  icon?: KpiIcon | null
  /** 漲跌幅旁的說明，例如「較上月」「YoY」 */
  compareLabel?: string | null
  /** true = 越小越好（下降顯示綠色） */
  invert?: boolean | null
  sparkline?: 'line' | 'bar' | 'none' | null
}

export type TableColumnDisplay = 'text' | 'bar' | 'diverging' | 'status'

/** 表格中一個欄位的顯示方式 */
export interface TableColumnStyle {
  /** SQL 回傳的欄位名稱 */
  name: string
  /** text 一般；bar 欄位內長條；diverging 正負長條（減少往左、增加往右）；status 燈號 */
  display?: TableColumnDisplay | null
  /** status：要比較的目標欄位（超過 = 紅、未超過 = 綠、空白 = 灰） */
  target?: string | null
  /** true = 越大越好 */
  invert?: boolean | null
  /** 欄標題上方的分組標題（相鄰相同的合併） */
  group?: string | null
  /** 顯示的欄標題 */
  label?: string | null
  hidden?: boolean | null
  /** 圖例文字：status [超過, 未超過, 無資料]；diverging [減少, 增加] */
  legend?: string[] | null
}

/** 表格樣式（企業看板常見的監控表）。全部選填 */
export interface TableStyle {
  /** 要合併的分組欄（由左到右） */
  merge?: string[] | null
  /** 轉置：第一欄的值變成欄標題、其餘欄位各成一列 */
  transpose?: boolean | null
  /** 總計列（有設定樣式時預設不顯示） */
  totals?: boolean | null
  columns?: TableColumnStyle[] | null
}

export interface SlicerStyle {
  /** vertical = 直式清單（預設）；horizontal = 橫向按鈕；dropdown = 下拉選單 */
  layout?: 'vertical' | 'horizontal' | 'dropdown' | null
  /** data = 照查詢結果（預設）；asc = 由小到大；desc = 由大到小 */
  sort?: 'data' | 'asc' | 'desc' | null
  single?: boolean | null
}

/** 內建組件定義（後端 /api/visuals）：屬性面板依此自動產生 */
export type RoleKind = 'category' | 'number' | 'date' | 'text' | 'any'
export interface VisualRoleDef { name: string; label: string; kind: RoleKind; required: boolean; help: string; measure: boolean }
export interface VisualOptionDef {
  name: string
  label: string
  kind: 'enum' | 'bool' | 'number' | 'color'
  default?: Json
  help: string
  values?: string[] | null
  valueLabels?: string[] | null
  min?: number | null
  max?: number | null
  visibleWhen?: string | null
  group: string
}
export interface VisualComponentDef {
  type: WidgetType
  key: string
  label: string
  description: string
  aggregates: boolean
  roles: VisualRoleDef[]
  options: VisualOptionDef[]
  defaultWidth: number
  defaultHeight: number
}

export type DateGrain = 'day' | 'week' | 'weekday' | 'month' | 'quarter' | 'year'
export interface RoleBinding { field: string; aggregate?: Aggregate | null; dateGrain?: DateGrain | null }

export type Aggregate = 'sum' | 'avg' | 'count' | 'countDistinct' | 'min' | 'max'

export interface VisualMeasure {
  field: string
  aggregate: Aggregate
  alias: string
}

export interface VisualQuery {
  table: string
  dimension?: string | null
  dateGrain?: 'day' | 'month' | 'quarter' | 'year' | null
  series?: string | null
  measures: VisualMeasure[]
  limit?: number | null
  sort?: 'value_desc' | 'value_asc' | 'dimension' | null
  /** 內建組件的欄位模式：角色 → 原始欄位 */
  roles?: Record<string, RoleBinding> | null
}

export type JoinType = 'inner' | 'left' | 'right' | 'full' | 'union'

export interface MergeDefinition {
  left: string
  right: string
  joinType: JoinType
  keys: { left: string; right: string }[]
  columns: { side: 'left' | 'right'; column: string; alias: string }[]
}

export interface DerivedTable {
  name: string
  description?: string
  sql: string
  merge?: MergeDefinition | null
}

export interface FilterSpec {
  field: string
  operator: FilterOperator
  values: Scalar[]
}

export interface ReportPage {
  id: string
  name: string
  widgets: WidgetSpec[]
}

export interface ReportRelationship {
  from: string
  to: string
}

export interface ReportSpec {
  version: number
  id: string
  title: string
  description?: string
  parameters: ReportParameter[]
  datasets: DatasetSpec[]
  filters: FilterSpec[]
  pages: ReportPage[]
  relationships: ReportRelationship[]
  views: DerivedTable[]
  /** 選填：報表主題 */
  theme?: ReportTheme | null
  /** 伺服器上次儲存的時間（用來偵測別人同時修改） */
  savedAt?: string
  /** 擁有者與分享（伺服器管理，存檔時不會採用前端的值） */
  access?: ReportSharing | null
  /** 目前使用者的權限（伺服器回傳） */
  myAccess?: ReportAccessLevel | null
  /** 建立報表時填的需求（報告對象、目的、說明、版面風格） */
  brief?: ReportBrief | null
}

/** 建立報表 / 新增頁面時填的需求 */
export interface ReportBrief {
  audience?: string | null
  purpose?: string | null
  description?: string | null
  /** 版面風格 id；空白 = AI 自由編排 */
  layoutId?: string | null
  /** AI 優化後實際用來產生的需求 */
  prompt?: string | null
}

/** 版面風格的一個位置 */
export interface LayoutSlot {
  type: WidgetType
  width: number
  height: number
  purpose: string
}

/** 預設的版面風格 */
export interface ReportLayout {
  id: string
  name: string
  description: string
  bestFor: string
  slots: LayoutSlot[]
  theme?: ReportTheme | null
}

/** 產生報表的一個步驟（任務清單） */
export interface GenerationStep {
  id: string
  label: string
  state: 'pending' | 'running' | 'done' | 'failed' | 'skipped'
  detail?: string | null
}

/** 提示詞優化的結果 */
export interface RefinedBrief {
  title: string
  prompt: string
  model: string
}

export interface ReportSummary {
  id: string
  title: string
  description?: string
  pageCount: number
  visualCount: number
  updatedAt: string
  /** 擁有者與分享（只回傳給能管理的人） */
  access?: ReportSharing | null
  myAccess: ReportAccessLevel
  ownerName?: string
  /** 有分享給別人或所有人 */
  shared: boolean
  /** 自己建立的報表 */
  mine?: boolean
  /** 別人的報表怎麼分享給我：user = 指定給我、everyone = 分享給所有人 */
  sharedVia?: 'user' | 'everyone' | null
  /** 自己的報表分享給幾個人 */
  shareCount?: number
  sharedEveryone?: boolean
  /** 最後一次發佈快照（沒有發佈過 = 沒有） */
  snapshotPublishedAt?: string | null
  snapshotExpiresAt?: string | null
}

// ── 報表權限 ──
export type ReportPermission = 'none' | 'view' | 'edit'
/** 目前使用者的權限：manage = 擁有者或系統管理員（可以刪除、改分享） */
export type ReportAccessLevel = 'none' | 'view' | 'edit' | 'manage'
export interface ReportShare { userId: string; permission: ReportPermission }
export interface ReportSharing {
  ownerId?: string | null
  ownerName?: string | null
  everyone: ReportPermission
  users: ReportShare[]
  /** 從別人分享的報表另存的副本：原本的擁有者（這種副本不能再分享） */
  copiedFromOwnerId?: string | null
  copiedFromOwnerName?: string | null
}

/** 首頁「示範報表」的一張卡片 */
export interface SampleReportInfo {
  id: string
  title: string
  description?: string | null
  pageCount: number
  visualCount: number
  /** 被刪掉了就是 false（可以還原） */
  exists: boolean
  /** 和內建版本不同（有人改過） */
  edited: boolean
}

export interface ColumnInfo {
  name: string
  type: string
}

export interface VisualResult {
  id: string
  columns: ColumnInfo[]
  rows: Row[]
  truncated: boolean
  error?: string | null
  /** HTML 區塊：套上資料後的完整文件（沙箱 iframe 顯示） */
  html?: string | null
}

export interface DatasetRunInfo {
  name: string
  source: string
  tool: string
  rowCount: number
  fromCache: boolean
  elapsedMs: number
  error?: string | null
}

export interface RunResult {
  ranAt: string
  parameters: Record<string, Scalar>
  filters: FilterSpec[]
  datasets: DatasetRunInfo[]
  visuals: VisualResult[]
  warnings: string[]
}

export interface QueryResponse {
  result: VisualResult
  datasets: DatasetRunInfo[]
}

// ---------- 資料來源與目錄 ----------

export type DataSourceKind = 'googleToolbox' | 'tableau' | 'genericMcp' | 'mock' | 'upload' | 'database' | 'openApi' | 'platform'

export type DatabaseEngine = 'sqlServer' | 'oracle'
export type DatabaseParameterType = 'string' | 'number' | 'date'

/** 開放給報表的資料表或檢視表（schema.名稱） */
export interface DatabaseTable { name: string; description?: string | null }

export interface DatabaseQueryParameter {
  name: string
  type: DatabaseParameterType
  required: boolean
  /** 預設值（日期寫 yyyy-MM-dd） */
  default?: string | null
  description?: string | null
}

/** 管理員寫好的查詢：只能 SELECT / WITH；參數 SQL Server 寫 @名稱、Oracle 寫 :名稱 */
export interface DatabaseQuery {
  name: string
  label?: string | null
  description?: string | null
  sql: string
  parameters: DatabaseQueryParameter[]
}

/** 資料庫直接連線（SQL Server / Oracle）的設定 */
export interface DatabaseSourceSettings {
  engine: DatabaseEngine
  host: string
  port?: number | null
  /** SQL Server：資料庫名稱；Oracle：服務名稱 */
  database?: string | null
  /** SQL Server 留空 = Windows 驗證 */
  user?: string | null
  /** 已存的密碼會顯示成遮罩；也可以寫 ${環境變數} */
  password?: string | null
  options?: string | null
  maxRows: number
  tables: DatabaseTable[]
  queries: DatabaseQuery[]
}

export interface DatabaseObject { schema: string; name: string; type: string }
export interface DatabasePreview { columns: ColumnInfo[]; rows: Row[]; truncated: boolean; elapsedMs: number }

// ── REST API（OpenAPI / Swagger） ──
export type OpenApiAuthType = 'none' | 'apiKey' | 'bearer' | 'basic'
export type OpenApiPagingType = 'none' | 'page' | 'offset' | 'cursor'

export interface OpenApiPaging {
  type: OpenApiPagingType
  /** page：頁碼參數；offset：位移參數；cursor：游標參數 */
  param?: string | null
  sizeParam?: string | null
  pageSize: number
  startAt: number
  /** cursor：下一頁游標在回應裡的位置（例如 /next_cursor） */
  nextPath?: string | null
  maxPages: number
}

export interface OpenApiOperation {
  key: string
  path: string
  label?: string | null
  description?: string | null
  /** 資料在回應裡的位置（例如 /data/items）；留空 = 自動找 */
  dataPath?: string | null
  paging: OpenApiPaging
}

export interface OpenApiSourceSettings {
  specUrl?: string | null
  /** 上傳的規格檔（JSON 文字；YAML 已在瀏覽器轉成 JSON） */
  specText?: string | null
  baseUrl?: string | null
  auth: { type: OpenApiAuthType; in: 'header' | 'query'; name?: string | null; username?: string | null; secret?: string | null }
  maxRows: number
  operations: OpenApiOperation[]
}

export interface OpenApiParam {
  name: string
  in: 'path' | 'query'
  required: boolean
  type: string
  format?: string | null
  default?: unknown
  enum?: string[] | null
  description?: string | null
}

export interface OpenApiEndpoint {
  path: string
  operationId?: string | null
  suggestedKey: string
  summary?: string | null
  description?: string | null
  tag?: string | null
  deprecated: boolean
  parameters: OpenApiParam[]
  fields: CatalogField[]
  itemsPath?: string | null
}

export interface OpenApiSpecInfo {
  title: string
  version?: string | null
  specVersion: string
  baseUrl?: string | null
  endpoints: OpenApiEndpoint[]
  warnings: string[]
}
export type McpTransportKind = 'http' | 'stdio' | 'sse'

export interface SecretPair {
  name: string
  value?: string | null
  secret: boolean
}

export interface DataSourceConnection {
  id: string
  name: string
  /** 內建範例資料來源（唯讀）：只能啟用 / 停用，不能編輯或刪除 */
  readonly builtIn?: boolean
  kind: DataSourceKind
  transport: McpTransportKind
  enabled: boolean
  endpoint?: string
  headers: SecretPair[]
  command?: string
  args: string[]
  env: SecretPair[]
  sampleDataPath?: string
  /** 資料庫直接連線的設定（kind = database） */
  database?: DatabaseSourceSettings | null
  /** REST API（OpenAPI）的設定（kind = openApi） */
  openApi?: OpenApiSourceSettings | null
  timeoutSeconds: number
}

export interface ConnectionTestResult {
  ok: boolean
  toolCount: number
  tools: string[]
  error?: string | null
  elapsedMs: number
}

export interface McpToolInfo {
  name: string
  description?: string
  inputSchema?: Json
}

export interface CatalogField {
  name: string
  type?: string
  description?: string
  role?: 'dimension' | 'measure'
}

export interface CatalogDataset {
  source: string
  key: string
  name: string
  description?: string
  fetchTool: string
  defaultArgs: Record<string, Json>
  inputSchema?: Json
  fields: CatalogField[]
  sampleRows: Row[]
  fetchHint?: string
  error?: string | null
  /** 同一個來源內的分組（例如 Tableau 的「已發佈資料來源」「工作簿檢視」） */
  group?: string | null
  /** 加進報表時建議的資料表名稱（自訂資料集） */
  suggestedName?: string | null
}

export interface SourceCatalog {
  sourceId: string
  sourceName: string
  kind: DataSourceKind
  datasets: CatalogDataset[]
  error?: string | null
  /** 還在背景讀取中，稍後再取一次 */
  loading?: boolean
  /** 目錄讀取時間（ISO） */
  fetchedAt?: string | null
}

export interface ModelFieldRef {
  source: string
  dataset: string
  field: string
}

export type Cardinality = 'manyToOne' | 'oneToOne' | 'oneToMany' | 'manyToMany'

export interface Relationship {
  from: ModelFieldRef
  to: ModelFieldRef
  cardinality: Cardinality
  description?: string
}

export interface DatasetAnnotation {
  source: string
  dataset: string
  description?: string
  sampleArgs?: Record<string, Json> | null
  fieldDescriptions: Record<string, string>
  hidden: boolean
}

export interface SemanticModel {
  relationships: Relationship[]
  datasets: DatasetAnnotation[]
  notes?: string
}

export interface Catalog {
  sources: SourceCatalog[]
  relationships: Relationship[]
  notes?: string
}

// ---------- 設定 ----------

export type LlmProvider = 'none' | 'azureOpenAi' | 'anthropic' | 'azureFoundry' | 'openAi'

export interface AzureFoundrySettings {
  endpoint: string
  protocol: 'openAiV1' | 'anthropicMessages'
  model: string
  authMode: 'apiKey' | 'entraId'
  apiKey?: string | null
  tenantId?: string | null
  clientId?: string | null
  clientSecret?: string | null
  tokenScope?: string | null
  extraModels?: string[]
}

export interface OpenAiSettings {
  apiKey?: string | null
  model: string
  baseUrl: string
  organization?: string | null
  project?: string | null
  extraModels?: string[]
}

export interface LlmSettings {
  provider: LlmProvider
  azureOpenAi: { endpoint: string; apiKey?: string | null; deployment: string; apiVersion: string; extraModels?: string[] }
  anthropic: { apiKey?: string | null; model: string; baseUrl: string; extraModels?: string[] }
  azureFoundry: AzureFoundrySettings
  openAi: OpenAiSettings
  temperature?: number | null
  maxOutputTokens: number
  /** 報表設計規範（Markdown）；空白 = 內建規範 */
  designGuide?: string | null
  /** 一般使用者用的模型（例如 anthropic:claude-sonnet-5-5）；空白 = 使用中的供應商的主要模型 */
  defaultModel?: string | null
  /** 報表管理員在 Copilot 可以切換的模型 */
  reportAdminModels?: string[]
}

/** Copilot 可以選的一個模型 */
export interface LlmModelChoice { id: string; label: string; provider: LlmProvider; model: string }
export interface LlmModelList {
  /** 可以在 Copilot 切換（報表管理員、系統管理員，而且有兩個以上可選） */
  canPick: boolean
  defaultModel?: string | null
  /** 這次會用的模型 */
  current?: string | null
  models: LlmModelChoice[]
}

export interface GeneralSettings {
  dataCacheSeconds: number
  maxRowsPerVisual: number
  maxRowsPerDataset: number
  maxAgentSteps: number
  /** 開放登入：新帳號第一次登入自動建立成一般員工 */
  openLogin: boolean
  /** Demo 模式：登入頁顯示預設管理員帳號、不強制修改初始密碼 */
  demoMode: boolean
  /** 自訂資料集：單一檔案上限（MB） */
  uploadMaxFileMb: number
  /** 自訂資料集：每人上傳空間（MB），管理員不受限 */
  uploadQuotaMbPerUser: number
  allowPersonalDatabases: boolean
}

export interface AppSettings {
  llm: LlmSettings
  sources: DataSourceConnection[]
  general: GeneralSettings
  entraId: EntraIdSettings
  login: LoginSettings
  companySso: CompanySsoSettings
  embed: EmbedSettings
  branding?: BrandingSettings
  snapshot?: SnapshotSettings
}

/** 「設定 → 品牌」：網站名稱與圖示 */
export interface BrandingSettings {
  name: string
  /** 內建圖示代號，或 'custom'（上傳的 logo） */
  icon: string
  /** 上傳的 logo（data URL）；送出時留空代表沿用原本的圖 */
  customLogo?: string | null
  logoVersion?: string | null
}

/** 「設定 → 快照」：快照畫面的浮水印 */
export interface SnapshotSettings {
  /** 浮水印文字：{site} {time} {user} {report}；空字串 = 不加浮水印；null = 預設 */
  watermark?: string | null
  /** 浮水印字的大小（px，10–40）；null = 預設 15 */
  watermarkSize?: number | null
}

/** 「設定 → 嵌入」：其他系統用 iframe 嵌入報表 */
export interface EmbedSettings {
  /** 嵌入連線閒置多久失效（分鐘） */
  idleMinutes: number
  /** 嵌入連線最長時間（小時），0 = 不限制 */
  maxHours: number
  /** 使用者瀏覽器看到的 FusionBI 網址（選填） */
  publicBaseUrl: string
  apps: EmbedApp[]
}

export interface EmbedApp {
  id: string
  name: string
  enabled: boolean
  /** 金鑰開頭（金鑰本身只在產生時顯示一次） */
  keyPrefix: string
  /** 可以來換 token 的位址（IP、IP 範圍、主機名稱）；空 = 不限制 */
  allowedCallers: string[]
  /** 換到 token 後多久內要打開 iframe（秒） */
  tokenSeconds: number
  /** 進階：允許用 iframe 嵌入的網站，例如 https://erp.company.com；空 = 不限制 */
  allowedOrigins: string[]
  createdAt: string
}

/** 一般員工的登入方式（系統管理員一律用帳號密碼登入） */
export type LoginMethod = 'local' | 'entraId' | 'companySso'

export interface LoginSettings {
  method: LoginMethod
  /** 使用單一登入時，一般員工仍可用帳號密碼登入 */
  allowMemberPassword: boolean
  /** 打開登入頁就直接轉到單一登入（管理員用 /admin-login） */
  autoRedirect: boolean
}

export type SsoTokenSource = 'cookie' | 'query'

/** 公司內部登入（自訂 token 驗證） */
export interface CompanySsoSettings {
  loginUrl: string
  returnUrlParameter: string
  callbackUrl: string
  tokenSource: SsoTokenSource
  tokenName: string
  validateUrl: string
  validateMethod: 'get' | 'post'
  validateHeaders: SecretPair[]
  validateBody: string
  bodyFormat: 'json' | 'form'
  successField: string
  successValue: string
  messageField: string
  userIdField: string
  displayNameField: string
  emailField: string
  autoCreateUsers: boolean
  buttonText: string
  logoutUrl: string
  timeoutSeconds: number
  /** 允許 http:// 網址（公司內網）；預設關閉 */
  allowHttp: boolean
}

export interface CompanySsoProbe {
  ok: boolean
  message: string
  statusCode?: number | null
  contentType?: string | null
  body?: string | null
  bodyTruncated: boolean
  identity?: { userId: string; displayName: string; email?: string | null } | null
  /** 回應中所有有值的欄位（路徑與值） */
  values: { path: string; value: string }[]
  elapsedMs: number
}

/** 「檢查這個瀏覽器的 cookie」的結果（只有名稱，不含值） */
export interface CompanySsoCookieCheck {
  host: string
  tokenName: string
  found: boolean
  tokenLength: number
  cookieNames: string[]
  /** 驗證 API 設定還不完整，沒有呼叫 */
  apiProblem?: string | null
  result?: CompanySsoProbe | null
}

/** 「實際登入測試」的結果 */
export interface CompanySsoProbeResult {
  result: CompanySsoProbe
  tokenSource: string
  tokenName: string
  tokenFound: boolean
  cookieNames: string[]
  parameterNames: string[]
}

/** Microsoft Entra ID（Azure AD）單一登入設定 */
/** spa：瀏覽器換身分（Azure 登記為「單一頁面應用程式」，免用戶端密碼）；web：後端換身分（需要用戶端密碼） */
export type EntraLoginMode = 'spa' | 'web'

export interface EntraIdSettings {
  enabled: boolean
  mode: EntraLoginMode
  tenantId: string
  clientId: string
  /** 遮罩後為 ••••••••；送回遮罩代表沿用原值 */
  clientSecret?: string | null
  buttonText: string
  autoCreateUsers: boolean
  allowedDomains: string
  redirectUri: string
  authority: string
}

export interface SystemStatus {
  version?: string
  llm: { configured: boolean; provider: LlmProvider; model?: string }
  sources: { id: string; name: string; kind: DataSourceKind; enabled: boolean; builtIn?: boolean }[]
}

// ---------- AI ----------

/** 資料點（圖表或表格上按右鍵的那一點） */
export interface PointEvent { category?: Scalar; series?: string; value?: unknown; x: number; y: number }

/** Copilot 的聚焦內容 */
export interface AskFocus {
  pageName?: string
  visuals?: { id: string; title?: string; type: string; sql: string; x?: string; y?: string[]; columns?: string[]; rows?: unknown[]; totalRows?: number }[]
  point?: { visualId?: string; category?: Scalar; series?: string; value?: unknown }
  selectedText?: string
  filters?: string[]
}

export interface ChatTurn {
  role: 'user' | 'assistant'
  content: string
}

export interface AgentStep {
  tool: string
  summary: string
  isError: boolean
  elapsedMs: number
}

export interface AskVisual {
  widget: WidgetSpec
  datasets: DatasetSpec[]
  result: VisualResult
}

export interface AskResponse {
  answer: string
  visual?: AskVisual | null
  steps: AgentStep[]
  model: string
  inputTokens: number
  outputTokens: number
  /** Agent 模式：AI 判斷要修改報表時的完整需求，前端接著呼叫 generateReport */
  editInstruction?: string | null
}

export interface GenerateReportResult {
  spec: ReportSpec
  warnings: string[]
  attempts: number
  model: string
  /** 是否經過美化檢查 */
  polished?: boolean
}

// ---------- 發佈 / 快照 ----------

export interface ReportSnapshot {
  spec: ReportSpec
  publishedAt: string
  pages: Record<string, RunResult>
  /** 到期時間；過期後不能再看。null = 不過期 */
  expiresAt?: string | null
}

export interface SnapshotStatus { exists: boolean; publishedAt?: string; expiresAt?: string | null; expired?: boolean }

/** LLM 金鑰來源：settings = 設定頁、env = 環境變數 / .env、missing = ${VAR} 但變數不存在、none = 未設定 */
export interface KeyStatus { source: 'settings' | 'env' | 'missing' | 'none'; envVar?: string; hint?: string; length: number }

// ---------- 帳號 ----------

/** admin：管理資料來源連線、AI 模型與使用者；toolAdmin：工具管理員，管理角色與角色能用的工具；member：一般員工，只能用自己角色開放的工具 */
export type UserRole = 'admin' | 'member' | 'toolAdmin' | 'reportAdmin'

// ---------- 角色與工具權限（RBAC） ----------

/** tool 省略 = 整個資料來源（之後新增的工具也會開放） */
export interface ToolGrant { source: string; tool?: string | null }
export interface AccessRole { id: string; name: string; description?: string | null; members: string[]; tools: ToolGrant[] }
export interface AccessTool { tool: string; datasets: string[] }
export interface AccessSource { id: string; name: string; kind: string; builtIn: boolean; loading: boolean; error?: string | null; tools: AccessTool[] }
export interface AccessUser { id: string; displayName: string; username: string; role: UserRole; disabled: boolean; email?: string | null; externalProvider?: string | null; createdAt?: string | null; lastLoginAt?: string | null }
export interface AccessOverview { roles: AccessRole[]; sources: AccessSource[]; users: AccessUser[] }

export interface AccessImportRow { role: string; username: string; displayName?: string | null }
export interface AccessImportPerson { username: string; displayName: string }
export interface AccessImportRolePlan { name: string; isNew: boolean; description?: string | null; add: AccessImportPerson[]; keep: number; newAccounts: AccessImportPerson[] }
export interface AccessImportPreview { rows: AccessImportRow[]; roles: AccessImportRolePlan[]; newAccounts: AccessImportPerson[]; warnings: string[]; conflicts?: string[] | null }
export interface AccessImportResult { access: { roles: AccessRole[] }; created: { username: string; displayName: string; password: string }[]; skipped: string[] }

export interface UserInfo {
  id: string
  username: string
  displayName: string
  role: UserRole
  disabled: boolean
  createdAt: string
  lastLoginAt?: string | null
  /** 預設帳號或管理員給的密碼：登入後必須先修改 */
  mustChangePassword?: boolean
  /** 外部登入來源，例如 'entra' */
  externalProvider?: string | null
  /** 有本機密碼（只用單一登入的帳號沒有，不需要也不能改密碼） */
  hasPassword?: boolean
  email?: string | null
}

export type DatabaseProvider = 'sqlite' | 'sqlServer'

/** 切換資料庫前：目前的資料庫裡有哪些資料會被搬過去 */
export interface DatabaseSummary {
  total: number
  reports: number
  snapshots: number
  uploads: number
  users: number
  keys: number
  /** 自訂資料集的資料檔（放在資料夾 uploads/，不會搬進資料庫） */
  uploadFiles: number
  uploadBytes: number
  uploadDirectory: string
}

export interface DatabaseStatus {
  provider: DatabaseProvider
  source: 'environment' | 'file' | 'appsettings' | 'default'
  connection: string
  /** SQL Server 的 schema（SQLite 為 null） */
  schema?: string | null
  configured: { provider: DatabaseProvider; source: string; connection: string; schema?: string | null }
  defaultSchema: string
  restartRequired: boolean
  lockedByEnvironment: boolean
  dataDirectory: string
}

/** 報表主題：顏色一律 #RRGGBB */
export interface ReportTheme {
  palette?: string[] | null
  background?: string | null
  card?: string | null
  text?: string | null
  accent?: string | null
  radius?: number | null
  /** 整體風格：modern（預設）或 classic */
  look?: 'modern' | 'classic' | null
}

/** 文字區塊的樣式 */
export interface TextStyle {
  size?: number
  bold?: boolean
  italic?: boolean
  align?: 'left' | 'center' | 'right'
  vAlign?: 'top' | 'middle' | 'bottom'
  color?: string
  /** 沒填 = 透明；card = 卡片底色；accent = 主題強調色；或 #RRGGBB */
  background?: string
}

// ── 自訂資料集（上傳的 CSV / Excel） ──
export type UploadVisibility = 'private' | 'shared' | 'everyone'
export type UploadColumnType = 'string' | 'number' | 'date' | 'boolean'
export interface UploadedDataset {
  id: string
  name: string
  tableName: string
  description?: string | null
  ownerId: string
  ownerName: string
  visibility: UploadVisibility
  sharedWith: string[]
  columns: { name: string; type: UploadColumnType }[]
  rowCount: number
  sourceBytes: number
  fileName: string
  sheet?: string | null
  /** 個人資料庫連線（即時查詢）；null = 上傳的檔案。不是擁有者時主機、帳號、查詢是空的 */
  database?: PersonalDatabase | null
  /** 從政府資料開放平臺下載的公開資料集 */
  openData?: OpenDataInfo | null
  createdAt: string
  updatedAt: string
  updatedBy?: string | null
}
export interface OpenDataInfo { key: string; datasetId: string; provider?: string | null; sourceUrl: string; license?: string | null; modifiedDate?: string | null; files: string[]; downloadedAt: string }
export interface OpenDataSourceInfo {
  key: string; name: string; provider: string; description: string; category: string; pageUrl: string; license: string
  datasetId?: string | null; rowCount?: number | null; modifiedDate?: string | null; downloadedAt?: string | null
}
export interface OpenDataResult { key: string; name: string; ok: boolean; datasetId?: string | null; rowCount: number; created: boolean; error?: string | null }
export interface PersonalDatabase {
  engine: DatabaseEngine
  host: string
  port?: number | null
  database?: string | null
  user: string
  options?: string | null
  table?: string | null
  sql?: string | null
  hasPassword: boolean
}
/** 個人資料庫連線的輸入：password 留空 = 沿用（編輯中的資料集，或 from 指定的自己另一個資料集） */
export interface PersonalDbInput {
  engine: DatabaseEngine
  host: string
  port?: number | null
  database?: string | null
  user: string
  password?: string | null
  options?: string | null
  table?: string | null
  sql?: string | null
  from?: string | null
}
export interface PersonalDbConnectionChoice { datasetId: string; datasetName: string; engine: DatabaseEngine; host: string; port?: number | null; database?: string | null; user: string; options?: string | null }
export interface UploadInfo { dataset: UploadedDataset; canEdit: boolean; isOwner: boolean }
export interface UploadQuota { usedBytes: number; quotaBytes: number; maxFileBytes: number }
export interface InferredColumn { source: string; name: string; type: UploadColumnType; blank: number; invalid: number }
export interface UploadPreview {
  token: string
  fileName: string
  bytes: number
  sheets: string[]
  sheet?: string | null
  encoding?: string | null
  delimiter?: string | null
  headerRow: number
  columns: InferredColumn[]
  rows: Row[]
  totalRows: number
  warnings: string[]
  rawTop: (string | null)[][]
}
export interface ColumnChoice { source: string; name?: string; type?: UploadColumnType; include: boolean }
export interface UploadCommit {
  token: string
  mode: 'new' | 'replace' | 'append'
  targetId?: string
  name?: string
  tableName?: string
  description?: string
  sheet?: string | null
  headerRow: number
  encoding?: string | null
  columns?: ColumnChoice[]
  visibility?: UploadVisibility
  sharedWith?: string[]
}
export interface ShareTarget { id: string; displayName: string; username: string }
