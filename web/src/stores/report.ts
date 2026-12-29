import { tr } from '@/i18n'
import { defineStore } from 'pinia'
import { computed, ref, watch } from 'vue'
import { api, ApiError, errorMessage } from '@/api/client'
import type {
  CatalogDataset,
  ReportSnapshot,
  AskFocus, AskVisual, DatasetSpec, FilterSpec, ReportBrief, ReportPage, ReportSpec, RunResult, Scalar, VisualResult, WidgetSpec, WidgetType,
} from '@/api/types'
import { tidy } from '@/utils/layout'
import { useAppStore } from './app'
import { datasetColumns } from '@/utils/catalog'
import { isComponent } from '@/utils/components'

/**
 * 建立報表 / 新增頁面的引導流程：
 * brief（填對象、目的、說明、風格）→ data（還沒有資料集時先選資料）→ 交給 Copilot：先優化需求、接著直接產生
 */
export interface BriefFlow {
  scope: 'report' | 'page'
  stage: 'brief' | 'data'
  brief: ReportBrief
  /** scope = page：要填內容的那一頁 */
  pageId?: string
  /** 參考圖片（data URL）；只用在這次產生，不存進報表 */
  images?: string[]
}

/** 交給 Copilot 執行的產生請求：有 brief 時先優化需求再產生 */
export interface PendingGenerate {
  /** 已確定的製作指示；省略時由 brief 優化而來 */
  prompt?: string
  brief?: ReportBrief
  /** 顯示在對話裡的一句話（完整指示收在可展開的區塊） */
  label: string
  layoutId?: string | null
  targetPageId?: string
  /** 通過驗證後再美化一次（較慢，報表較好看） */
  polish?: boolean
  /** 參考圖片（data URL）：整理需求與產生時都會一起給 AI */
  images?: string[]
}

export type Mode = 'edit' | 'read'
export type RightPane = 'filters' | 'visualizations' | 'data' | 'copilot'

/** 交叉篩選：點選某個視覺效果中的類別 */
/** Copilot 的聚焦：選取的視覺效果、按右鍵的資料點、反白的文字 */
export interface CopilotFocus {
  visualIds: string[]
  point?: { visualId: string; category?: Scalar; series?: string; value?: unknown }
  text?: string
}

export interface CrossFilter {
  widgetId: string
  field: string
  value: Scalar
}

const clone = <T>(v: T): T => JSON.parse(JSON.stringify(v))

export function blankReport(id = 'new-report'): ReportSpec {
  return {
    version: 2,
    id,
    title: tr('未命名報表'),
    description: '',
    parameters: [],
    datasets: [],
    filters: [],
    relationships: [],
    views: [],
    pages: [{ id: 'p1', name: tr('第 1 頁'), widgets: [] }],
  }
}

const defaults: Record<WidgetType, Partial<WidgetSpec>> = {
  kpi: { width: 3, height: 2 },
  slicer: { width: 3, height: 2 },
  table: { width: 12, height: 5 },
  bar: { width: 6, height: 4 },
  hbar: { width: 6, height: 4 },
  stacked: { width: 6, height: 4 },
  line: { width: 8, height: 4 },
  area: { width: 8, height: 4 },
  pie: { width: 4, height: 4 },
  donut: { width: 4, height: 4 },
  scatter: { width: 6, height: 4 },
  heatmap: { width: 6, height: 4 },
  gantt: { width: 12, height: 5 },
  gauge: { width: 4, height: 4 },
  barlist: { width: 4, height: 4 },
  html: { width: 6, height: 4 },
  text: { width: 12, height: 1 },
}

/** 新的 HTML 區塊的起始內容：示範語法，使用者可以從「樣板」換成其他版型 */
export const DEFAULT_HTML = `<div class="card">
  <h3>說明</h3>
  <p class="muted">在右側「HTML 範本」編輯內容。用 {{欄位}} 帶入查詢結果，用「樣板」快速套用 KPI 卡片、排行榜等版型。</p>
  <div class="big">{{count}} <span class="small muted">筆資料</span></div>
</div>`

