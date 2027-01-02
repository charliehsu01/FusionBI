<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import ToolParamForm from '@/components/common/ToolParamForm.vue'
import TableauQueryBuilder from './TableauQueryBuilder.vue'
import { argsFromParams, isParamNotice, looksLikeMissingParam, missingParams, toolParams, type ToolParam } from '@/utils/toolParams'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import { datasetFromCatalog, sourceKindIcon, sourceKindLabel } from '@/utils/catalog'
import { dataTabs, firstTab, groupByTab, tabOf, type DataTab } from '@/utils/dataTabs'
import { useCollapsed } from '@/utils/collapse'
import UploadDialog from '@/components/uploads/UploadDialog.vue'
import DataPathPicker from '@/components/common/DataPathPicker.vue'
import type { UploadedDataset } from '@/api/types'
import type { CatalogDataset, DatasetSpec, Json, ReportParameter, VisualResult, WidgetSpec } from '@/api/types'

/**
 * 建立報表的第一步：從既有的 MCP 資料來源挑選資料集。
 * mode = 'create'：新報表（含報表名稱）；mode = 'add'：在既有報表中加入更多資料集。
 */
/** guided：引導建立流程的第一步，選完資料接著填報告需求 */
const props = withDefaults(defineProps<{ mode?: 'create' | 'add'; guided?: boolean }>(), { mode: 'create', guided: false })
const emit = defineEmits<{ close: []; done: [] }>()
const app = useAppStore()
const report = useReportStore()
const router = useRouter()
const auth = useAuthStore()

interface ParamField { name: string; description?: string; type: string; required: boolean; value: string; asParameter: boolean }
interface Picked {
  d: CatalogDataset; name: string; params: ParamField[]; advanced: boolean; argsText: string
  /** Tableau 查詢建構器產生的參數（同一個資料來源可以加入多個） */
  customArgs?: Record<string, Json>
  label?: string
}

const title = ref(props.mode === 'create' ? '' : report.spec?.title ?? '')
const search = ref('')
const picked = ref<Record<string, Picked>>({})
const previewKey = ref<string>()
const preview = ref<VisualResult>()
const previewError = ref<string>()
const previewing = ref(false)
/** 預覽用的參數（每個資料集各自保留，勾選時也會帶進步驟二） */
const previewParams = ref<Record<string, ToolParam[]>>({})
/** 需要先填參數才能預覽（不是錯誤，只是提醒） */
const needParams = ref(false)
const currentParams = computed(() => (previewKey.value ? previewParams.value[previewKey.value] : undefined) ?? [])
const currentDataset = computed(() => app.catalog?.sources.flatMap(s => s.datasets).find(d => keyOf(d) === previewKey.value))
const step = ref<1 | 2>(1)
/** 每個資料集選的資料位置（沒有 = 自動），加入報表時一起帶過去 */
const dataPaths = ref<Record<string, string>>({})
const pickingPath = ref(false)
const previewArgs = ref<Record<string, Json>>({})
function applyPath(p: string | null) {
  pickingPath.value = false
  const k = previewKey.value
  if (!k) return
  const { [k]: _, ...rest } = dataPaths.value
  dataPaths.value = p ? { ...rest, [k]: p } : rest
  if (currentDataset.value) void showPreview(currentDataset.value)
}

onMounted(() => {
  if (!app.catalog) void app.loadCatalog()
  // 從資料窗格加入需要參數的資料集：預先勾選並顯示參數表單
  const pre = report.addDataPreselect
  report.addDataPreselect = undefined
  if (pre) {
    dataTab.value = tabOf(pre.source, pre)
    toggle(pre)
    void showPreview(pre)
  }
})

/** 例如「3 分鐘前」 */
function ago(iso: string): string {
  const min = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000))
  if (min < 1) return tr('剛剛')
  if (min < 60) return tr('{0} 分鐘前', min)
  if (min < 60 * 24) return tr('{0} 小時前', Math.round(min / 60))
  return tr('{0} 天前', Math.round(min / 1440))
}

const keyOf = (d: CatalogDataset) => `${d.source}|${d.key}`

const sourceFilter = ref('')
// 依資料來源折疊；搜尋或篩選時一律展開
const fold = useCollapsed('wizard')
const filteringList = computed(() => !!search.value.trim() || !!sourceFilter.value)
/** 這個來源已勾選幾個（收合時也看得到） */
const pickedIn = (s: { source?: string; sourceId: string }) =>
  Object.keys(picked.value).filter(k => k.startsWith(s.sourceId + '|')).length
