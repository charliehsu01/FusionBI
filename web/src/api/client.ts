import { tr, locale } from '@/i18n'
import { withBase } from '@/utils/base'
import type {
  DatabaseObject, DatabasePreview, DatabaseQuery,
  GenerationStep,
  RefinedBrief,
  ReportLayout,
  DataShape,
  VisualComponentDef, Row, ColumnInfo, UploadInfo, PersonalDbInput, PersonalDbConnectionChoice, OpenDataSourceInfo, OpenDataResult, UploadQuota, UploadPreview, UploadCommit, UploadedDataset, UploadVisibility, ShareTarget,
  AppSettings, AskResponse, EntraIdSettings, EntraLoginMode, LoginMethod, LoginSettings, SampleReportInfo, CompanySsoSettings, CompanySsoProbe, CompanySsoProbeResult, CompanySsoCookieCheck, EmbedApp, EmbedSettings, KeyStatus, DerivedTable, Catalog, ChatTurn, ConnectionTestResult, DataSourceConnection, DatasetSpec,
  FilterSpec, GeneralSettings, GenerateReportResult, Json, LlmSettings, McpToolInfo, QueryResponse,
  ReportSnapshot, ReportSpec, ReportSummary, RunResult, Scalar, SemanticModel, SystemStatus, UserInfo, UserRole, AskFocus, DatabaseProvider, DatabaseStatus, DatabaseSummary, LlmModelList, ReportTheme, BrandingSettings, SnapshotSettings, OpenApiOperation, OpenApiSpecInfo, ReportPermission, ReportShare, ReportSharing, SnapshotStatus, AccessOverview, AccessRole, AccessImportPreview, AccessImportResult, AccessImportRow } from './types'

/** 後端回傳的 RFC 7807 ProblemDetails。 */
export class ApiError extends Error {
  readonly status: number
  readonly errors: string[]

  constructor(status: number, message: string, errors: string[] = []) {
    super(message)
    this.status = status
    this.errors = errors
  }
}

/**
 * Copilot 選的模型（報表管理員、系統管理員可以切換）：記在這台瀏覽器，送給後端的 AI 請求都帶上。
 * 後端會再檢查這個人能不能用；不能用就改用預設模型。
 */
const MODEL_KEY = 'fb.copilotModel'
export function pickedModel(): string {
  try { return localStorage.getItem(MODEL_KEY) ?? '' } catch { return '' }
}
export function setPickedModel(id: string | null) {
  try { if (id) localStorage.setItem(MODEL_KEY, id); else localStorage.removeItem(MODEL_KEY) } catch { /* 無痕模式：不記住 */ }
}
/** 轉移報表用的模型（系統管理員選）：和 Copilot 分開記，轉換公式可以用比較好的模型 */
const MIGRATION_MODEL_KEY = 'fb.migrationModel'
export function migrationModel(): string {
  try { return localStorage.getItem(MIGRATION_MODEL_KEY) ?? '' } catch { return '' }
}
export function setMigrationModel(id: string | null) {
  try { if (id) localStorage.setItem(MIGRATION_MODEL_KEY, id); else localStorage.removeItem(MIGRATION_MODEL_KEY) } catch { /* 無痕模式：不記住 */ }
}
function aiHeaders(url: string): Record<string, string> {
  if (/^\/api\/migrations\/[^/]+\/(calcs\/ai|dashboards\/\d+\/layout\/ai)$/.test(url)) {
    const mm = migrationModel()
    return mm ? { 'X-FusionBI-Model': mm } : {}
  }
  const m = url.startsWith('/api/ai/') || url.includes('/snapshot/ask') ? pickedModel() : ''
  return m ? { 'X-FusionBI-Model': m } : {}
}

