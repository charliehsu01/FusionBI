<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import ToolParamForm from '@/components/common/ToolParamForm.vue'
import { argsFromParams, looksLikeMissingParam, missingParams, toolParams, type ToolParam } from '@/utils/toolParams'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import { kindIcon } from '@/utils/catalog'
import { dataTabs, firstTab, groupByTab, tabOf, TAB_ORDER, type DataTab } from '@/utils/dataTabs'
import { useCollapsed } from '@/utils/collapse'
import type { CatalogDataset, QueryResponse, UploadedDataset, UploadInfo, WidgetSpec } from '@/api/types'
import UploadDialog from '@/components/uploads/UploadDialog.vue'
import DatabaseDatasetDialog from '@/components/uploads/DatabaseDatasetDialog.vue'
import DataPathPicker from '@/components/common/DataPathPicker.vue'
import UploadSettingsDialog from '@/components/uploads/UploadSettingsDialog.vue'

const app = useAppStore()
const current = ref<CatalogDataset>()
const fold = useCollapsed('tools')
const argsText = ref('{}')
const sql = ref('SELECT * FROM data LIMIT 500')
const response = ref<QueryResponse>()
const error = ref<string>()
const loading = ref(false)
const search = ref('')
const auth = useAuthStore()
const params = ref<ToolParam[]>([])
/** 進階模式：直接編輯 JSON */
const advanced = ref(false)
/** 需要先填參數（提醒，不是錯誤） */
const needParams = ref(false)
/** 資料位置（null = 自動）與選擇器 */
const dataPath = ref<string | null>(null)
const picking = ref(false)
const lastArgs = ref<Record<string, unknown>>({})
function applyPath(p: string | null) {
  picking.value = false
  if (p === dataPath.value) return
  dataPath.value = p
  void run()
}

