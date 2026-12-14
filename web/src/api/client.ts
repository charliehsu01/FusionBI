import { withBase } from '@/utils/base'
import type {
  AppSettings, AskResponse, EntraIdSettings, EntraLoginMode, KeyStatus, DerivedTable, Catalog, ChatTurn, ConnectionTestResult, DataSourceConnection, DatasetSpec,
  FilterSpec, GeneralSettings, GenerateReportResult, Json, LlmSettings, McpToolInfo, QueryResponse,
  ReportSnapshot, ReportSpec, ReportSummary, RunResult, Scalar, SemanticModel, SystemStatus, UserInfo, UserRole,
} from './types'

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

async function request<T>(method: string, url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const res = await fetch(withBase(url), {
    method,
    signal,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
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
    if (res.status === 401 && !url.startsWith('/api/auth/')) window.dispatchEvent(new Event('fusionbi:unauthorized'))
    if (res.status === 403) throw new ApiError(403, data?.title === '請先修改密碼' ? data.detail : '這個功能只有系統管理員可以使用，請聯絡管理員。')
    const errors: string[] = data?.errors ?? []
    throw new ApiError(res.status, data?.detail ?? data?.title ?? `HTTP ${res.status}`, errors)
  }
  return data as T
}

const get = <T>(url: string) => request<T>('GET', url)
const post = <T>(url: string, body?: unknown, signal?: AbortSignal) => request<T>('POST', url, body, signal)
const put = <T>(url: string, body: unknown) => request<T>('PUT', url, body)
const del = (url: string) => request<void>('DELETE', url)
const enc = encodeURIComponent

export interface RunPayload {
  parameters?: Record<string, Scalar>
  filters?: FilterSpec[]
  pageId?: string
  refresh?: boolean
}

export const api = {
  me: () => get<{ needsSetup: boolean; openLogin?: boolean; demoMode?: boolean; demoAccount?: { username: string; password: string } | null; entra?: { enabled: boolean; buttonText: string; mode?: EntraLoginMode }; user?: UserInfo | null }>('/api/auth/me'),
  login: (username: string, password: string) => post<UserInfo>('/api/auth/login', { username, password }),
  setup: (username: string, displayName: string, password: string) => post<UserInfo>('/api/auth/setup', { username, displayName, password }),
  logout: () => post<void>('/api/auth/logout'),
  entraSpaStart: () => post<{ authorizationEndpoint: string; tokenEndpoint: string; clientId: string; redirectUri: string; state: string; nonce: string }>('/api/auth/entra/spa/start'),
  entraSpaComplete: (idToken: string, state: string) => post<UserInfo>('/api/auth/entra/spa/complete', { idToken, state }),
  changePassword: (currentPassword: string, newPassword: string) => post<void>('/api/auth/password', { currentPassword, newPassword }),
  users: () => get<UserInfo[]>('/api/users/'),
  createUser: (u: { username: string; displayName: string; password: string; role: UserRole }) => post<UserInfo>('/api/users/', u),
  updateUser: (id: string, u: { displayName?: string; role?: UserRole; disabled?: boolean; newPassword?: string }) => put<UserInfo>(`/api/users/${enc(id)}`, u),
  deleteUser: (id: string) => del(`/api/users/${enc(id)}`),

  status: () => get<SystemStatus>('/api/status'),

  // 設定
  settings: () => get<AppSettings>('/api/settings/'),
  saveLlm: (s: LlmSettings) => put<LlmSettings>('/api/settings/llm', s),
  llmKeyStatus: () => get<{ anthropic: KeyStatus; azureOpenAi: KeyStatus }>('/api/settings/llm/key-status'),
  testLlm: (s: LlmSettings) => post<{ ok: boolean; model?: string; reply?: string; error?: string; elapsedMs: number }>('/api/settings/llm/test', s),
  saveGeneral: (s: GeneralSettings) => put<GeneralSettings>('/api/settings/general', s),
  saveEntra: (s: EntraIdSettings) => put<EntraIdSettings>('/api/settings/entra', s),
  testEntra: (s: EntraIdSettings) => post<{ ok: boolean; message: string; redirectUri: string }>('/api/settings/entra/test', s),

  // 資料來源
  createSource: (c: DataSourceConnection) => post<DataSourceConnection>('/api/sources/', c),
  updateSource: (c: DataSourceConnection) => put<DataSourceConnection>(`/api/sources/${enc(c.id)}`, c),
  deleteSource: (id: string) => del(`/api/sources/${enc(id)}`),
  testSource: (c: DataSourceConnection) => post<ConnectionTestResult>('/api/sources/test', c),
  sourceTools: (id: string) => get<McpToolInfo[]>(`/api/sources/${enc(id)}/tools`),
  preview: (source: string, tool: string, args: Record<string, Json>, sql?: string) =>
    post<QueryResponse>('/api/sources/preview', { source, tool, args, sql }),

  // 目錄與模型
  catalog: (refresh = false) => get<Catalog>(`/api/catalog?refresh=${refresh}`),
  model: () => get<SemanticModel>('/api/model'),
  saveModel: (m: SemanticModel) => put<SemanticModel>('/api/model', m),

  // 報表
  reports: () => get<ReportSummary[]>('/api/reports/'),
  report: (id: string) => get<ReportSpec>(`/api/reports/${enc(id)}`),
  saveReport: (spec: ReportSpec) => put<ReportSpec>(`/api/reports/${enc(spec.id)}`, spec),
  deleteReport: (id: string) => del(`/api/reports/${enc(id)}`),
  runSaved: (id: string, p: RunPayload, signal?: AbortSignal) => post<RunResult>(`/api/reports/${enc(id)}/run`, p, signal),
  runDraft: (spec: ReportSpec, p: RunPayload, signal?: AbortSignal) => post<RunResult>('/api/reports/run-draft', { spec, ...p }, signal),
  query: (datasets: DatasetSpec[], sql: string, parameters?: Record<string, Scalar>, views?: DerivedTable[]) =>
    post<QueryResponse>('/api/reports/query', { datasets, sql, parameters, views }),

  // 發佈 / 常駐顯示
  publish: (id: string) => post<{ id: string; publishedAt: string; pages: number }>(`/api/reports/${enc(id)}/publish`),
  snapshot: (id: string) => get<ReportSnapshot>(`/api/reports/${enc(id)}/snapshot`),
  exportHtmlUrl: (id: string, refresh = false) => withBase(`/api/reports/${enc(id)}/export.html${refresh ? '?refresh=true' : ''}`),

  // AI
  ask: (question: string, history: ChatTurn[], report?: ReportSpec, signal?: AbortSignal) =>
    post<AskResponse>('/api/ai/ask', { question, history, report }, signal),
  generateReport: (prompt: string, baseSpec?: ReportSpec) =>
    post<GenerateReportResult>('/api/ai/generate-report', { prompt, baseSpec }),
}

export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.errors.length > 1 ? e.errors.join('\n') : e.message
  if (e instanceof DOMException && e.name === 'AbortError') return '已取消'
  return e instanceof Error ? e.message : String(e)
}