// ── 頁籤：公司資料來源、自訂資料集、公開資料集、範例資料（和「工具」頁共用 utils/dataTabs） ──
const TABS = dataTabs()
const matches = (d: CatalogDataset, q: string) => !q || (d.name + d.key + (d.description ?? '') + d.fields.map(f => f.name).join(' ')).toLowerCase().includes(q)
const grouped = computed(() => {
  const q = search.value.trim().toLowerCase()
  return groupByTab(app.catalog, d => matches(d, q))
})
/** 每個頁籤有幾個資料集（搜尋時是符合的數量）、已選幾個 */
const tabCount = (t: DataTab) => grouped.value.filter(s => s.tab === t).reduce((n, s) => n + s.datasets.length, 0)
const tabPicked = (t: DataTab) => pickedList.value.filter(p => tabOf(p.d.source, p.d) === t).length
const dataTab = ref<DataTab | null>(null)
/** 還沒切換過：先看公司資料來源，沒有的話看第一個有資料的頁籤 */
const tab = computed<DataTab>({ get: () => dataTab.value ?? firstTab(grouped.value), set: v => { dataTab.value = v; sourceFilter.value = '' } })
const tabSources = computed(() => grouped.value.filter(s => s.tab === tab.value))
const sources = computed(() => tabSources.value
  .filter(s => !sourceFilter.value || s.sourceId === sourceFilter.value)
  .filter(s => !search.value.trim() || s.datasets.length > 0))
const noMatch = computed(() => (!!search.value.trim() || !!sourceFilter.value) && !sources.value.some(s => s.datasets.length))
/** 搜尋時目前頁籤沒有結果、其他頁籤有：提示去看 */
const elsewhere = computed(() => (search.value.trim() ? TABS.filter(t => t.id !== tab.value && tabCount(t.id) > 0) : []))

const pickedList = computed(() => Object.values(picked.value))
const pickedEntries = computed(() => Object.entries(picked.value))
const takenNames = computed(() => [...(report.spec?.datasets.map(x => x.name) ?? []), ...pickedList.value.map(p => p.name)])

/** Tableau 已發佈資料來源：用查詢建構器挑欄位，而不是整份預設查詢 */
const isTableauSource = (d?: CatalogDataset) => !!d && d.fetchTool === 'query-datasource' && d.fields.length > 0
const rightTab = ref<'builder' | 'preview'>('builder')
let customSeq = 0
function addCustom(d: CatalogDataset, e: { name: string; label: string; args: Record<string, Json> }) {
  picked.value = {
    ...picked.value,
    [`${keyOf(d)}#${++customSeq}`]: { d, name: e.name, params: [], advanced: false, argsText: '', customArgs: e.args, label: e.label },
  }
  app.notify('success', tr('已加入「{0}」，可以再調整欄位加入下一個', e.name))
}
/** 查詢建構器的日期篩選是否綁報表參數 */
const usesDateParams = (p: Picked) => JSON.stringify(p.customArgs ?? {}).includes('{{start_date}}')

function removePicked(key: string) {
  const { [key]: _, ...rest } = picked.value
  picked.value = rest
}

/** 依 inputSchema 產生參數表單；日期類參數預設轉成報表參數（使用者可在報表上調整區間） */
function paramFields(d: CatalogDataset): ParamField[] {
  const schema = (d.inputSchema ?? {}) as { properties?: Record<string, { type?: string; description?: string }>; required?: string[] }
  const props = schema.properties ?? {}
  const required = new Set(schema.required ?? [])
  // 開始 / from 類參數排前面
  const rank = (n: string) => (/start|from|begin|開始/i.test(n) ? 0 : /end|to|結束/i.test(n) ? 1 : 2)
  return Object.entries(props).sort((a, b) => rank(a[0]) - rank(b[0])).map(([name, p]) => {
    const def = d.defaultArgs?.[name]
    const isDate = /date|日期/i.test(name) || /YYYY-MM-DD/.test(p.description ?? '')
    return {
      name, description: p.description, type: p.type ?? 'string', required: required.has(name),
      value: def === undefined || def === null ? '' : typeof def === 'object' ? JSON.stringify(def) : String(def),
      asParameter: isDate,
    }
  })
}

/** 預覽時填過的值，勾選後直接帶到步驟二 */
function withPreviewValues(fields: ParamField[], k: string): ParamField[] {
  const filled = previewParams.value[k]
  if (!filled) return fields
  return fields.map(f => {
    const v = filled.find(p => p.name === f.name)?.value
    return v ? { ...f, value: v } : f
  })
}