// ── 自訂資料集（上傳的 CSV / Excel） ──
const uploads = ref<Record<string, UploadInfo>>({})
const uploading = ref<{ target?: UploadedDataset } | null>(null)
const editingUpload = ref<UploadedDataset>()
const connecting = ref<{ target?: UploadedDataset } | null>(null)
const currentUpload = computed(() => (current.value?.source === 'uploads' ? uploads.value[current.value.key] : undefined))
async function loadUploads() {
  try { uploads.value = Object.fromEntries((await api.uploads()).items.map(i => [i.dataset.id, i])) } catch { /* 清單讀不到不影響其他資料來源 */ }
}
/** 上傳或修改後：重新讀目錄並選取那個資料集 */
async function afterUpload(ds: UploadedDataset) {
  uploading.value = null
  editingUpload.value = undefined
  connecting.value = null
  await Promise.all([app.loadCatalog(true), loadUploads()])
  const d = app.catalog?.sources.find(s => s.sourceId === 'uploads')?.datasets.find(x => x.key === ds.id)
  if (d) select(d)
  app.notify('success', tr('已更新「{0}」', ds.name))
}
async function removeUpload(u: UploadedDataset) {
  if (!confirm(tr('刪除自訂資料集「{0}」？\n\n用到它的報表會顯示「找不到資料集」，刪除後無法復原。', u.name))) return
  try {
    await api.uploadDelete(u.id)
    current.value = undefined
    await Promise.all([app.loadCatalog(true), loadUploads()])
    app.notify('success', tr('已刪除「{0}」', u.name))
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}
const visibilityLabel = (u: UploadedDataset) =>
  u.visibility === 'everyone' ? tr('公開資料集') : u.visibility === 'shared' ? tr('分享給 {0} 人', u.sharedWith.length) : tr('只有自己')
const mb = (b: number) => (b < 1024 * 1024 ? Math.max(1, Math.round(b / 1024)) + ' KB' : (b / 1024 / 1024).toFixed(1) + ' MB')

onMounted(() => {
  if (!app.catalog) void app.loadCatalog()
  void loadUploads()
})

// 篩選：關鍵字（名稱、說明、欄位）＋資料來源
const sourceFilter = ref('')
const matches = (d: CatalogDataset, q: string) =>
  (d.name + ' ' + d.key + ' ' + d.fetchTool + ' ' + (d.description ?? '') + ' ' + d.fields.map(f => f.name + ' ' + (f.description ?? '')).join(' ')).toLowerCase().includes(q)
// 頁籤：公司資料來源、自訂資料集、公開資料集、範例資料（和「加入資料集」共用 utils/dataTabs）
const TABS = dataTabs()
const grouped = computed(() => {
  const q = search.value.trim().toLowerCase()
  return groupByTab(app.catalog, d => !q || matches(d, q))
})
const readTab = (): DataTab | null => { try { const v = localStorage.getItem('fb.toolsTab'); return (TAB_ORDER as string[]).includes(v ?? '') ? v as DataTab : null } catch { return null } }
const pickedTab = ref<DataTab | null>(readTab())
const tab = computed<DataTab>({
  get: () => pickedTab.value ?? firstTab(grouped.value),
  set: v => { pickedTab.value = v; sourceFilter.value = ''; try { localStorage.setItem('fb.toolsTab', v) } catch { /* 無痕模式：不記住 */ } },
})
const tabCount = (t: DataTab) => grouped.value.filter(s => s.tab === t).reduce((n, s) => n + s.datasets.length, 0)
const tabSources = computed(() => grouped.value.filter(s => s.tab === tab.value))
const sources = computed(() => tabSources.value
  .filter(s => !sourceFilter.value || s.sourceId === sourceFilter.value)
  .filter(s => !search.value.trim() || s.datasets.length > 0))
const filtering = computed(() => !!search.value.trim() || !!sourceFilter.value)
const matchCount = computed(() => sources.value.reduce((n, s) => n + s.datasets.length, 0))
/** 搜尋時目前頁籤沒有結果、其他頁籤有：提示去看 */
const elsewhere = computed(() => (search.value.trim() ? TABS.filter(t => t.id !== tab.value && tabCount(t.id) > 0) : []))

const typeLabel = (t?: string) => {
  const k = (t ?? '').toLowerCase()
  if (!k) return '—'
  if (/int|double|float|decimal|number|numeric|real/.test(k)) return tr('數字')
  if (/date|time/.test(k)) return tr('日期時間')
  if (/bool/.test(k)) return tr('是非')
  if (/char|text|string/.test(k)) return tr('文字')
  return t
}

const tableWidget: WidgetSpec = { id: 'preview', type: 'table', title: '', sql: '', width: 12, height: 8 }

function select(d: CatalogDataset) {
  if (tabOf(d.source, d) !== tab.value) tab.value = tabOf(d.source, d)
  current.value = d
  params.value = toolParams(d)
  advanced.value = false
  argsText.value = JSON.stringify(d.defaultArgs ?? {}, null, 2)
  sql.value = 'SELECT * FROM data LIMIT 500'
  dataPath.value = null
  response.value = undefined
  error.value = undefined
  // 不自動執行：先看結構（欄位、參數），使用者按「執行」才去取資料
}

/** 表單 ↔ JSON 切換時同步內容 */
function toggleAdvanced() {
  if (!current.value) return
  if (!advanced.value) {
    argsText.value = JSON.stringify(argsFromParams(current.value.defaultArgs, params.value), null, 2)
  } else {
    try { params.value = toolParams(current.value, JSON.parse(argsText.value || '{}')) } catch { /* JSON 有誤就保留原表單 */ }
  }
  advanced.value = !advanced.value
}

async function run() {
  if (!current.value) return
  error.value = undefined
  let args: Record<string, unknown>
  if (advanced.value) {
    try { args = JSON.parse(argsText.value || '{}') } catch { error.value = tr('tool 參數的 JSON 格式錯誤'); return }
    needParams.value = false
  } else {
    // 必填參數還沒填：先提醒，不呼叫 MCP
    needParams.value = missingParams(params.value).length > 0
    if (needParams.value) { response.value = undefined; return }
    args = argsFromParams(current.value.defaultArgs, params.value)
  }
  loading.value = true
  try {
    lastArgs.value = args
    response.value = await api.preview(current.value.source, current.value.fetchTool, args as never, sql.value, dataPath.value)
    const err = response.value.result.error
    if (looksLikeMissingParam(err ?? undefined)) { needParams.value = true; response.value = undefined }
    else if (err) error.value = err
  } catch (e) {
    const msg = errorMessage(e)
    if (looksLikeMissingParam(msg)) needParams.value = true
    else error.value = msg
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="data-view">
    <aside class="tree">
      <div class="tree-head">
        <b>{{ tr('資料來源') }}</b>
        <span class="head-tools">
          <button class="btn sm" :title="tr('上傳 CSV / Excel，建立自訂資料集')" @click="uploading = {}"><Icon name="upload" :size="12" /> {{ tr('上傳') }}</button>
          <button class="btn-icon sm" :title="tr('重新整理')" :disabled="app.catalogLoading" @click="app.loadCatalog(true)"><Icon name="refresh" :size="13" /></button>
        </span>
      </div>
      <div class="ttabs" role="tablist" :aria-label="tr('資料集分類')">
        <button v-for="t in TABS" :key="t.id" role="tab" :aria-selected="tab === t.id" :class="{ on: tab === t.id }" :title="t.hint" @click="tab = t.id">
          <span class="tl">{{ t.label }}</span><span class="n">{{ tabCount(t.id) }}</span>
        </button>
      </div>
      <div class="filters">
        <input v-model="search" :placeholder="tr('搜尋工具、說明或欄位')" class="search" />
        <select v-if="tabSources.length > 1" v-model="sourceFilter" class="src-filter" :title="tr('只看某個資料來源')">
          <option value="">{{ tr('全部資料來源') }}</option>
          <option v-for="s in tabSources" :key="s.sourceId" :value="s.sourceId">{{ s.sourceName }}（{{ s.datasets.length }}）</option>
        </select>
        <div v-if="filtering" class="muted small count">{{ tr('符合 {0} 個', matchCount) }} <a href="#" @click.prevent="search = ''; sourceFilter = ''">{{ tr('清除') }}</a></div>
      </div>
      <div v-if="app.catalogLoading" class="muted small pad"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
      <div v-if="sources.length > 1 && !filtering" class="fold-all small">
        <a href="#" @click.prevent="fold.setAll(sources.map(x => x.sourceId), fold.allClosed(sources.map(x => x.sourceId)))">{{ fold.allClosed(sources.map(x => x.sourceId)) ? tr('全部展開') : tr('全部收合') }}</a>
      </div>
      <div v-for="s in sources" :key="s.sourceId" class="group">
        <button class="src" :aria-expanded="fold.isOpen(s.sourceId, filtering)" @click="fold.toggle(s.sourceId)">
          <Icon :name="fold.isOpen(s.sourceId, filtering) ? 'chevronDown' : 'chevronRight'" :size="12" class="chev" />
          <Icon :name="kindIcon[s.kind]" :size="14" /> <span class="src-name">{{ s.sourceName }}</span>
          <span class="src-count">{{ s.datasets.length }}</span>
        </button>
        <template v-if="fold.isOpen(s.sourceId, filtering)">
        <div v-if="s.loading" class="muted small"><span class="spinner sm" /> {{ s.datasets.length ? tr('正在更新資料集清單…') : tr('正在讀取資料集（第一次會比較久，讀完會自動出現）…') }}</div>
            <ErrorHint v-else-if="s.error" :error="s.error" compact />
        <template v-for="(d, i) in s.datasets" :key="d.key">
          <div v-if="d.group && d.group !== s.datasets[i - 1]?.group" class="sub">{{ tr(d.group) }}</div>
          <div class="item" :class="{ on: current === d }" :title="d.description" @click="select(d)">
            <Icon :name="s.sourceId === 'uploads' ? 'table' : 'tool'" :size="13" /> {{ d.name }}
          </div>
        </template>
        <div v-if="s.sourceId === 'uploads' && !s.datasets.length" class="muted small pad">
          {{ tr('還沒有自訂資料集。') }}<a href="#" @click.prevent="uploading = {}">{{ tr('上傳 CSV / Excel') }}</a>
        </div>
        </template>
      </div>
      <div v-if="filtering && !matchCount" class="muted small pad">{{ tr('沒有符合的工具。') }}
        <template v-if="elsewhere.length"><br />{{ tr('其他分類有符合的：') }}<a v-for="t in elsewhere" :key="t.id" href="#" class="elsewhere" @click.prevent="tab = t.id">{{ t.label }}（{{ tabCount(t.id) }}）</a></template>
      </div>
      <div v-else-if="app.catalog && !filtering && !tabSources.length" class="muted small pad">
        <template v-if="tab === 'company'">{{ auth.isAdmin ? tr('還沒有公司的資料來源，到「設定 → 資料來源」新增連線。') : tr('你還沒有可以使用的公司資料來源，請系統管理員或工具管理員開放權限。') }}</template>
        <template v-else-if="tab === 'custom'">{{ tr('還沒有自訂資料集。') }}<a href="#" @click.prevent="uploading = {}">{{ tr('上傳 CSV / Excel') }}</a></template>
        <template v-else-if="tab === 'public'">{{ tr('還沒有公開資料集。') }}</template>
        <template v-else>{{ tr('沒有範例資料。') }}</template>
      </div>
      <p v-if="!auth.canManageAccess" class="muted small pad role-hint">{{ tr('看不到需要的工具？工具依角色開放，請工具管理員把它加到你的角色。') }}</p>
    </aside>

    <main v-if="current" class="main">
      <div class="title">
        <h1>{{ current.name }}</h1>
        <span class="muted small">{{ app.sourceName(current.source) }} · tool <code>{{ current.fetchTool }}</code></span>
      </div>
      <p v-if="current.description" class="muted small desc">{{ current.description }}</p>
      <div v-if="currentUpload" class="upload-bar">
        <span><Icon name="user" :size="12" /> {{ currentUpload.dataset.ownerName }}</span>
        <span class="badge" :class="currentUpload.dataset.visibility">{{ visibilityLabel(currentUpload.dataset) }}</span>
        <span v-if="currentUpload.dataset.database" class="muted">{{ tr('資料庫連線（即時查詢）· 上次 {0} 列 · 更新於 {1}', currentUpload.dataset.rowCount.toLocaleString(), new Date(currentUpload.dataset.updatedAt).toLocaleString(dateLocale, { hour12: false })) }}</span>
        <span v-else class="muted">{{ tr('{0} 列 · {1}{2} · {3} · 更新於 {4}', currentUpload.dataset.rowCount.toLocaleString(), currentUpload.dataset.fileName, currentUpload.dataset.sheet ? `（${currentUpload.dataset.sheet}）` : '', mb(currentUpload.dataset.sourceBytes), new Date(currentUpload.dataset.updatedAt).toLocaleString(dateLocale, { hour12: false })) }}</span>
        <span class="spacer" />
        <template v-if="currentUpload.canEdit">
          <button class="btn sm" @click="editingUpload = currentUpload.dataset"><Icon name="share" :size="12" /> {{ tr('設定與分享') }}</button>
          <button v-if="currentUpload.dataset.database" class="btn sm" @click="connecting = { target: currentUpload.dataset }"><Icon name="database" :size="12" /> {{ tr('修改連線') }}</button>
          <button v-else class="btn sm" @click="uploading = { target: currentUpload.dataset }"><Icon name="upload" :size="12" /> {{ tr('更新資料') }}</button>
          <button class="btn sm danger" @click="removeUpload(currentUpload.dataset)"><Icon name="trash" :size="12" /> {{ tr('刪除') }}</button>
        </template>
        <span v-else class="muted small">{{ tr('別人分享給你的資料集，只能使用、不能修改') }}</span>
      </div>
      <div class="query">
        <div class="field params">
          <span class="ptitle">
            {{ tr('tool 參數') }}
            <button v-if="params.length || advanced" class="link small" @click="toggleAdvanced">{{ advanced ? tr('改用表單') : tr('進階：編輯 JSON') }}</button>
          </span>
          <textarea v-if="advanced" v-model="argsText" class="code" rows="5" spellcheck="false" />
          <ToolParamForm v-else-if="params.length" :params="params" :highlight-missing="needParams" @submit="run" />
          <div v-else class="muted small">{{ tr('這個資料集不需要參數。') }}</div>
        </div>
        <label class="field">
          <span>{{ tr('在取回的資料（資料表') }} <code>data</code>{{ tr('）上執行 SQL') }}</span>
          <textarea v-model="sql" class="code" rows="5" spellcheck="false" @keydown.ctrl.enter="run" @keydown.meta.enter="run" />
        </label>
        <button class="btn primary" :disabled="loading" @click="run"><Icon name="play" :size="12" /> {{ tr('執行') }}</button>
      </div>
      <div v-if="current.fetchHint && advanced" class="hint small"><Icon name="info" :size="12" /> {{ current.fetchHint }}</div>
      <div v-if="needParams" class="need"><Icon name="info" :size="14" />
        <span>{{ tr('這個資料集需要先填參數：') }}<b>{{ missingParams(params).map(p => p.name).join('、') || tr('請看 MCP 的要求') }}</b>{{ tr('。填好上方標示「必填」的欄位後按「執行」。') }}</span>
      </div>
      <div v-if="error" class="error-box"><Icon name="warning" /> <pre>{{ error }}</pre></div>
      <div v-if="response || error" class="muted small result-line">
        <template v-if="response">
          {{ tr('取回 {0} 列{1}， 耗時 {2} ms；顯示 {3} 列', response.datasets[0]?.rowCount.toLocaleString(), response.datasets[0]?.fromCache ? tr('（快取）') : '', response.datasets[0]?.elapsedMs, response.result.rows.length.toLocaleString()) }}
        </template>
        <span v-if="current.source !== 'uploads'" class="path">
          <Icon name="folder" :size="12" /> {{ tr('資料位置：') }}<code v-if="dataPath">{{ dataPath }}</code><span v-else>{{ tr('自動') }}</span>
          <button class="link small" @click="picking = true">{{ tr('變更') }}</button>
        </span>
      </div>
      <!-- 還沒執行：顯示結構 -->
      <section v-if="!response && !loading && !error" class="schema">
        <div class="schema-head">
          <h3>{{ tr('欄位') }} <span class="muted small">{{ tr('{0} 個', current.fields.length) }}</span></h3>
          <span class="muted small">{{ tr('還沒取資料。確認參數後按「執行」才會呼叫工具。') }}</span>
        </div>
        <table v-if="current.fields.length">
          <thead><tr><th>{{ tr('欄位') }}</th><th>{{ tr('型別') }}</th><th>{{ tr('說明') }}</th></tr></thead>
          <tbody>
            <tr v-for="f in current.fields" :key="f.name">
              <td><code>{{ f.name }}</code></td>
              <td class="muted">{{ typeLabel(f.type) }}<span v-if="f.role" class="role-tag">{{ f.role === 'measure' ? tr('數值') : tr('維度') }}</span></td>
              <td>{{ f.description || '—' }}</td>
            </tr>
          </tbody>
        </table>
        <p v-else class="muted small">{{ tr('還沒有欄位資訊（有些工具要實際執行一次才知道會回傳哪些欄位）。按「執行」看看實際資料。') }}</p>
      </section>
      <div v-if="loading || response" class="grid-wrap">
        <span v-if="loading" class="spinner" />
        <TableVisual v-else-if="response && !response.result.error" :widget="tableWidget" :result="response.result" />
      </div>
      <DataPathPicker v-if="picking && current" :source="current.source" :tool="current.fetchTool" :args="lastArgs as never" :model-value="dataPath"
                    @close="picking = false" @apply="applyPath" />

    </main>
    <main v-else class="main empty">
      <Icon name="tool" :size="48" />
      <p>{{ tr('從左側選擇一個資料集，即可預覽 MCP 資料來源回傳的資料。') }}</p>
    </main>

    <UploadDialog v-if="uploading" :target="uploading.target" @close="uploading = null" @done="afterUpload" />
    <UploadSettingsDialog v-if="editingUpload" :dataset="editingUpload" @close="editingUpload = undefined" @done="afterUpload" />
    <DatabaseDatasetDialog v-if="connecting" :target="connecting.target" @close="connecting = null" @done="afterUpload" />

    <aside v-if="current" class="fields">
      <b>{{ tr('欄位') }}</b>
      <template v-if="dataPath && response && !response.result.error">
        <!-- 指定了資料位置：目錄裡的欄位是「自動」時的，改顯示實際取回的欄位 -->
        <div v-for="c in response.result.columns" :key="c.name" class="f">
          <span class="t">{{ c.type === 'number' ? 'Σ' : c.type === 'date' ? '📅' : 'Aa' }}</span>
          <div>{{ c.name }}</div>
        </div>
      </template>
      <template v-else>
        <div v-for="f in current.fields" :key="f.name" class="f" :title="f.description">
          <span class="t">{{ f.role === 'measure' || f.type === 'number' || f.type === 'integer' ? 'Σ' : f.type === 'date' ? '📅' : 'Aa' }}</span>
          <div><div>{{ f.name }}</div><div v-if="f.description" class="muted small">{{ f.description }}</div></div>
        </div>
        <div v-if="!current.fields.length" class="muted small">{{ current.error ?? tr('沒有欄位資訊') }}</div>
      </template>
    </aside>
  </div>
</template>

<style scoped>
.schema { margin-top: 14px; background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 12px 16px; }
.schema-head { display: flex; align-items: baseline; gap: 12px; flex-wrap: wrap; margin-bottom: 8px; }
.schema-head h3 { margin: 0; font-size: 14px; }
.schema table { width: 100%; border-collapse: collapse; font-size: 13px; }
.schema th, .schema td { text-align: left; padding: 6px 10px; border-bottom: 1px solid #F3F2F1; vertical-align: top; }
.schema th { background: #FAF9F8; font-weight: 600; }
.role-tag { margin-left: 6px; font-size: 12px; background: #F3F2F1; border-radius: 8px; padding: 0 6px; }
.result-line { display: flex; flex-wrap: wrap; gap: 4px 16px; align-items: center; }
.result-line .path { display: inline-flex; align-items: center; gap: 4px; }
.data-view { flex: 1; display: flex; min-height: 0; background: #fff; }
.ttabs { display: grid; grid-template-columns: 1fr 1fr; gap: 4px; padding: 8px 10px 4px; }
.ttabs button { display: flex; align-items: center; justify-content: space-between; gap: 4px; border: 1px solid var(--line); background: #fff; border-radius: 4px; padding: 5px 8px; font: inherit; font-size: 12px; color: var(--fg-2); cursor: pointer; text-align: left; }
.ttabs button:hover { border-color: #C8C6C4; color: var(--fg); }
.ttabs button.on { border-color: #252423; background: #252423; color: #fff; font-weight: 600; }
.ttabs button:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; }
.ttabs .tl { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ttabs .n { font-size: 11px; font-weight: 600; opacity: 0.75; flex: none; }
.elsewhere { margin-right: 6px; }
.tree { width: 260px; border-right: 1px solid var(--line); overflow-y: auto; background: var(--pane-bg); flex-shrink: 0; }
.tree-head { display: flex; justify-content: space-between; align-items: center; padding: 12px 12px 6px; font-size: 13px; }
.head-tools { display: flex; align-items: center; gap: 4px; }
.sub { padding: 4px 12px 2px 30px; font-size: 12px; color: var(--fg-3); }
.upload-bar { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 12px; background: #FAF9F8; border: 1px solid var(--line); padding: 6px 10px; }
.upload-bar .spacer { flex: 1; }
.badge { padding: 1px 8px; border-radius: 10px; background: #EDEBE9; }
.badge.shared { background: #EFF6FC; color: #004E8C; }
.badge.everyone { background: #DFF6DD; color: #0E700E; }
.btn.danger { color: var(--danger); }
.filters { margin: 0 12px 8px; display: flex; flex-direction: column; gap: 6px; }
.filters .search, .filters .src-filter { width: 100%; box-sizing: border-box; margin: 0; }
.filters .count { display: flex; gap: 8px; }
.role-hint { border-top: 1px solid var(--line); margin-top: 12px; padding-top: 10px; }
.group { margin-bottom: 8px; }
.src { display: flex; align-items: center; gap: 6px; padding: 7px 12px 7px 8px; font-size: 12px; font-weight: 600; width: 100%; border: none; background: none; font-family: inherit; color: inherit; cursor: pointer; text-align: left; border-radius: 4px; }
.src:hover { background: #F3F2F1; }
.src:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.src .chev { color: var(--fg-3); flex: none; }
.src-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.src-count { font-weight: 400; font-size: 12px; color: var(--fg-3); background: #F3F2F1; border-radius: 8px; padding: 0 6px; }
.fold-all { text-align: right; padding: 0 12px 4px; }
.item { display: flex; align-items: center; gap: 6px; padding: 5px 12px 5px 30px; font-size: 12px; cursor: pointer; }
.item:hover { background: #F3F2F1; }
.item.on { background: #EDEBE9; font-weight: 600; }
.pad { padding: 4px 12px; }
.main { flex: 1; display: flex; flex-direction: column; gap: 10px; padding: 16px 20px; min-width: 0; min-height: 0; }
.main.empty { align-items: center; justify-content: center; color: var(--fg-3); }
.title { display: flex; align-items: baseline; gap: 12px; }
.title h1 { margin: 0; font-size: 20px; font-weight: 600; }
.desc { margin: 0; }
.query { display: grid; grid-template-columns: 1fr 1fr auto; gap: 12px; align-items: start; }
.query > .btn { align-self: end; }
.hint { background: #F3F9FF; border-left: 3px solid var(--accent); padding: 6px 10px; line-height: 1.6; }
.error-box { display: flex; gap: 8px; color: #A4262C; background: #FDE7E9; padding: 8px 12px; font-size: 12px; }
.error-box pre { margin: 0; white-space: pre-wrap; font-family: inherit; }
.grid-wrap { flex: 1; min-height: 0; display: flex; border: 1px solid var(--line); }
.fields { width: 220px; border-left: 1px solid var(--line); padding: 12px; overflow-y: auto; font-size: 12px; background: var(--pane-bg); flex-shrink: 0; }
.f { display: flex; gap: 8px; padding: 5px 0; border-bottom: 1px solid #F3F2F1; }
.t { width: 18px; color: var(--fg-3); font-size: 12px; flex-shrink: 0; }
.error { color: var(--danger); }
.params { min-width: 0; }
.ptitle { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.need { display: flex; gap: 8px; align-items: flex-start; padding: 8px 12px; background: #EFF6FC; border-left: 3px solid #0078D4; color: #004E8C; font-size: 12px; line-height: 1.6; }
</style>
