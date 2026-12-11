// 與後端 FusionBI.Domain / Application 的 DTO 對應（camelCase、enum 為 camelCase 字串）

export type Scalar = string | number | boolean | null
export type Row = Record<string, Scalar>
export type Json = Scalar | Json[] | { [k: string]: Json }

export type ParameterType = 'string' | 'number' | 'date'
export type WidgetType = 'kpi' | 'table' | 'bar' | 'hbar' | 'stacked' | 'line' | 'area' | 'pie' | 'donut' | 'scatter' | 'slicer'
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
}

export interface ReportSummary {
  id: string
  title: string
  description?: string
  pageCount: number
  visualCount: number
  updatedAt: string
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

export type DataSourceKind = 'googleToolbox' | 'tableau' | 'genericMcp' | 'mock'
export type McpTransportKind = 'http' | 'stdio'

export interface SecretPair {
  name: string
  value?: string | null
  secret: boolean
}

export interface DataSourceConnection {
  id: string
  name: string
  kind: DataSourceKind
  transport: McpTransportKind
  enabled: boolean
  endpoint?: string
  headers: SecretPair[]
  command?: string
  args: string[]
  env: SecretPair[]
  sampleDataPath?: string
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
}

export interface SourceCatalog {
  sourceId: string
  sourceName: string
  kind: DataSourceKind
  datasets: CatalogDataset[]
  error?: string | null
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

export type LlmProvider = 'none' | 'azureOpenAi' | 'anthropic'

export interface LlmSettings {
  provider: LlmProvider
  azureOpenAi: { endpoint: string; apiKey?: string | null; deployment: string; apiVersion: string }
  anthropic: { apiKey?: string | null; model: string; baseUrl: string }
  temperature?: number | null
  maxOutputTokens: number
}

export interface GeneralSettings {
  dataCacheSeconds: number
  maxRowsPerVisual: number
  maxRowsPerDataset: number
  maxAgentSteps: number
}

export interface AppSettings {
  llm: LlmSettings
  sources: DataSourceConnection[]
  general: GeneralSettings
}

export interface SystemStatus {
  version?: string
  llm: { configured: boolean; provider: LlmProvider; model?: string }
  sources: { id: string; name: string; kind: DataSourceKind; enabled: boolean }[]
}

// ---------- AI ----------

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
}

export interface GenerateReportResult {
  spec: ReportSpec
  warnings: string[]
  attempts: number
  model: string
}

// ---------- 發佈 / 快照 ----------

export interface ReportSnapshot {
  spec: ReportSpec
  publishedAt: string
  pages: Record<string, RunResult>
}