function toggle(d: CatalogDataset) {
  const k = keyOf(d)
  if (picked.value[k]) {
    const { [k]: _, ...rest } = picked.value
    picked.value = rest
    return
  }
  const taken = [...(report.spec?.datasets.map(x => x.name) ?? []), ...pickedList.value.map(p => p.name)]
  const ds = datasetFromCatalog(d, taken)
  picked.value = {
    ...picked.value,
    [k]: { d, name: ds.name, params: withPreviewValues(paramFields(d), k), advanced: paramFields(d).length === 0 && Object.keys(d.defaultArgs ?? {}).length > 0, argsText: JSON.stringify(d.defaultArgs ?? {}, null, 2) },
  }
}

/** 點整列就勾選 / 取消，同時在右邊預覽這個資料集 */
function pickRow(d: CatalogDataset) {
  toggle(d)
  void showPreview(d)
}

async function showPreview(d: CatalogDataset) {
  const k = keyOf(d)
  previewKey.value = k
  // Tableau 資料來源預設打開查詢建構器，不直接撈整份資料
  if (isTableauSource(d) && rightTab.value === 'builder') { preview.value = undefined; previewError.value = undefined; needParams.value = false; return }
  preview.value = undefined
  previewError.value = undefined
  if (!previewParams.value[k]) previewParams.value = { ...previewParams.value, [k]: toolParams(d) }
  const params = previewParams.value[k]!
  // 必填參數還沒填：先請使用者填，不要直接呼叫 MCP 換來一個錯誤
  needParams.value = missingParams(params).length > 0
  if (needParams.value) return
  previewing.value = true
  try {
    previewArgs.value = argsFromParams(d.defaultArgs, params) as Record<string, Json>
    const r = await api.preview(d.source, d.fetchTool, previewArgs.value, 'SELECT * FROM data LIMIT 50', dataPaths.value[k])
    if (looksLikeMissingParam(r.result.error)) needParams.value = true
    else if (r.result.error) previewError.value = r.result.error
    else preview.value = r.result
  } catch (e) {
    const msg = errorMessage(e)
    if (looksLikeMissingParam(msg)) needParams.value = true
    else previewError.value = msg
  } finally {
    previewing.value = false
  }
}

const missingRequired = computed(() => pickedList.value.flatMap(p =>
  p.advanced ? [] : p.params.filter(f => f.required && !f.asParameter && !f.value.trim()).map(f => `${p.name}.${f.name}`)))

const badNames = computed(() => {
  const names = pickedList.value.map(p => p.name)
  const existing = report.spec?.datasets.map(d => d.name) ?? []
  return pickedList.value.filter(p => !/^[A-Za-z_][A-Za-z0-9_]{0,62}$/.test(p.name) || p.name.startsWith('__') ||
    names.filter(n => n === p.name).length > 1 || existing.includes(p.name)).map(p => p.name)
})

function parseValue(f: ParamField): Json {
  const v = f.value.trim()
  if (f.type === 'number' || f.type === 'integer') return v === '' ? null : Number(v)
  if (f.type === 'boolean') return v === 'true'
  if ((f.type === 'object' || f.type === 'array') && v) { try { return JSON.parse(v) } catch { return v } }
  return v
}

function finish() {
  if (!report.spec) return
  const params: ReportParameter[] = [...report.spec.parameters]
  const datasets: DatasetSpec[] = []

  for (const p of pickedList.value) {
    let args: Record<string, Json>
    if (p.customArgs) {
      args = JSON.parse(JSON.stringify(p.customArgs))
      // 查詢建構器的日期篩選綁報表參數時，補上開始 / 結束日期參數
      const text = JSON.stringify(args)
      for (const n of ['start_date', 'end_date']) {
        if (text.includes(`{{${n}}}`) && !params.some(x => x.name === n))
          params.push({ name: n, type: 'date', label: n === 'start_date' ? tr('開始日期') : tr('結束日期'), default: n === 'end_date' ? 'today' : 'year_start' })
      }
    } else if (p.advanced) {
      try { args = JSON.parse(p.argsText || '{}') } catch { app.notify('error', tr('「{0}」的參數 JSON 格式錯誤', p.name)); return }
    } else {
      args = { ...(p.d.defaultArgs ?? {}) }
      for (const f of p.params) {
        if (f.asParameter) {
          // 同名參數只建立一次，多個資料集共用（例如 start_date / end_date）
          if (!params.some(x => x.name === f.name)) {
            params.push({ name: f.name, type: 'date', label: f.name === 'start_date' ? tr('開始日期') : f.name === 'end_date' ? tr('結束日期') : f.name, default: f.value || (f.name.includes('end') ? 'today' : 'year_start') })
          }
          args[f.name] = `{{${f.name}}}`
        } else if (f.value.trim() !== '') {
          args[f.name] = parseValue(f)
        } else {
          delete args[f.name]
        }
      }
    }
    const dataPath = p.customArgs ? undefined : dataPaths.value[keyOf(p.d)]
    datasets.push({ name: p.name, source: p.d.source, tool: p.d.fetchTool, args, ...(dataPath ? { dataPath } : {}) })
  }

  report.spec.parameters = params
  report.spec.datasets.push(...datasets)
  if (props.mode === 'create' && title.value.trim()) report.spec.title = title.value.trim()
  report.columnsReset()
  app.notify('success', tr('已加入 {0} 個資料集：{1}', datasets.length, datasets.map(d => d.name).join('、')))
  report.pane = 'copilot'
  void report.run()
  emit('done')
}

