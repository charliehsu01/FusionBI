import { defineStore } from 'pinia'
import { computed, ref, watch } from 'vue'
import { api, errorMessage } from '@/api/client'
import type {
  CatalogDataset,
  ReportSnapshot,
  AskVisual, DatasetSpec, FilterSpec, ReportPage, ReportSpec, RunResult, Scalar, VisualResult, WidgetSpec, WidgetType,
} from '@/api/types'
import { useAppStore } from './app'
import { datasetColumns } from '@/utils/catalog'

export type Mode = 'edit' | 'read'
export type RightPane = 'filters' | 'visualizations' | 'data' | 'copilot'

/** 交叉篩選：點選某個視覺效果中的類別 */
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
    title: '未命名報表',
    description: '',
    parameters: [],
    datasets: [],
    filters: [],
    relationships: [],
    views: [],
    pages: [{ id: 'p1', name: '第 1 頁', widgets: [] }],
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
}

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
  /** 開啟「加入資料集」時預先勾選的資料集（例如從資料窗格加入需要參數的資料集） */
  const addDataPreselect = ref<CatalogDataset>()
  /** 從首頁帶來的 Copilot 需求：選完資料集後自動交給 Copilot 建立 */
  const pendingPrompt = ref<string>()

  const params = ref<Record<string, Scalar>>({})
  const slicers = ref<Record<string, Scalar[]>>({}) // field → 選取值
  const crossFilter = ref<CrossFilter>()
  const result = ref<RunResult>()
  const results = ref<Record<string, VisualResult>>({})
  /** 快照模式：顯示發佈時保存的結果，不重新查詢 */
  const snapshot = ref<ReportSnapshot>()
  const running = ref(false)
  const runError = ref<string>()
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

  async function open(id: string) {
    snapshot.value = undefined
    const s = await api.report(id)
    load(s, false)
  }

  function loadSnapshot(snap: ReportSnapshot) {
    snapshot.value = snap
    mode.value = 'read'
    load(snap.spec, false)
  }

  function load(s: ReportSpec, asNew: boolean, keepSaved = false) {
    s.relationships ??= []
    s.filters ??= []
    s.views ??= []
    spec.value = s
    if (!keepSaved) savedJson.value = asNew ? '' : JSON.stringify(s)
    isNew.value = asNew
    pageId.value = s.pages[0]?.id ?? ''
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
      const r = dirty.value || isNew.value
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
    } finally {
      running.value = false
    }
  }

  watch(pageId, () => {
    selectedId.value = undefined
    if (spec.value) void run()
  })

  // ---------------- 欄位查詢（手動融合 / 欄位模式用） ----------------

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
      if (!names.includes(d.name) || known[d.name]?.length) continue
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

  function toggleCrossFilter(widget: WidgetSpec, value: Scalar) {
    if (!widget.field) return
    const same = crossFilter.value?.widgetId === widget.id && crossFilter.value.value === value
    crossFilter.value = same ? undefined : { widgetId: widget.id, field: widget.field, value }
    // 來源視覺效果保持原樣並反白選取值（Power BI 的行為）
    void run(false, same ? undefined : widget.id)
  }

  function setSlicer(field: string, values: Scalar[]) {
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
      title: '新視覺效果',
      sql: type === 'slicer' ? '' : `SELECT * FROM ${ds} LIMIT 100`,
      width: 6,
      height: 4,
      ...defaults[type],
    }
    page.value.widgets.push(w)
    selectedId.value = w.id
    pane.value = 'visualizations'
    void run()
  }

  function changeType(w: WidgetSpec, type: WidgetType) {
    w.type = type
    const d = defaults[type]
    if (type === 'kpi' || type === 'slicer') { w.width = d.width!; w.height = d.height! }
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
    const copy = { ...clone(page.value.widgets[i]), id: newId('v'), title: page.value.widgets[i].title + '（複本）' }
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
    spec.value.pages.push({ id, name: `第 ${n} 頁`, widgets: [] })
    pageId.value = id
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
      const same = spec.value.datasets.find(d => d.source === ds.source && d.tool === ds.tool && JSON.stringify(d.args) === JSON.stringify(ds.args))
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
        if (w.type === 'table' || w.type === 'slicer') continue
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
        if (w.type === 'table' || w.type === 'slicer') continue
        const missing = [
          !w.sql?.trim() && !w.query ? '資料欄位' : '',
          w.type !== 'kpi' && !w.x ? 'X 軸（類別）' : '',
          !w.y?.length ? 'Y 軸（數值）' : '',
        ].filter(Boolean)
        if (!missing.length) continue
        pageId.value = p.id
        selectedId.value = w.id
        mode.value = 'edit'
        pane.value = 'visualizations'
        return {
          title: `「${w.title || w.id}」這張圖還沒設定 ${missing.join('、')}，所以還不能儲存`,
          fix: [
            '已經幫你選取這張圖（黃色外框），右側打開了設定窗格',
            '在「建置視覺效果」切到「欄位模式」：X 軸選類別欄位（例如月份、區域），Y 軸按「新增值」選數值欄位',
            '用不到的話，按圖右上角的 🗑 刪除',
            '設定好後再按一次「儲存」',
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
      app.notify('error', '儲存失敗：' + incomplete.title, 20000, incomplete)
      return false
    }
    try {
      const saved = await api.saveReport(spec.value)
      savedJson.value = JSON.stringify(saved)
      spec.value = saved
      isNew.value = false
      await app.loadReports()
      app.notify('success', '已儲存「' + saved.title + '」')
      return true
    } catch (e) {
      app.notify('error', '儲存失敗：' + errorMessage(e), 8000)
      return false
    }
  }

  function close() {
    abort?.abort()
    spec.value = undefined
  }

  return {
    showAddData, addDataPreselect, pendingPrompt, spec, isNew, pageId, snapshot, loadSnapshot, page, mode, pane, showFilters, selectedId, selected, dirty,
    params, slicers, crossFilter, runtimeFilters, result, results, running, runError,
    columnsOf, columnsReset, tableNames, datasetFields, fieldsLoading, loadDatasetFields, distinctValues, open, load, run, toggleCrossFilter, setSlicer, clearFilters,
    addWidget, changeType, removeWidget, duplicateWidget, moveWidget, addPage, removePage, pin, save, close,
  }
})