/** 目前開啟中的報表（編輯狀態、執行結果、篩選）。 */
export const useReportStore = defineStore('report', () => {
  const app = useAppStore()

  const spec = ref<ReportSpec>()
  const savedJson = ref('')
  const isNew = ref(false)
  const pageId = ref('')
  const mode = ref<Mode>('edit')
  const pane = ref<RightPane | null>('visualizations')
  const showFilters = ref(true)
  const selectedId = ref<string>()
  /** 開啟「加入資料集」精靈 */
  const showAddData = ref(false)
  /** 「新增頁面」視窗：請 Copilot 協助、複製現有頁面、空白頁 */
  const showNewPage = ref(false)
  /** 開啟「加入資料集」時預先勾選的資料集（例如從資料窗格加入需要參數的資料集） */
  const addDataPreselect = ref<CatalogDataset>()
  /** Agent 決定要建立報表但還沒選資料：選完資料集後自動交給 Copilot 建立 */
  const pendingPrompt = ref<string>()
  /** 引導流程（建立報表 / 新增頁面） */
  const briefFlow = ref<BriefFlow>()
  /** 確認過的需求：Copilot 窗格收到後開始產生 */
  const pendingGenerate = ref<PendingGenerate>()
  /** AI 產生完成時加一：畫布讓視覺效果依序淡入 */
  const revealSeq = ref(0)
  /** Copilot 聚焦的內容；seq 每次「問 Copilot」都會加一，讓 Copilot 窗格知道要切到問資料並聚焦輸入框 */
  const copilotFocus = ref<CopilotFocus>()
  const copilotFocusSeq = ref(0)

  const params = ref<Record<string, Scalar>>({})
  const slicers = ref<Record<string, Scalar[]>>({}) // field → 選取值
  const crossFilter = ref<CrossFilter>()
  const result = ref<RunResult>()
  const results = ref<Record<string, VisualResult>>({})
  /** 快照模式：顯示發佈時保存的結果，不重新查詢 */
  const snapshot = ref<ReportSnapshot>()
  const running = ref(false)
  const runError = ref<string>()
  /** 嵌入 / 常駐畫面的連線失效（執行時回 401）：畫面改顯示說明、停止自動更新 */
  const embedDenied = ref<string>()
  let abort: AbortController | undefined

  const page = computed<ReportPage | undefined>(() => spec.value?.pages.find(p => p.id === pageId.value) ?? spec.value?.pages[0])
  const selected = computed(() => page.value?.widgets.find(w => w.id === selectedId.value))
  const dirty = computed(() => !!spec.value && (isNew.value || JSON.stringify(spec.value) !== savedJson.value))

  /** 傳給後端的執行期篩選（slicer + 交叉篩選）。報表層級篩選在 spec.filters 內。 */
  const runtimeFilters = computed<FilterSpec[]>(() => {
    const list: FilterSpec[] = Object.entries(slicers.value)
      .filter(([, v]) => v.length > 0)
      .map(([field, values]) => ({ field, operator: 'in', values }))
    if (crossFilter.value) list.push({ field: crossFilter.value.field, operator: 'in', values: [crossFilter.value.value] })
    return list
  })

  // ---------------- 載入 ----------------

  /** 嵌入畫面（其他系統的 iframe）：用嵌入連線讀報表、執行，不需要登入 */
  const embed = ref(false)

  async function open(id: string) {
    snapshot.value = undefined
    embedDenied.value = undefined
    const s = embed.value ? await api.embedReport(id) : await api.report(id)
    load(s, false)
  }

  function loadSnapshot(snap: ReportSnapshot) {
    snapshot.value = snap
    mode.value = 'read'
    load(snap.spec, false)
  }

  /** @param landingPageId 載入後要顯示的頁面（沒有或找不到就顯示第一頁） */
  function load(s: ReportSpec, asNew: boolean, keepSaved = false, landingPageId?: string) {
    s.relationships ??= []
    s.filters ??= []
    s.views ??= []
    spec.value = s
    if (!keepSaved) savedJson.value = asNew ? '' : JSON.stringify(s)
    isNew.value = asNew
    pageId.value = (landingPageId && s.pages.some(p => p.id === landingPageId) ? landingPageId : s.pages[0]?.id) ?? ''
    selectedId.value = undefined
    params.value = {}
    slicers.value = {}
    crossFilter.value = undefined
    results.value = {}
    result.value = undefined
    void run()
  }

  // ---------------- 執行 ----------------

  async function run(refresh = false, keepWidget?: string) {
    if (!spec.value || !page.value) return
    if (snapshot.value && snapshot.value.spec.id === spec.value.id) {
      const r = snapshot.value.pages[page.value.id]
      result.value = r
      results.value = Object.fromEntries((r?.visuals ?? []).map(v => [v.id, v]))
      return
    }
    if (!spec.value.datasets.length || !page.value.widgets.length) {
      runError.value = undefined
      // 還沒有視覺效果時不查詢，但先把參數預設值顯示出來
      for (const p of spec.value.parameters)
        if ((params.value[p.name] ?? '') === '' && typeof p.default === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(p.default))
          params.value = { ...params.value, [p.name]: p.default }
      return
    }
    abort?.abort()
    abort = new AbortController()
    running.value = true
    runError.value = undefined
    try {
      const payload = {
        parameters: Object.fromEntries(Object.entries(params.value).filter(([, v]) => v !== '' && v !== null)),
        filters: runtimeFilters.value,
        pageId: page.value.id,
        refresh,
      }
      const r = embed.value
        ? await api.embedRun(spec.value.id, payload, abort.signal)
        : dirty.value || isNew.value
          ? await api.runDraft(spec.value, payload, abort.signal)
          : await api.runSaved(spec.value.id, payload, abort.signal)
      result.value = r
      params.value = { ...r.parameters }
      const next = { ...results.value }
      for (const v of r.visuals) if (v.id !== keepWidget) next[v.id] = v
      results.value = next
      if (r.warnings.length) app.notify('info', r.warnings.join('\n'), 6000)
    } catch (e) {
      if (e instanceof DOMException && e.name === 'AbortError') return
      runError.value = errorMessage(e)
      if (embed.value && e instanceof ApiError && e.status === 401) embedDenied.value = errorMessage(e)
    } finally {
      running.value = false
    }
  }

  watch(pageId, () => {
    selectedId.value = undefined
    if (spec.value) void run()
  })

  // ---------------- 欄位查詢（手動融合用） ----------------

  const columnCache = ref<Record<string, string[]>>({})

  /** 取得資料表（dataset 或衍生表）在 DuckDB 中的實際欄位。 */
  async function columnsOf(table: string, views = spec.value?.views ?? []): Promise<string[]> {
    if (!spec.value) return []
    const key = table + '|' + JSON.stringify(views.find(v => v.name === table)?.sql ?? '')
    if (columnCache.value[key]) return columnCache.value[key]
    const r = await api.query(spec.value.datasets, `SELECT * FROM "${table.replace(/"/g, '""')}" LIMIT 0`, params.value, views)
    if (r.result.error) throw new Error(r.result.error)
    const cols = r.result.columns.map(c => c.name)
    columnCache.value = { ...columnCache.value, [key]: cols }
    return cols
  }

  /** 每個 dataset 的實際欄位（下拉選單用） */
  const datasetFields = ref<Record<string, string[]>>({})
  const fieldsLoading = ref(false)

  async function loadDatasetFields(force = false) {
    if (!spec.value) return
    const names = spec.value.datasets.map(d => d.name).filter(n => force || !datasetFields.value[n])
    if (!names.length) return
    // 先用 MCP 目錄裡已知的欄位立即顯示，下拉選單不必等資料撈完；下面再以實際查詢結果校正
    const known = { ...datasetFields.value }
    for (const d of spec.value.datasets) {
      // 指定了資料位置時，目錄的欄位是「自動」那一層的，不能拿來用
      if (!names.includes(d.name) || known[d.name]?.length || d.dataPath) continue
      const cols = datasetColumns(app.catalog, d)
      if (cols.length) known[d.name] = cols
    }
    datasetFields.value = known
    fieldsLoading.value = true
    try {
      const results = await Promise.allSettled(names.map(async n => [n, await columnsOf(n, [])] as const))
      const next = { ...datasetFields.value }
      for (const r of results) if (r.status === 'fulfilled') next[r.value[0]] = r.value[1]
      datasetFields.value = next
    } finally {
      fieldsLoading.value = false
    }
  }

  /** 欄位的相異值（篩選條件的下拉清單用），取自未篩選的原始資料 */
  async function distinctValues(field: string, limit = 500): Promise<Scalar[]> {
    if (!spec.value) return []
    const dot = field.indexOf('.')
    if (dot <= 0) return []
    const table = field.slice(0, dot)
    const col = '"' + field.slice(dot + 1).replace(/"/g, '""') + '"'
    const r = await api.query(spec.value.datasets,
      `SELECT DISTINCT ${col} AS v FROM "${table.replace(/"/g, '""')}" WHERE ${col} IS NOT NULL ORDER BY 1 LIMIT ${limit}`, params.value)
    if (r.result.error) throw new Error(r.result.error)
    return r.result.rows.map(row => row.v)
  }

  function columnsReset() {
    columnCache.value = {}
    datasetFields.value = {}
  }

  const tableNames = computed(() => [...(spec.value?.datasets.map(d => d.name) ?? []), ...(spec.value?.views.map(v => v.name) ?? [])])

  // ---------------- 篩選 ----------------

  /** 快照是發佈當時的固定結果：沒有資料可以重新查詢，篩選不會有作用 */
  function snapshotBlocks() {
    if (!snapshot.value || snapshot.value.spec.id !== spec.value?.id) return false
    app.notify('info', tr('快照是發佈當時的固定結果，不能篩選；要篩選請改用「即時常駐」網址'), 5000)
    return true
  }

  function toggleCrossFilter(widget: WidgetSpec, value: Scalar) {
    if (!widget.field || snapshotBlocks()) return
    const same = crossFilter.value?.widgetId === widget.id && crossFilter.value.value === value
    crossFilter.value = same ? undefined : { widgetId: widget.id, field: widget.field, value }
    // 來源視覺效果保持原樣並反白選取值（Power BI 的行為）
    void run(false, same ? undefined : widget.id)
  }

  function setSlicer(field: string, values: Scalar[]) {
    if (snapshotBlocks()) return
    slicers.value = { ...slicers.value, [field]: values }
    void run()
  }

  function clearFilters() {
    slicers.value = {}
    crossFilter.value = undefined
    void run()
  }

  // ---------------- 編輯 ----------------

  function newId(prefix: string) {
    const ids = new Set(spec.value?.pages.flatMap(p => p.widgets.map(w => w.id)))
    let i = 1
    while (ids.has(`${prefix}${i}`)) i++
    return `${prefix}${i}`
  }

  function addWidget(type: WidgetType) {
    if (!page.value) return
    const ds = spec.value?.datasets[0]?.name ?? 'data'
    const w: WidgetSpec = {
      id: newId('v'),
      type,
      title: type === 'html' ? tr('HTML 區塊') : type === 'text' ? tr('文字') : type === 'heatmap' ? tr('熱力圖') : type === 'gantt' ? tr('甘特圖') : tr('新視覺效果'),
      sql: type === 'slicer' || type === 'text' ? '' : `SELECT * FROM ${ds} LIMIT 100`,
      html: type === 'html' ? DEFAULT_HTML : undefined,
      text: type === 'text' ? tr('段落標題') : undefined,
      textStyle: type === 'text' ? { size: 20, bold: true } : undefined,
      width: 6,
      height: 4,
      ...defaults[type],
    }
    page.value.widgets.push(w)
    selectedId.value = w.id
    pane.value = 'visualizations'
    if (type !== 'text') void run()
  }

  function changeType(w: WidgetSpec, type: WidgetType) {
    // 標題還是預設的名稱時跟著換
    if ([tr('新視覺效果'), tr('熱力圖'), tr('甘特圖'), tr('HTML 區塊')].includes(w.title)) w.title = type === 'heatmap' ? tr('熱力圖') : type === 'gantt' ? tr('甘特圖') : type === 'html' ? tr('HTML 區塊') : tr('新視覺效果')
    w.type = type
    if (type === 'html' && !w.html) w.html = DEFAULT_HTML
    if (type === 'text') {
      w.text ??= w.title || tr('段落標題')
      w.textStyle ??= { size: 20, bold: true }
      w.height = 1
    }
    const d = defaults[type]
    if (type === 'kpi' || type === 'slicer') { w.width = d.width!; w.height = d.height! }
    if (type === 'gantt') { w.width = Math.max(w.width, 8); w.height = Math.max(w.height, 5) }
    // 從一般圖表換成組件（或反過來）時，欄位模式的設定不通用，改回 SQL 模式由使用者重新對應
    if (w.query && (w.query.roles ? !['heatmap', 'gantt'].includes(type) : ['heatmap', 'gantt'].includes(type))) w.query = null
  }

  function removeWidget(id: string) {
    if (!page.value) return
    page.value.widgets = page.value.widgets.filter(w => w.id !== id)
    if (selectedId.value === id) selectedId.value = undefined
  }

  function duplicateWidget(id: string) {
    if (!page.value) return
    const i = page.value.widgets.findIndex(w => w.id === id)
    if (i < 0) return
    const copy = { ...clone(page.value.widgets[i]), id: newId('v'), title: page.value.widgets[i].title + tr('（複本）') }
    page.value.widgets.splice(i + 1, 0, copy)
    selectedId.value = copy.id
  }

  function moveWidget(id: string, delta: number) {
    if (!page.value) return
    const list = page.value.widgets
    const i = list.findIndex(w => w.id === id)
    const j = i + delta
    if (i < 0 || j < 0 || j >= list.length) return
    ;[list[i], list[j]] = [list[j], list[i]]
  }

  function addPage() {
    if (!spec.value) return
    const n = spec.value.pages.length + 1
    let id = `p${n}`
    while (spec.value.pages.some(p => p.id === id)) id += '_'
    spec.value.pages.push({ id, name: tr('第 {0} 頁', n), widgets: [] })
    pageId.value = id
  }

  /**
   * 複製一頁來改：視覺效果都換成新的識別碼，放在原本那一頁後面並切換過去。
   * 視覺效果之間沒有用識別碼互相引用，所以整頁複製不會影響原本那一頁。
   */
  function duplicatePage(sourceId: string, name?: string) {
    if (!spec.value) return
    const i = spec.value.pages.findIndex(p => p.id === sourceId)
    if (i < 0) return
    const src = spec.value.pages[i]!
    let id = `${src.id}_copy`
    for (let n = 2; spec.value.pages.some(p => p.id === id); n++) id = `${src.id}_copy${n}`
    // 新的視覺效果識別碼：要同時避開整份報表和這一頁已經配好的（newId 只看已經在報表裡的）
    const used = new Set(spec.value.pages.flatMap(p => p.widgets.map(w => w.id)))
    const nextId = () => { let n = 1; while (used.has(`v${n}`)) n++; used.add(`v${n}`); return `v${n}` }
    // 名稱：「原名（副本）」，已經有了就「原名（副本 2）」…；複製副本時不會疊成「（副本）（副本）」
    const names = new Set(spec.value.pages.map(p => p.name))
    const base = src.name.replace(/（副本(?: \d+)?）$/, '')
    let autoName = tr('{0}（副本）', base)
    for (let n = 2; names.has(autoName); n++) autoName = tr('{0}（副本 {1}）', base, n)
    const page: ReportPage = {
      ...clone(src),
      id,
      name: name?.trim() || autoName,
      widgets: src.widgets.map(w => ({ ...clone(w), id: nextId() })),
    }
    spec.value.pages.splice(i + 1, 0, page)
    pageId.value = id
    selectedId.value = undefined
  }

  /** 新增頁面並詢問這一頁要呈現什麼（可以選擇先建立空白頁） */
  function newPage() {
    if (!spec.value) return
    addPage()
    const b = spec.value.brief
    briefFlow.value = { scope: 'page', stage: spec.value.datasets.length ? 'brief' : 'data', pageId: pageId.value, brief: { audience: b?.audience ?? '' } }
  }

  /**
   * 打開引導視窗（空白頁的「請 Copilot 建立」）：整份報表還沒有任何視覺效果時以整份報表為範圍，
   * 否則只製作目前這一頁。
   */
  function startBrief() {
    if (!spec.value) return
    const b = spec.value.brief
    // 還沒有資料：先選資料來源，再填需求
    const stage = spec.value.datasets.length ? 'brief' : 'data'
    briefFlow.value = spec.value.pages.some(p => p.widgets.length)
      ? { scope: 'page', stage, pageId: pageId.value, brief: { audience: b?.audience ?? '' } }
      : { scope: 'report', stage, brief: { ...(b ?? {}) } }
  }

  /** 整理目前頁面的版面：每一列排滿、同列等高（不改順序） */
  function tidyPage(): boolean {
    return page.value ? tidy(page.value.widgets) : false
  }

  function removePage(id: string) {
    if (!spec.value || spec.value.pages.length <= 1) return
    spec.value.pages = spec.value.pages.filter(p => p.id !== id)
    if (pageId.value === id) pageId.value = spec.value.pages[0].id
  }

  /** 把 AI 問答產生的視覺效果（含資料集）釘選到目前頁面。 */
  function pin(visual: AskVisual) {
    if (!spec.value || !page.value) return
    const rename = new Map<string, string>()
    for (const ds of visual.datasets) {
      const same = spec.value.datasets.find(d => d.source === ds.source && d.tool === ds.tool && JSON.stringify(d.args) === JSON.stringify(ds.args) && (d.dataPath || null) === (ds.dataPath || null))
      if (same) { rename.set(ds.name, same.name); continue }
      let name = ds.name
      while (spec.value.datasets.some(d => d.name === name)) name += '_2'
      rename.set(ds.name, name)
      spec.value.datasets.push({ ...clone(ds), name } as DatasetSpec)
    }
    const w = clone(visual.widget)
    w.id = newId('v')
    for (const [from, to] of rename) {
      if (from === to) continue
      w.sql = w.sql.replace(new RegExp(`\\b${from}\\b`, 'g'), to)
      if (w.field?.startsWith(from + '.')) w.field = to + w.field.slice(from.length)
    }
    w.width ||= 6
    w.height ||= 4
    page.value.widgets.push(w)
    results.value = { ...results.value, [w.id]: { ...visual.result, id: w.id } }
    selectedId.value = w.id
  }

  /**
   * 存檔前補齊圖表的 X / Y：畫面上沒設定時圖表會自動挑欄位顯示，
   * 存檔時把同樣的選擇寫進規格，讓報表之後固定以這個設定產生。
   */
  function fillAxes() {
    for (const p of spec.value?.pages ?? []) {
      for (const w of p.widgets) {
        if (w.type === 'table' || w.type === 'slicer' || w.type === 'html' || w.type === 'text') continue
        const cols = results.value[w.id]?.columns
        if (!cols?.length) continue
        const needsX = w.type !== 'kpi'
        if (needsX && !w.x) w.x = cols.find(c => c.type !== 'number')?.name ?? cols[0]!.name
        if (!w.y?.length) {
          const nums = cols.filter(c => c.type === 'number' && c.name !== w.x).map(c => c.name)
          const pick = nums.find(n => !/(^|_)id$/i.test(n)) ?? nums[0]
          if (pick) w.y = [pick]
        }
      }
    }
  }

  /** 找出還缺 X / Y 的視覺效果，選取它並打開設定窗格 */
  function findIncomplete(): { title: string; fix: string[] } | undefined {
    for (const p of spec.value?.pages ?? []) {
      for (const w of p.widgets) {
        if (w.type === 'table' || w.type === 'slicer' || w.type === 'html' || w.type === 'text') continue
        // 內建組件（排行條、熱力圖、甘特圖、儀表）用欄位角色（roles），不用 X / Y；只要有查詢就好
        if (isComponent(w.type)) {
          if (w.sql?.trim() || w.query) continue
        }
        const missing = [
          !w.sql?.trim() && !w.query ? tr('資料欄位') : '',
          w.type !== 'kpi' && !isComponent(w.type) && !w.x ? tr('X 軸（類別）') : '',
          !isComponent(w.type) && !w.y?.length ? tr('Y 軸（數值）') : '',
        ].filter(Boolean)
        if (!missing.length) continue
        pageId.value = p.id
        selectedId.value = w.id
        mode.value = 'edit'
        pane.value = 'visualizations'
        return {
          title: tr('「{0}」這張圖還沒設定 {1}，所以還不能儲存', w.title || w.id, missing.join('、')),
          fix: [
            tr('已經幫你選取這張圖（黃色外框），右側打開了設定窗格'),
            tr('在「資料欄位」寫好查詢並按「執行」，再選 X 軸（類別欄位，例如月份、區域）、勾選 Y 軸（數值欄位）'),
            tr('不熟 SQL 的話，可以請右邊的 Copilot 幫這張圖寫查詢'),
            tr('用不到的話，按圖右上角的 🗑 刪除'),
            tr('設定好後再按一次「儲存」'),
          ],
        }
      }
    }
    return undefined
  }

  async function save(): Promise<boolean> {
    if (!spec.value) return false
    fillAxes()
    const incomplete = findIncomplete()
    if (incomplete) {
      app.notify('error', tr('儲存失敗：') + incomplete.title, 20000, incomplete)
      return false
    }
    try {
      let saved: ReportSpec
      try {
        saved = await api.saveReport(spec.value)
      } catch (e) {
        // 開啟之後別人已經存過：讓使用者決定要不要覆蓋
        if (!(e instanceof ApiError && e.status === 409)) throw e
        if (!confirm(tr('{0}\n\n要用你的版本覆蓋嗎？（按「取消」可以先另存或重新開啟報表查看對方的修改）', e.message))) return false
        saved = await api.saveReport(spec.value, true)
      }
      savedJson.value = JSON.stringify(saved)
      spec.value = saved
      isNew.value = false
      await app.loadReports()
      app.notify('success', tr('已儲存「') + saved.title + '」')
      return true
    } catch (e) {
      app.notify('error', tr('儲存失敗：') + errorMessage(e), 8000)
      return false
    }
  }

  function close() {
    abort?.abort()
    spec.value = undefined
  }

  // ---------------- Copilot 聚焦 ----------------

  function askCopilot(f: CopilotFocus) {
    copilotFocus.value = f
    copilotFocusSeq.value++
    pane.value = 'copilot'
  }

  const describeFilter = (f: FilterSpec) => {
    const op = ({ in: '=', notIn: '≠', eq: '=', neq: '≠', gt: '>', gte: '≥', lt: '<', lte: '≤', between: tr('介於'), contains: tr('包含') } as Record<string, string>)[f.operator] ?? f.operator
    return `${f.field} ${op} ${f.values.map(v => String(v)).join('、')}`
  }

  /** 組成送給 Copilot 的聚焦內容：視覺效果的 SQL 與畫面上的結果（前 40 列）、資料點、反白文字、目前篩選 */
  function buildFocus(): AskFocus | undefined {
    const f = copilotFocus.value
    if (!f || !spec.value) return undefined
    const widgets = spec.value.pages.flatMap(p => p.widgets)
    const visuals = f.visualIds.map(id => widgets.find(w => w.id === id)).filter((w): w is WidgetSpec => !!w).map(w => {
      const r = results.value[w.id]
      return {
        id: w.id, title: w.title, type: w.type, sql: w.sql, x: w.x ?? undefined, y: w.y ?? undefined,
        columns: r?.columns.map(c => c.name), rows: r?.rows.slice(0, 40), totalRows: r?.rows.length,
      }
    })
    const filters = [...(spec.value.filters ?? []), ...runtimeFilters.value].filter(x => x.values?.length).map(describeFilter)
    return { pageName: page.value?.name, visuals, point: f.point, selectedText: f.text, filters }
  }

  return {
    embed,
    copilotFocus, copilotFocusSeq, askCopilot, buildFocus,
    showAddData, showNewPage, duplicatePage, fillAxes, addDataPreselect, pendingPrompt, briefFlow, pendingGenerate, revealSeq, newPage, startBrief, tidyPage, spec, isNew, pageId, snapshot, loadSnapshot, page, mode, pane, showFilters, selectedId, selected, dirty,
    params, slicers, crossFilter, runtimeFilters, result, results, running, runError, embedDenied,
    columnsOf, columnsReset, tableNames, datasetFields, fieldsLoading, loadDatasetFields, distinctValues, open, load, run, toggleCrossFilter, setSlicer, clearFilters,
    addWidget, changeType, removeWidget, duplicateWidget, moveWidget, addPage, removePage, pin, save, close,
  }
})