function cancel() {
  emit('close')
  if (props.mode === 'create' && !report.spec?.datasets.length) {
    report.pendingPrompt = undefined
    void router.push({ name: 'home' })
  }
}

const previewWidget: WidgetSpec = { id: 'wizard-preview', type: 'table', title: '', sql: '', width: 12, height: 6 }

// 上傳自己的 CSV / Excel：匯入後自動勾選
const uploadOpen = ref(false)
async function onUploaded(ds: UploadedDataset) {
  uploadOpen.value = false
  await app.loadCatalog(true)
  const d = app.catalog?.sources.find(s => s.sourceId === 'uploads')?.datasets.find(x => x.key === ds.id)
  if (d) {
    dataTab.value = tabOf(d.source, d)
    if (!picked.value[keyOf(d)]) toggle(d)
    void showPreview(d)
  }
}
</script>

<template>
  <Modal :title="mode === 'create' ? tr('建立報表：選擇資料來源') : tr('加入資料集')" width="1080px" @close="cancel">
    <div v-if="guided" class="pending"><Icon name="sparkle" :size="14" /> {{ tr('第 1 步：先選要用的資料（MCP 資料集或上傳的檔案）。下一步填報告對象與目的，Copilot 會對照這些欄位建立{0}。', mode === 'create' ? tr('報表') : tr('這一頁')) }}</div>
    <div v-else-if="report.pendingPrompt && mode === 'create'" class="pending"><Icon name="sparkle" :size="14" /> {{ tr('選完資料後，Copilot 會依這個需求建立報表：「{0}」', report.pendingPrompt) }}</div>
    <div class="steps">
      <span :class="{ on: step === 1 }">{{ tr('① 選擇資料集') }}</span>
      <Icon name="chevronRight" :size="12" />
      <span :class="{ on: step === 2 }">{{ tr('② 設定參數') }}</span>
    </div>

    <!-- 步驟一：挑資料集 -->
    <div v-if="step === 1" class="pick">
      <div class="left">
        <label v-if="mode === 'create'" class="field"><span>{{ tr('報表名稱{0}', guided ? tr('（選填）') : '') }}</span><input v-model="title" :placeholder="guided ? tr('留空由 AI 依需求命名') : tr('例如：銷售與客戶分析')" /></label>
        <div class="dtabs" role="tablist" :aria-label="tr('資料集分類')">
          <button v-for="t in TABS" :key="t.id" role="tab" :aria-selected="tab === t.id" :class="{ on: tab === t.id }" :title="t.hint" @click="tab = t.id">
            {{ t.label }}<span class="n">{{ tabCount(t.id) }}</span><span v-if="tabPicked(t.id)" class="p">{{ tr('已選 {0}', tabPicked(t.id)) }}</span>
          </button>
        </div>
        <div class="search-row">
          <input v-model="search" :placeholder="tr('搜尋資料集或欄位名稱')" />
          <select v-if="tabSources.length > 1" v-model="sourceFilter" class="src-filter" :title="tr('只看某個資料來源')">
            <option value="">{{ tr('全部來源') }}</option>
            <option v-for="s in tabSources" :key="s.sourceId" :value="s.sourceId">{{ s.sourceName }}</option>
          </select>
          <button class="btn sm" :disabled="app.catalogLoading" :title="tr('重新讀取 MCP 目錄')" @click="app.loadCatalog(true)"><Icon name="refresh" :size="12" /></button>
          <button class="btn sm" :title="tr('上傳自己的 CSV / Excel 當資料集')" @click="uploadOpen = true"><Icon name="upload" :size="12" /> {{ tr('上傳檔案') }}</button>
        </div>
        <UploadDialog v-if="uploadOpen" @close="uploadOpen = false" @done="onUploaded" />
        <div v-if="app.catalogLoading" class="muted small"><span class="spinner sm" /> {{ tr('正在讀取各個 MCP 資料來源…') }}</div>
        <ErrorHint v-if="app.catalogError" :error="app.catalogError" compact />
        <div v-if="app.catalog && !app.catalog.sources.length" class="empty">
          {{ tr('尚未設定任何資料來源。') }}
          <a v-if="auth.isAdmin" href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'sources' } })">{{ tr('前往設定新增 MCP 連線') }}</a>
          <template v-else>{{ tr('資料來源由系統管理員設定，請聯絡管理員新增。') }}</template>
        </div>

        <div v-if="noMatch" class="muted small">{{ tr('沒有符合的資料集。') }}<a href="#" @click.prevent="search = ''; sourceFilter = ''">{{ tr('清除篩選') }}</a>
          <template v-if="elsewhere.length"> {{ tr('其他分類有符合的：') }}<a v-for="t in elsewhere" :key="t.id" href="#" class="elsewhere" @click.prevent="tab = t.id">{{ t.label }}（{{ tabCount(t.id) }}）</a></template>
        </div>
        <div v-else-if="app.catalog && !tabSources.length" class="muted small tab-empty">
          <template v-if="tab === 'company'">{{ auth.isAdmin ? tr('還沒有公司的資料來源，到「設定 → 資料來源」新增連線。') : tr('你還沒有可以使用的公司資料來源，請系統管理員或工具管理員開放權限。') }}</template>
          <template v-else-if="tab === 'custom'">{{ tr('還沒有自訂資料集。按上方的「上傳檔案」上傳 CSV / Excel。') }}</template>
          <template v-else-if="tab === 'public'">{{ tr('還沒有公開資料集。') }}</template>
          <template v-else>{{ tr('沒有範例資料。') }}</template>
        </div>
        <div class="list">
          <div v-for="s in sources" :key="s.sourceId" class="src">
            <div class="src-head" role="button" tabindex="0" :aria-expanded="fold.isOpen(s.sourceId, filteringList)" @click="fold.toggle(s.sourceId)" @keydown.enter.prevent="fold.toggle(s.sourceId)" @keydown.space.prevent="fold.toggle(s.sourceId)"><Icon :name="fold.isOpen(s.sourceId, filteringList) ? 'chevronDown' : 'chevronRight'" :size="12" class="chev" /><Icon :name="sourceKindIcon(s.kind, s.sourceId)" :size="16" /><b>{{ s.sourceName }}</b><span class="src-count">{{ s.datasets.length }}</span><span v-if="pickedIn(s) > 0" class="src-picked">{{ tr('已選 {0}', pickedIn(s)) }}</span><span class="tag">{{ sourceKindLabel(s.kind, s.sourceId) }}</span><span v-if="s.fetchedAt && !s.loading" class="muted small fetched" :title="tr('資料集清單有快取，按上方重新整理可立即更新')">{{ tr('{0}更新', ago(s.fetchedAt)) }}</span></div>
            <template v-if="fold.isOpen(s.sourceId, filteringList)">
            <div v-if="s.loading" class="muted small"><span class="spinner sm" /> {{ s.datasets.length ? tr('正在更新資料集清單…') : tr('正在讀取資料集（第一次會比較久，讀完會自動出現）…') }}</div>
            <ErrorHint v-else-if="s.error" :error="s.error" compact />
            <template v-for="(d, i) in s.datasets" :key="d.key">
            <div v-if="d.group && d.group !== s.datasets[i - 1]?.group" class="grp">{{ tr(d.group) }}</div>
            <div class="ds" :class="{ on: !!picked[keyOf(d)] || pickedEntries.some(([k]) => k.startsWith(keyOf(d) + '#')), focus: previewKey === keyOf(d) }" role="checkbox" tabindex="0" :aria-checked="!!picked[keyOf(d)]" @click="pickRow(d)" @keydown.enter.prevent="pickRow(d)" @keydown.space.prevent="pickRow(d)">
              <input type="checkbox" tabindex="-1" :checked="!!picked[keyOf(d)]" @click.stop="pickRow(d)" />
              <div class="info">
                <div class="name">{{ d.name }}</div>
                <div class="muted small desc">{{ d.description || d.fetchTool }}</div>
                <div class="muted small">{{ d.fields.length ? tr('{0} 個欄位', d.fields.length) : isParamNotice(d.error) ? tr('需要填參數，預覽時可以填寫') : tr('欄位未知') }}{{ d.error && !isParamNotice(d.error) ? ' · ⚠ ' + d.error : '' }}{{ isTableauSource(d) ? tr(' · 可用查詢建構器拆成多個資料集') : '' }}</div>
              </div>
            </div>
            </template>
            </template>
          </div>
        </div>
      </div>

      <div class="right">
        <template v-if="previewKey && isTableauSource(currentDataset)">
          <div class="rtabs">
            <button :class="{ on: rightTab === 'builder' }" @click="rightTab = 'builder'">{{ tr('查詢建構器') }}</button>
            <button :class="{ on: rightTab === 'preview' }" @click="rightTab = 'preview'; currentDataset && showPreview(currentDataset)">{{ tr('預覽預設查詢') }}</button>
          </div>
          <TableauQueryBuilder v-if="rightTab === 'builder'" :dataset="currentDataset!" :taken-names="takenNames" @add="e => addCustom(currentDataset!, e)" />
        </template>
        <template v-if="previewKey && (!isTableauSource(currentDataset) || rightTab === 'preview')">
          <div class="muted small">{{ tr('預覽（前 50 列）') }}</div>
          <div v-if="needParams || currentParams.length" class="need" :class="{ on: needParams }">
            <div v-if="needParams" class="need-title"><Icon name="info" :size="14" /> {{ tr('這個資料集需要先填參數才能預覽') }}</div>
            <div v-if="needParams" class="muted small">{{ tr('填好下面標示「必填」的欄位後按「預覽」。勾選這個資料集後，填過的值會帶到下一步；日期也可以在下一步設成報表參數，讓看報表的人自己調整。') }}</div>
            <ToolParamForm :params="currentParams" :highlight-missing="needParams" @submit="currentDataset && showPreview(currentDataset)" />
            <div class="need-actions">
              <button class="btn sm primary" :disabled="previewing || !currentDataset" @click="currentDataset && showPreview(currentDataset)"><Icon name="play" :size="11" /> {{ tr('預覽') }}</button>
              <button v-if="currentDataset && !picked[previewKey]" class="btn sm" @click="toggle(currentDataset)"><Icon name="plus" :size="11" /> {{ tr('勾選這個資料集') }}</button>
            </div>
          </div>
          <div v-if="previewing" class="muted small"><span class="spinner sm" /> {{ tr('取資料中…') }}</div>
          <ErrorHint v-else-if="previewError" :error="previewError" />
          <div v-if="!previewing && currentDataset && currentDataset.source !== 'uploads' && (preview || previewError)" class="muted small path-line">
            <Icon name="folder" :size="12" /> {{ tr('資料位置：') }}<code v-if="dataPaths[previewKey]">{{ dataPaths[previewKey] }}</code><span v-else>{{ tr('自動') }}</span>
            <button class="link small" @click="pickingPath = true">{{ tr('變更') }}</button>
            <span>{{ tr('（回傳裡有好幾組資料、自動拿錯時才需要改）') }}</span>
          </div>
          <div v-if="!previewing && !previewError && preview" class="grid-wrap"><TableVisual :widget="previewWidget" :result="preview" /></div>
        </template>
        <div v-else class="hint">
          <Icon name="data" :size="40" />
          <p>{{ tr('勾選要放進報表的資料集（可以跨多個 MCP 來源）。') }}<br />{{ tr('點一下資料集名稱可以先預覽資料。') }}</p>
          <p v-if="!auth.isAdmin" class="small">{{ tr('清單中是系統管理員已設定好的資料來源連線。') }}</p>
        </div>
        <div class="picked">
          <b class="small">{{ tr('已選擇 {0} 個', pickedList.length) }}</b>
          <span v-for="[k, p] in pickedEntries" :key="k" class="chip" :title="p.label">{{ p.customArgs ? p.name : p.d.name }} <button @click="removePicked(k)"><Icon name="close" :size="10" /></button></span>
        </div>
      </div>
    </div>

    <!-- 步驟二：設定名稱與參數 -->
    <div v-else class="config">
      <p class="muted small">{{ tr('每個資料集會成為報表中的一張資料表。日期類參數預設會變成報表參數（例如開始 / 結束日期），之後可以在「篩選」窗格調整。') }}</p>
      <div v-for="[k, p] in pickedEntries" :key="k" class="cfg">
        <div class="cfg-head">
          <Icon :name="sourceKindIcon(app.catalog?.sources.find(s => s.sourceId === p.d.source)?.kind ?? 'mock', p.d.source)" :size="14" />
          <b>{{ p.d.name }}</b>
          <span class="muted small">{{ app.sourceName(p.d.source) }} · tool <code>{{ p.d.fetchTool }}</code></span>
        </div>
        <label class="field"><span>{{ tr('報表中的資料表名稱（英文、數字、底線）') }}</span>
          <input v-model="p.name" :class="{ bad: badNames.includes(p.name) }" />
        </label>

        <div v-if="p.customArgs" class="muted small">
          {{ tr('Tableau 查詢：{0}{1}', p.label, usesDateParams(p) ? tr('（日期依報表的開始 / 結束日期篩選）') : '') }}
        </div>
        <template v-else-if="!p.advanced">
          <div v-if="!p.params.length" class="muted small">{{ tr('這個資料集不需要參數。') }}</div>
          <div v-for="f in p.params" :key="f.name" class="param">
            <div class="pname"><code>{{ f.name }}</code><span v-if="f.required" class="req">{{ tr('必填') }}</span></div>
            <label class="as"><input v-model="f.asParameter" type="checkbox" /> {{ tr('做成報表參數') }}</label>
            <input v-model="f.value" :placeholder="f.asParameter ? tr('預設值（例如 2026-01-01 或 year_start）') : f.description ?? tr('值')" :type="f.type === 'number' || f.type === 'integer' ? 'number' : 'text'" />
            <div class="muted small desc">{{ f.description }}</div>
          </div>
        </template>
        <label v-else class="field"><span>{{ tr('tool 參數（JSON）') }}</span>
          <textarea v-model="p.argsText" class="code" rows="6" spellcheck="false" />
        </label>
        <button v-if="!p.customArgs" class="link small" @click="p.advanced = !p.advanced">{{ p.advanced ? tr('改用表單') : tr('進階：直接編輯 JSON 參數') }}</button>
        <div v-if="p.d.fetchHint && p.advanced" class="muted small hint2">{{ p.d.fetchHint }}</div>
      </div>
      <div v-if="missingRequired.length" class="err small">{{ tr('尚未填寫必填參數：{0}', missingRequired.join('、')) }}</div>
      <div v-if="badNames.length" class="err small">{{ tr('資料表名稱不合法或重複：{0}', badNames.join('、')) }}</div>
    </div>

    <template #footer>
      <button v-if="step === 2" class="btn" @click="step = 1"><Icon name="left" :size="12" /> {{ tr('上一步') }}</button>
      <div class="spacer" />
      <button class="btn" @click="cancel">{{ tr('取消') }}</button>
      <button v-if="step === 1" class="btn primary" :disabled="!pickedList.length" @click="step = 2">{{ tr('下一步') }} <Icon name="right" :size="12" /></button>
      <button v-else class="btn primary" :disabled="!!missingRequired.length || !!badNames.length" @click="finish">
        <template v-if="guided">{{ tr('下一步：描述報告需求') }} <Icon name="right" :size="12" /></template>
        <template v-else>{{ mode === 'create' ? (report.pendingPrompt ? tr('建立並交給 Copilot') : tr('建立報表')) : tr('加入') }}</template>
      </button>
    </template>
    <DataPathPicker v-if="pickingPath && currentDataset" :source="currentDataset.source" :tool="currentDataset.fetchTool" :args="previewArgs"
                    :model-value="previewKey ? dataPaths[previewKey] : null" :title="tr('選擇「{0}」的資料位置', currentDataset.name)"
                    @close="pickingPath = false" @apply="applyPath" />
  </Modal>