async function request<T>(method: string, url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const form = body instanceof FormData
  const res = await fetch(withBase(url), {
    method,
    signal,
    // 上傳檔案用表單；自訂標頭讓後端確認是 App 自己送的（跨站表單帶不了）
    // X-FusionBI-Lang：後端依這個語系翻譯錯誤訊息、AI 也用這個語言回答
    headers: { ...(body === undefined ? { 'X-FusionBI-Lang': locale } : form ? { 'X-FusionBI-Upload': '1', 'X-FusionBI-Lang': locale } : { 'Content-Type': 'application/json', 'X-FusionBI-Lang': locale }), ...aiHeaders(url) },
    body: body === undefined ? undefined : form ? body : JSON.stringify(body),
  })
  if (res.status === 204) return undefined as T
  const text = await res.text()
  let data: any
  try {
    data = text ? JSON.parse(text) : undefined
  } catch {
    data = { detail: text }
  }
  if (!res.ok) {
    // 登入過期或帳號被停用：通知 App 回到登入頁（登入相關 API 自己處理）
    // 嵌入畫面（/api/embed）和登入是分開的：連線過期由嵌入畫面自己顯示，不轉到登入頁
    if (res.status === 401 && !url.startsWith('/api/auth/') && !url.startsWith('/api/embed/')) window.dispatchEvent(new Event('fusionbi:unauthorized'))
    // 有說明的 403（例如要先改密碼、只能檢視、示範報表）直接顯示；沒有說明的是權限政策擋下來的
    if (res.status === 403) throw new ApiError(403, data?.detail ? data.detail : tr('這個功能只有系統管理員可以使用，請聯絡管理員。'))
    const errors: string[] = data?.errors ?? []
    throw new ApiError(res.status, data?.detail ?? data?.title ?? `HTTP ${res.status}`, errors)
  }
  return data as T
}

/**
 * 讀 Server-Sent Events 串流（POST）：每個事件呼叫 onEvent；遇到 error 事件就丟出錯誤，回傳 result 事件的資料。
 * 伺服器不支援串流（回一般 JSON）時直接回傳那份 JSON。
 */
async function postStream<T>(url: string, body: unknown, onEvent: (event: string, data: any) => void, signal?: AbortSignal): Promise<T> {
  const res = await fetch(withBase(url), {
    method: 'POST',
    signal,
    headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream', 'X-FusionBI-Lang': locale, ...aiHeaders(url) },
    body: JSON.stringify(body),
  })
  if (!res.ok || !res.body || !(res.headers.get('content-type') ?? '').includes('text/event-stream')) {
    const text = await res.text()
    let data: any
    try { data = text ? JSON.parse(text) : undefined } catch { data = { detail: text } }
    if (res.ok) return data as T
    if (res.status === 401) window.dispatchEvent(new Event('fusionbi:unauthorized'))
    throw new ApiError(res.status, data?.detail ?? data?.title ?? `HTTP ${res.status}`, data?.errors ?? [])
  }
  const reader = res.body.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  let result: T | undefined
  for (;;) {
    const { value, done } = await reader.read()
    if (value) buffer += decoder.decode(value, { stream: true })
    // 事件以空行分隔
    let cut: number
    while ((cut = buffer.indexOf('\n\n')) >= 0) {
      const chunk = buffer.slice(0, cut)
      buffer = buffer.slice(cut + 2)
      let event = 'message'
      const lines: string[] = []
      for (const line of chunk.split('\n')) {
        if (line.startsWith('event:')) event = line.slice(6).trim()
        else if (line.startsWith('data:')) lines.push(line.slice(5).trimStart())
      }
      if (!lines.length) continue
      const data = JSON.parse(lines.join('\n'))
      if (event === 'error') throw new ApiError(502, data?.detail ?? data?.title ?? tr('產生失敗'))
      if (event === 'result') result = data as T
      else onEvent(event, data)
    }
    if (done) break
  }
  if (result === undefined) throw new ApiError(502, tr('連線中斷，沒有收到結果。請再試一次。'))
  return result
}

const get = <T>(url: string) => request<T>('GET', url)
const post = <T>(url: string, body?: unknown, signal?: AbortSignal) => request<T>('POST', url, body, signal)
const put = <T>(url: string, body: unknown) => request<T>('PUT', url, body)
const del = (url: string) => request<void>('DELETE', url)
const patch = <T>(url: string, body: unknown) => request<T>('PATCH', url, body)
const enc = encodeURIComponent

export interface RunPayload {
  parameters?: Record<string, Scalar>
  filters?: FilterSpec[]
  pageId?: string
  refresh?: boolean
}