</template>

<style scoped>
.path-line { display: flex; align-items: center; gap: 4px; margin: 2px 0 6px; }
.pending { background: #F3F0FF; color: #5B3FD6; font-size: 12px; padding: 8px 10px; margin-bottom: 10px; display: flex; gap: 6px; align-items: center; }
.steps { display: flex; align-items: center; gap: 8px; font-size: 12px; color: var(--fg-3); margin-bottom: 12px; }
.steps .on { color: var(--fg-1); font-weight: 600; }
.pick { display: grid; grid-template-columns: 1.1fr 1fr; gap: 16px; height: calc(60 * var(--vh, 1vh)); }
.left, .right { display: flex; flex-direction: column; gap: 8px; min-height: 0; }
.dtabs { display: flex; gap: 2px; border-bottom: 1px solid var(--line); margin-bottom: 8px; overflow-x: auto; }
.dtabs button { border: none; background: none; font: inherit; font-size: 13px; padding: 7px 10px; cursor: pointer; color: var(--fg-2); border-bottom: 2px solid transparent; margin-bottom: -1px; display: inline-flex; align-items: center; gap: 5px; white-space: nowrap; }
.dtabs button:hover { color: var(--fg); }
.dtabs button.on { color: var(--fg); font-weight: 600; border-bottom-color: #F2C811; }
.dtabs button:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.dtabs .n { font-size: 11px; font-weight: 600; background: #F3F2F1; color: var(--fg-2); border-radius: 9px; padding: 0 6px; line-height: 17px; }
.dtabs button.on .n { background: #252423; color: #fff; }
.dtabs .p { font-size: 11px; color: #0B5A08; font-weight: 600; }
.elsewhere { margin-left: 6px; }
.tab-empty { padding: 12px 4px; line-height: 1.6; }
.search-row { display: flex; gap: 6px; }
.search-row input { flex: 1; }
.search-row .src-filter { width: 140px; flex: none; }
.list { flex: 1; overflow-y: auto; border: 1px solid var(--line); }
.src-head { display: flex; align-items: center; gap: 8px; padding: 8px 10px; background: #FAF9F8; border-bottom: 1px solid var(--line); font-size: 13px; position: sticky; top: 0; cursor: pointer; user-select: none; }
.src-head:hover { background: #F3F2F1; }
.src-head:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.src-head .chev { color: var(--fg-3); flex: none; }
.src-count { font-size: 12px; color: var(--fg-3); background: #EDEBE9; border-radius: 8px; padding: 0 6px; }
.src-picked { font-size: 12px; color: #0F6CBD; background: #EBF3FC; border-radius: 8px; padding: 0 6px; }
.tag { font-size: 11px; background: #EDEBE9; padding: 1px 6px; border-radius: 8px; color: var(--fg-2); }
.ds { display: flex; gap: 10px; align-items: flex-start; padding: 8px 12px; border-bottom: 1px solid #F3F2F1; cursor: pointer; }
.ds:hover { background: #F3F2F1; }
.ds.on { background: #EFF6FC; }
.ds.focus { box-shadow: inset 3px 0 0 var(--brand); }
.ds:focus-visible { outline: 2px solid #0F6CBD; outline-offset: -2px; }
.ds input { margin-top: 3px; }
.info { min-width: 0; }
.name { font-size: 13px; font-weight: 600; }
.desc { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 440px; }
.pad { padding: 6px 12px; }
.grid-wrap { flex: 1; min-height: 0; display: flex; border: 1px solid var(--line); }
.hint { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; color: var(--fg-3); text-align: center; font-size: 13px; line-height: 1.7; }
.picked { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; border-top: 1px solid var(--line); padding-top: 8px; }
.chip { background: #252423; color: #fff; font-size: 12px; padding: 2px 4px 2px 10px; border-radius: 12px; display: flex; align-items: center; gap: 4px; }
.chip button { border: none; background: none; color: #fff; cursor: pointer; display: flex; padding: 2px; }
.config { max-height: calc(62 * var(--vh, 1vh)); overflow-y: auto; display: flex; flex-direction: column; gap: 10px; }
.cfg { border: 1px solid var(--line); padding: 12px; }
.cfg-head { display: flex; align-items: center; gap: 8px; margin-bottom: 8px; }
.param { display: grid; grid-template-columns: 180px 130px 1fr; gap: 8px; align-items: center; padding: 4px 0; border-top: 1px dashed #EDEBE9; }
.param .desc { grid-column: 1 / -1; white-space: normal; max-width: none; }
.pname { display: flex; align-items: center; gap: 6px; }
.req { font-size: 11px; background: #FDE7E9; color: #A4262C; padding: 0 6px; border-radius: 8px; }
.as { display: flex; align-items: center; gap: 4px; font-size: 12px; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0; margin-top: 6px; }
.hint2 { margin-top: 6px; line-height: 1.6; }
.bad { border-color: var(--danger) !important; }
.err { color: var(--danger); white-space: pre-wrap; }
.empty { padding: 16px; font-size: 13px; }
.spacer { flex: 1; }
.fetched { margin-left: auto; }
.need { border: 1px solid var(--line); padding: 10px 12px; display: grid; gap: 8px; background: #FAF9F8; }
.need.on { background: #EFF6FC; border-color: #C7E0F4; }
.need-title { display: flex; align-items: center; gap: 6px; font-weight: 600; font-size: 13px; color: #005A9E; }
.need-actions { display: flex; gap: 8px; }
.grp { font-size: 12px; font-weight: 600; color: var(--fg-2); padding: 6px 4px 2px; border-bottom: 1px solid var(--line); margin-top: 4px; }
.rtabs { display: flex; gap: 0; border-bottom: 1px solid var(--line); }
.rtabs button { border: 0; background: none; padding: 6px 12px; font: inherit; font-size: 12px; cursor: pointer; border-bottom: 2px solid transparent; }
.rtabs button.on { border-bottom-color: var(--accent); font-weight: 600; }
</style>