export const api = {
  me: () => get<{ branding?: import('@/utils/brand').Branding; snapshot?: { watermark?: string; watermarkSize?: number }; needsSetup: boolean; openLogin?: boolean; demoMode?: boolean; demoAccount?: { username: string; password: string } | null; entra?: { enabled: boolean; buttonText: string; mode?: EntraLoginMode }; companySso?: { enabled: boolean; buttonText: string }; login?: { method: LoginMethod; allowMemberPassword: boolean; autoRedirect: boolean }; user?: UserInfo | null }>('/api/auth/me'),
  login: (username: string, password: string) => post<UserInfo>('/api/auth/login', { username, password }),
  setup: (username: string, displayName: string, password: string) => post<UserInfo>('/api/auth/setup', { username, displayName, password }),
  /** redirect：用公司帳號登入時，要再轉到公司登出頁 */
  logout: () => post<{ redirect?: string | null } | undefined>('/api/auth/logout'),
  entraSpaStart: () => post<{ authorizationEndpoint: string; tokenEndpoint: string; clientId: string; redirectUri: string; state: string; nonce: string }>('/api/auth/entra/spa/start'),
  entraSpaComplete: (idToken: string, state: string) => post<UserInfo>('/api/auth/entra/spa/complete', { idToken, state }),
  changePassword: (currentPassword: string, newPassword: string) => post<void>('/api/auth/password', { currentPassword, newPassword }),
  users: () => get<UserInfo[]>('/api/users/'),
  access: (refresh = false) => get<AccessOverview>(`/api/access/${refresh ? '?refresh=true' : ''}`),
  saveAccess: (roles: AccessRole[]) => put<{ roles: AccessRole[] }>('/api/access/', { roles }),
  accessImportPreview: (file: File) => {
    const f = new FormData()
    f.append('file', file)
    return post<AccessImportPreview>('/api/access/import/preview', f)
  },
  accessImportApply: (rows: AccessImportRow[], createAccounts: boolean) =>
    post<AccessImportResult>('/api/access/import/apply', { rows, createAccounts }),
  accessImportTemplateUrl: () => withBase('api/access/import/template'),
  createUser: (u: { username: string; displayName: string; password: string; role: UserRole }) => post<UserInfo>('/api/users/', u),
  updateUser: (id: string, u: { displayName?: string; role?: UserRole; disabled?: boolean; newPassword?: string }) => put<UserInfo>(`/api/users/${enc(id)}`, u),
  deleteUser: (id: string) => del(`/api/users/${enc(id)}`),

  status: () => get<SystemStatus>('/api/status'),

  // 設定
  settings: () => get<AppSettings>('/api/settings/'),
  saveLlm: (s: LlmSettings) => put<LlmSettings>('/api/settings/llm', s),
  llmKeyStatus: () => get<{ anthropic: KeyStatus; azureOpenAi: KeyStatus; azureFoundry: KeyStatus; openAi?: KeyStatus }>('/api/settings/llm/key-status'),
  testLlm: (s: LlmSettings) => post<{ ok: boolean; model?: string; reply?: string; error?: string; toolWarning?: string | null; elapsedMs: number }>('/api/settings/llm/test', s),
  saveGeneral: (s: GeneralSettings) => put<GeneralSettings>('/api/settings/general', s),
  saveEntra: (s: EntraIdSettings) => put<EntraIdSettings>('/api/settings/entra', s),
  databaseStatus: () => get<DatabaseStatus>('/api/settings/database'),
  testDatabase: (body: { provider: DatabaseProvider; connectionString: string; schema?: string }) =>
    post<{ ok: boolean; message: string; existing?: number | null }>('/api/settings/database/test', body),
  saveDatabase: (body: { provider: DatabaseProvider; connectionString: string; copyData: boolean; schema?: string }) =>
    put<{ ok: boolean; message: string; copied?: number; verified?: boolean; restartRequired?: boolean }>('/api/settings/database', body),
  databaseSummary: () => get<DatabaseSummary>('/api/settings/database/summary'),
  /** Copilot 的模型：這個人可以選哪些 */
  aiModels: () => get<LlmModelList>('/api/ai/models'),
  /** 資料庫轉移：把目前的資料複製到目標並逐筆檢查，不切換 */
  migrateDatabase: (body: { provider: DatabaseProvider; connectionString: string; schema?: string }) =>
    post<{ ok: boolean; message?: string; copied?: number; existing?: number | null; migratedAt?: string }>('/api/settings/database/migrate', body),
  saveLogin: (s: LoginSettings) => put<LoginSettings>('/api/settings/login', s),
  saveCompanySso: (s: CompanySsoSettings) => put<CompanySsoSettings>('/api/settings/company-sso', s),
  testCompanySso: (settings: CompanySsoSettings, token: string) =>
    post<{ ok: boolean; message: string; callbackUrl: string; result?: CompanySsoProbe | null }>('/api/settings/company-sso/test', { settings, token }),
  checkCompanySsoCookie: (settings: CompanySsoSettings) => post<CompanySsoCookieCheck>('/api/settings/company-sso/check-cookie', settings),
  companySsoProbe: (id: string) => get<CompanySsoProbeResult>(`/api/settings/company-sso/probe/${enc(id)}`),
  testEntra: (s: EntraIdSettings) => post<{ ok: boolean; message: string; redirectUri: string }>('/api/settings/entra/test', s),

  // 資料來源
  createSource: (c: DataSourceConnection) => post<DataSourceConnection>('/api/sources/', c),
  updateSource: (c: DataSourceConnection) => put<DataSourceConnection>(`/api/sources/${enc(c.id)}`, c),
  deleteSource: (id: string) => del(`/api/sources/${enc(id)}`),
  testSource: (c: DataSourceConnection) => post<ConnectionTestResult>('/api/sources/test', c),
  /** 資料庫直接連線：列出資料表 / 檢視表（管理員） */
  dbObjects: (c: DataSourceConnection) => post<DatabaseObject[]>('/api/sources/db-objects', c),
  /** 資料庫直接連線：預覽資料表或還沒存檔的查詢（前 50 列） */
  dbPreview: (source: DataSourceConnection, target: { table?: string; query?: DatabaseQuery }, args?: Record<string, string>) =>
    post<DatabasePreview>('/api/sources/db-preview', { source, ...target, args }),
  openApiInspect: (c: DataSourceConnection) => post<OpenApiSpecInfo>('/api/sources/openapi-inspect', c),
  openApiPreview: (source: DataSourceConnection, operation: OpenApiOperation, args?: Record<string, string>) =>
    post<DatabasePreview>('/api/sources/openapi-preview', { source, operation, args }),
  sourceTools: (id: string) => get<McpToolInfo[]>(`/api/sources/${enc(id)}/tools`),
  preview: (source: string, tool: string, args: Record<string, Json>, sql?: string, dataPath?: string | null) =>
    post<QueryResponse>('/api/sources/preview', { source, tool, args, sql, dataPath: dataPath || null }),
  explore: (source: string, tool: string, args: Record<string, Json>) =>
    post<DataShape>('/api/sources/explore', { source, tool, args }),

  // 目錄與模型
  catalog: (refresh = false) => get<Catalog>(`/api/catalog?refresh=${refresh}`),
  model: () => get<SemanticModel>('/api/model'),
  saveModel: (m: SemanticModel) => put<SemanticModel>('/api/model', m),

  // 報表
  reports: () => get<ReportSummary[]>('/api/reports/'),
  visualComponents: () => get<VisualComponentDef[]>('/api/visuals'),

  // ── 自訂資料集（上傳的 CSV / Excel） ──
  uploads: () => get<{ items: UploadInfo[]; quota: UploadQuota; allowDatabase: boolean }>('/api/uploads/'),
  // 政府開放資料與離線包（系統管理員）
  openDataSources: () => get<OpenDataSourceInfo[]>('/api/uploads/opendata/sources'),
  openDataDownload: (keys: string[]) => post<OpenDataResult[]>('/api/uploads/opendata/download', { keys }),
  /** 一鍵清除公開資料集（openDataOnly = 只清除下載的公開資料） */
  clearPublicDatasets: (openDataOnly: boolean) => post<{ deleted: number }>('/api/uploads/opendata/clear', { openDataOnly }),
  /** 下載失敗時：要用瀏覽器下載哪些檔案、上傳下載好的檔案 */
  openDataLinks: (key: string) => get<{ label: string; url: string }[]>(`/api/uploads/opendata/${enc(key)}/links`),
  openDataUploadFiles: (key: string, files: File[]) => {
    const f = new FormData()
    for (const file of files) f.append('files', file)
    return post<OpenDataResult>(`/api/uploads/opendata/${enc(key)}/files`, f)
  },
  offlinePackImport: (file: File) => {
    const f = new FormData()
    f.append('file', file)
    return post<OpenDataResult[]>('/api/uploads/opendata/import', f)
  },
  /** 匯出離線包：回傳 zip 檔與建議的檔名 */
  offlinePackExport: async (ids: string[]) => {
    const res = await fetch(withBase('/api/uploads/opendata/export'), {
      method: 'POST', headers: { 'Content-Type': 'application/json', 'X-FusionBI-Lang': locale }, body: JSON.stringify({ ids }),
    })
    if (!res.ok) {
      let detail = `HTTP ${res.status}`
      try { const d = await res.json(); detail = d.detail ?? d.title ?? detail } catch { /* 不是 JSON */ }
      throw new ApiError(res.status, detail)
    }
    const name = /filename\*?=(?:UTF-8'')?"?([^";]+)/i.exec(res.headers.get('Content-Disposition') ?? '')?.[1]
    return { blob: await res.blob(), fileName: name ? decodeURIComponent(name) : 'fusionbi-public-data.zip' }
  },
  // 個人資料庫連線
  dbConnections: () => get<PersonalDbConnectionChoice[]>('/api/uploads/database/connections'),
  dbDatasetObjects: (connection: PersonalDbInput, datasetId?: string) => post<DatabaseObject[]>('/api/uploads/database/objects', { connection, datasetId }),
  dbDatasetPreview: (connection: PersonalDbInput, datasetId?: string) => post<DatabasePreview>('/api/uploads/database/preview', { connection, datasetId }),
  dbDatasetCreate: (body: { connection: PersonalDbInput; name: string; tableName?: string; description?: string; visibility: UploadVisibility; sharedWith: string[] }) =>
    post<UploadedDataset>('/api/uploads/database', body),
  dbDatasetUpdate: (id: string, connection: PersonalDbInput) => put<UploadedDataset>(`/api/uploads/${enc(id)}/database`, connection),
  uploadShareTargets: () => get<ShareTarget[]>('/api/uploads/share-targets'),
  uploadPreview: (file: File, options: { sheet?: string; headerRow?: number; encoding?: string } = {}) => {
    const f = new FormData()
    f.append('file', file)
    if (options.sheet) f.append('sheet', options.sheet)
    if (options.headerRow) f.append('headerRow', String(options.headerRow))
    if (options.encoding) f.append('encoding', options.encoding)
    return post<UploadPreview>('/api/uploads/preview', f)
  },
  uploadRepreview: (token: string, options: { sheet?: string | null; headerRow?: number; encoding?: string | null }) =>
    post<UploadPreview>(`/api/uploads/preview/${enc(token)}`, options),
  uploadCommit: (body: UploadCommit) => post<UploadedDataset>('/api/uploads/', body),
  uploadUpdate: (id: string, body: { name?: string; tableName?: string; description?: string; visibility?: UploadVisibility; sharedWith?: string[] }) =>
    patch<UploadedDataset>(`/api/uploads/${enc(id)}`, body),
  uploadDelete: (id: string) => del(`/api/uploads/${enc(id)}`),
  report: (id: string) => get<ReportSpec>(`/api/reports/${enc(id)}`),
  restorePlatformOverview: () => post<{ id: string }>('/api/platform/overview'),
  saveReport: (spec: ReportSpec, force = false) => put<ReportSpec>(`/api/reports/${enc(spec.id)}${force ? '?force=true' : ''}`, spec),
  deleteReport: (id: string) => del(`/api/reports/${enc(id)}`),
  /** 分享：只有擁有者與系統管理員可以修改 */
  saveReportSharing: (id: string, b: { everyone: ReportPermission; users: ReportShare[] }) =>
    put<{ access: ReportSharing; owner: string }>(`/api/reports/${enc(id)}/sharing`, b),
  /** 複製報表：伺服器挑不重複的識別碼；spec 選填（複製畫面上含未儲存修改的內容） */
  sampleReports: () => get<SampleReportInfo[]>('/api/samples/reports'),
  restoreSample: (id: string) => post<void>(`/api/samples/reports/${enc(id)}/restore`),
  duplicateReport: (id: string, body: { title?: string; spec?: ReportSpec }) => post<ReportSpec>(`/api/reports/${enc(id)}/duplicate`, body),
  // ── 嵌入：其他系統用 iframe 嵌入報表 ──
  saveEmbed: (s: Omit<EmbedSettings, 'apps'>) => put<EmbedSettings>('/api/settings/embed', s),
  saveBranding: (b: BrandingSettings) => put<BrandingSettings>('/api/settings/branding', b),
  saveSnapshotSettings: (s: SnapshotSettings) => put<SnapshotSettings>('/api/settings/snapshot', s),
  removeBrandingLogo: () => request<BrandingSettings>('DELETE', '/api/settings/branding/logo'),
  createEmbedApp: (a: Partial<EmbedApp>) => post<{ app: EmbedApp; key: string }>('/api/settings/embed/apps', a),
  updateEmbedApp: (a: EmbedApp) => put<EmbedApp>(`/api/settings/embed/apps/${enc(a.id)}`, a),
  regenerateEmbedKey: (id: string) => post<{ app: EmbedApp; key: string }>(`/api/settings/embed/apps/${enc(id)}/key`),
  deleteEmbedApp: (id: string) => del(`/api/settings/embed/apps/${enc(id)}`),
  /** 管理員在發佈視窗直接幫某個系統產生 token（只能用一次、短時間內有效） */
  issueEmbedToken: (appId: string, reportId: string) => post<{ token: string; expiresAt: string; seconds: number }>(`/api/settings/embed/apps/${enc(appId)}/token`, { reportId }),
  /** iframe 裡：用 token 換成嵌入連線 */
  embedSession: (reportId: string, token: string) => post<{ app: string; expiresAt: string; maxUntil?: string | null }>(`/api/embed/${enc(reportId)}/session`, { token }),
  embedReport: (reportId: string) => get<ReportSpec>(`/api/embed/${enc(reportId)}/report`),
  embedSnapshot: (reportId: string) => get<ReportSnapshot>(`/api/embed/${enc(reportId)}/snapshot`),
  embedRun: (reportId: string, p: RunPayload, signal?: AbortSignal) => post<RunResult>(`/api/embed/${enc(reportId)}/run`, p, signal),
  /** 嵌入 / 常駐畫面的唯讀 Copilot：只能問這份報表的資料；snapshot = 根據快照回答 */
  embedCopilot: (reportId: string) => get<{ available: boolean; perHour: number }>(`/api/embed/${enc(reportId)}/copilot`),
  embedAsk: (reportId: string, b: { question: string; history: ChatTurn[]; focus?: AskFocus; parameters?: Record<string, Scalar>; snapshot?: boolean }, signal?: AbortSignal) =>
    post<AskResponse>(`/api/embed/${enc(reportId)}/ask`, b, signal),
  /** 登入後看快照時的 Copilot：只根據快照回答 */
  snapshotAsk: (reportId: string, b: { question: string; history: ChatTurn[]; focus?: AskFocus; parameters?: Record<string, Scalar> }, signal?: AbortSignal) =>
    post<AskResponse>(`/api/reports/${enc(reportId)}/snapshot/ask`, b, signal),
  runSaved: (id: string, p: RunPayload, signal?: AbortSignal) => post<RunResult>(`/api/reports/${enc(id)}/run`, p, signal),
  runDraft: (spec: ReportSpec, p: RunPayload, signal?: AbortSignal) => post<RunResult>('/api/reports/run-draft', { spec, ...p }, signal),
  query: (datasets: DatasetSpec[], sql: string, parameters?: Record<string, Scalar>, views?: DerivedTable[]) =>
    post<QueryResponse>('/api/reports/query', { datasets, sql, parameters, views }),

  // 發佈 / 常駐顯示
  /** keepDays：1、7、30、90，0 = 不過期 */
  publish: (id: string, keepDays: number) => post<{ id: string; publishedAt: string; expiresAt?: string | null; pages: number }>(`/api/reports/${enc(id)}/publish`, { keepDays }),
  snapshotStatus: (id: string) => get<SnapshotStatus>(`/api/reports/${enc(id)}/snapshot-info`),
  snapshot: (id: string) => get<ReportSnapshot>(`/api/reports/${enc(id)}/snapshot`),

  renderHtml: (html: string, rows: unknown[], theme?: ReportTheme | null) =>
    post<{ html: string; warnings: string[] }>('/api/reports/render-html', { html, rows, theme }),

  // AI
  /** allowEdit：Agent 模式，AI 可以決定改報表（回傳 editInstruction） */
  ask: (question: string, history: ChatTurn[], report?: ReportSpec, signal?: AbortSignal, focus?: AskFocus, parameters?: Record<string, Scalar>, images?: string[], allowEdit = false) =>
    post<AskResponse>('/api/ai/ask', { question, history, report, focus, parameters, images, allowEdit }, signal),
  /** images：參考樣式的截圖（data URL） */
  generateReport: (prompt: string, baseSpec?: ReportSpec, images?: string[], opts: { layoutId?: string | null; currentPageId?: string; targetPageId?: string; polish?: boolean } = {},
    onStep?: (step: GenerationStep) => void) =>
    onStep
      ? postStream<GenerateReportResult>('/api/ai/generate-report', { prompt, baseSpec, images, ...opts }, (e, d) => { if (e === 'step') onStep(d as GenerationStep) })
      : post<GenerateReportResult>('/api/ai/generate-report', { prompt, baseSpec, images, ...opts }),
  /** 版面風格（建立報表 / 新增頁面時挑選） */
  layouts: () => get<ReportLayout[]>('/api/ai/layouts'),
  /** 內建的報表設計規範（設定頁「載入內建規範」用） */
  designGuide: () => get<{ default: string }>('/api/ai/design-guide'),
  /** 提示詞優化：把對象、目的、說明、風格整理成具體的報表製作指示 */
  refineBrief: (body: { audience?: string | null; purpose?: string | null; description?: string | null; layoutId?: string | null; baseSpec?: ReportSpec; pageId?: string; images?: string[] }, signal?: AbortSignal) =>
    post<RefinedBrief>('/api/ai/refine-brief', body, signal),
  /** 用一句話請 AI 修改 HTML 區塊的範本 */
  editHtml: (body: { html?: string | null; instruction: string; columns?: ColumnInfo[]; rows?: Row[]; theme?: ReportTheme | null; title?: string; images?: string[] }, signal?: AbortSignal) =>
    post<{ html: string; summary?: string; warnings: string[]; model: string }>('/api/ai/edit-html', body, signal),

  // 轉移報表（系統管理員）
  migrations: () => get<import('./migration').MigrationSummary[]>('/api/migrations/'),
  migration: (id: string) => get<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}`),
  /** 用內建的測試工作簿建立一筆練習紀錄（資料表對應到內建範例資料） */
  createSampleMigration: () => post<import('./migration').MigrationRecord>('/api/migrations/sample'),
  createMigration: (file: File) => {
    const f = new FormData()
    f.append('file', file)
    return post<import('./migration').MigrationRecord>('/api/migrations/', f)
  },
  updateMigration: (id: string, body: import('./migration').MigrationUpdate) => put<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}`, body),
  suggestMigration: (id: string) => post<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}/suggest`),
  migrationPreview: (id: string) => get<import('./migration').MigrationPreview>(`/api/migrations/${enc(id)}/preview`),
  migrationAi: (id: string, names?: string[]) => post<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}/calcs/ai`, { names }),
  generateMigration: (id: string, title: string) => post<{ record: import('./migration').MigrationRecord; reportId: string }>(`/api/migrations/${enc(id)}/generate`, { title }),
  saveMigrationScreenshot: (id: string, index: number, image: string) =>
    put<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}/dashboards/${index}/screenshot`, { image }),
  deleteMigrationScreenshot: (id: string, index: number) =>
    request<import('./migration').MigrationRecord>('DELETE', `/api/migrations/${enc(id)}/dashboards/${index}/screenshot`),
  /** 截圖的網址（給 <img>；v 換掉就重新載入） */
  migrationScreenshotUrl: (id: string, index: number, v: string) => withBase(`/api/migrations/${enc(id)}/dashboards/${index}/screenshot?v=${encodeURIComponent(v)}`),
  adjustMigrationLayout: (id: string, index: number, instruction?: string) =>
    post<{ record: import('./migration').MigrationRecord; note?: string | null; changed: number }>(`/api/migrations/${enc(id)}/dashboards/${index}/layout/ai`, { instruction }),
  undoMigrationLayout: (id: string, index: number) =>
    post<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}/dashboards/${index}/layout/undo`),
  completeMigration: (id: string) => post<import('./migration').MigrationRecord>(`/api/migrations/${enc(id)}/complete`),
  deleteMigration: (id: string) => del(`/api/migrations/${enc(id)}`),
}

export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.errors.length > 1 ? e.errors.join('\n') : e.message
  if (e instanceof DOMException && e.name === 'AbortError') return tr('已取消')
  return e instanceof Error ? e.message : String(e)
}
