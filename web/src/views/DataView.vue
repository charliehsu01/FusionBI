<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import ToolParamForm from '@/components/common/ToolParamForm.vue'
import { argsFromParams, looksLikeMissingParam, missingParams, toolParams, type ToolParam } from '@/utils/toolParams'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { kindIcon } from '@/utils/catalog'
import type { CatalogDataset, QueryResponse, UploadedDataset, UploadInfo, WidgetSpec } from '@/api/types'
import UploadDialog from '@/components/uploads/UploadDialog.vue'
import DataPathPicker from '@/components/common/DataPathPicker.vue'
import UploadSettingsDialog from '@/components/uploads/UploadSettingsDialog.vue'

const app = useAppStore()
const current = ref<CatalogDataset>()
const argsText = ref('{}')
const sql = ref('SELECT * FROM data LIMIT 500')
const response = ref<QueryResponse>()
const error = ref<string>()
const loading = ref(false)
const search = ref('')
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
const currentUpload = computed(() => (current.value?.source === 'uploads' ? uploads.value[current.value.key] : undefined))
async function loadUploads() {
  try { uploads.value = Object.fromEntries((await api.uploads()).items.map(i => [i.dataset.id, i])) } catch { /* 清單讀不到不影響其他資料來源 */ }
}
/** 上傳或修改後：重新讀目錄並選取那個資料集 */
async function afterUpload(ds: UploadedDataset) {
  uploading.value = null
  editingUpload.value = undefined
  await Promise.all([app.loadCatalog(true), loadUploads()])
  const d = app.catalog?.sources.find(s => s.sourceId === 'uploads')?.datasets.find(x => x.key === ds.id)
  if (d) select(d)
  app.notify('success', `已更新「${ds.name}」`)
}
async function removeUpload(u: UploadedDataset) {
  if (!confirm(`刪除自訂資料集「${u.name}」？\n\n用到它的報表會顯示「找不到資料集」，刪除後無法復原。`)) return
  try {
    await api.uploadDelete(u.id)
    current.value = undefined
    await Promise.all([app.loadCatalog(true), loadUploads()])
    app.notify('success', `已刪除「${u.name}」`)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}
const visibilityLabel = (u: UploadedDataset) =>
  u.visibility === 'everyone' ? '全體共用' : u.visibility === 'shared' ? `分享給 ${u.sharedWith.length} 人` : '只有自己'
const mb = (b: number) => (b < 1024 * 1024 ? Math.max(1, Math.round(b / 1024)) + ' KB' : (b / 1024 / 1024).toFixed(1) + ' MB')

onMounted(() => {
  if (!app.catalog) void app.loadCatalog()
  void loadUploads()
})

const sources = computed(() => (app.catalog?.sources ?? []).map(s => ({
  ...s,
  datasets: s.datasets.filter(d => !search.value || (d.name + d.key).toLowerCase().includes(search.value.toLowerCase())),
})))

const tableWidget: WidgetSpec = { id: 'preview', type: 'table', title: '', sql: '', width: 12, height: 8 }

function select(d: CatalogDataset) {
  current.value = d
  params.value = toolParams(d)
  advanced.value = false
  argsText.value = JSON.stringify(d.defaultArgs ?? {}, null, 2)
  sql.value = 'SELECT * FROM data LIMIT 500'
  dataPath.value = null
  response.value = undefined
  error.value = undefined
  void run()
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
    try { args = JSON.parse(argsText.value || '{}') } catch { error.value = 'tool 參數的 JSON 格式錯誤'; return }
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
        <b>資料來源</b>
        <span class="head-tools">
          <button class="btn sm" title="上傳 CSV / Excel，建立自訂資料集" @click="uploading = {}"><Icon name="upload" :size="12" /> 上傳</button>
          <button class="btn-icon sm" title="重新整理" :disabled="app.catalogLoading" @click="app.loadCatalog(true)"><Icon name="refresh" :size="13" /></button>
        </span>
      </div>
      <input v-model="search" placeholder="搜尋" class="search" />
      <div v-if="app.catalogLoading" class="muted small pad"><span class="spinner sm" /> 讀取中…</div>
      <div v-for="s in sources" :key="s.sourceId" class="group">
        <div class="src"><Icon :name="kindIcon[s.kind]" :size="14" /> {{ s.sourceName }}</div>
        <div v-if="s.loading" class="muted small"><span class="spinner sm" /> {{ s.datasets.length ? '正在更新資料集清單…' : '正在讀取資料集（第一次會比較久，讀完會自動出現）…' }}</div>
            <ErrorHint v-else-if="s.error" :error="s.error" compact />
        <template v-for="(d, i) in s.datasets" :key="d.key">
          <div v-if="d.group && d.group !== s.datasets[i - 1]?.group" class="sub">{{ d.group }}</div>
          <div class="item" :class="{ on: current === d }" :title="d.description" @click="select(d)">
            <Icon name="table" :size="13" /> {{ d.name }}
          </div>
        </template>
        <div v-if="s.sourceId === 'uploads' && !s.datasets.length" class="muted small pad">
          還沒有自訂資料集。<a href="#" @click.prevent="uploading = {}">上傳 CSV / Excel</a>
        </div>
      </div>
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
        <span class="muted">{{ currentUpload.dataset.rowCount.toLocaleString() }} 列 · {{ currentUpload.dataset.fileName }}{{ currentUpload.dataset.sheet ? `（${currentUpload.dataset.sheet}）` : '' }} · {{ mb(currentUpload.dataset.sourceBytes) }} · 更新於 {{ new Date(currentUpload.dataset.updatedAt).toLocaleString('zh-TW', { hour12: false }) }}</span>
        <span class="spacer" />
        <template v-if="currentUpload.canEdit">
          <button class="btn sm" @click="editingUpload = currentUpload.dataset"><Icon name="share" :size="12" /> 設定與分享</button>
          <button class="btn sm" @click="uploading = { target: currentUpload.dataset }"><Icon name="upload" :size="12" /> 更新資料</button>
          <button class="btn sm danger" @click="removeUpload(currentUpload.dataset)"><Icon name="trash" :size="12" /> 刪除</button>
        </template>
        <span v-else class="muted small">別人分享給你的資料集，只能使用、不能修改</span>
      </div>
      <div class="query">
        <div class="field params">
          <span class="ptitle">
            tool 參數
            <button v-if="params.length || advanced" class="link small" @click="toggleAdvanced">{{ advanced ? '改用表單' : '進階：編輯 JSON' }}</button>
          </span>
          <textarea v-if="advanced" v-model="argsText" class="code" rows="5" spellcheck="false" />
          <ToolParamForm v-else-if="params.length" :params="params" :highlight-missing="needParams" @submit="run" />
          <div v-else class="muted small">這個資料集不需要參數。</div>
        </div>
        <label class="field">
          <span>在取回的資料（資料表 <code>data</code>）上執行 SQL</span>
          <textarea v-model="sql" class="code" rows="5" spellcheck="false" @keydown.ctrl.enter="run" @keydown.meta.enter="run" />
        </label>
        <button class="btn primary" :disabled="loading" @click="run"><Icon name="play" :size="12" /> 執行</button>
      </div>
      <div v-if="current.fetchHint && advanced" class="hint small"><Icon name="info" :size="12" /> {{ current.fetchHint }}</div>
      <div v-if="needParams" class="need"><Icon name="info" :size="14" />
        <span>這個資料集需要先填參數：<b>{{ missingParams(params).map(p => p.name).join('、') || '請看 MCP 的要求' }}</b>。填好上方標示「必填」的欄位後按「執行」。</span>
      </div>
      <div v-if="error" class="error-box"><Icon name="warning" /> <pre>{{ error }}</pre></div>
      <div v-if="response || error" class="muted small result-line">
        <template v-if="response">
          取回 {{ response.datasets[0]?.rowCount.toLocaleString() }} 列{{ response.datasets[0]?.fromCache ? '（快取）' : '' }}，
          耗時 {{ response.datasets[0]?.elapsedMs }} ms；顯示 {{ response.result.rows.length.toLocaleString() }} 列
        </template>
        <span v-if="current.source !== 'uploads'" class="path">
          <Icon name="folder" :size="12" /> 資料位置：<code v-if="dataPath">{{ dataPath }}</code><span v-else>自動</span>
          <button class="link small" @click="picking = true">變更</button>
        </span>
      </div>
      <div class="grid-wrap">
        <span v-if="loading" class="spinner" />
        <TableVisual v-else-if="response && !response.result.error" :widget="tableWidget" :result="response.result" />
      </div>
      <DataPathPicker v-if="picking && current" :source="current.source" :tool="current.fetchTool" :args="lastArgs as never" :model-value="dataPath"
                    @close="picking = false" @apply="applyPath" />

    </main>
    <main v-else class="main empty">
      <Icon name="data" :size="48" />
      <p>從左側選擇一個資料集，即可預覽 MCP 資料來源回傳的資料。</p>
    </main>

    <UploadDialog v-if="uploading" :target="uploading.target" @close="uploading = null" @done="afterUpload" />
    <UploadSettingsDialog v-if="editingUpload" :dataset="editingUpload" @close="editingUpload = undefined" @done="afterUpload" />

    <aside v-if="current" class="fields">
      <b>欄位</b>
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
        <div v-if="!current.fields.length" class="muted small">{{ current.error ?? '沒有欄位資訊' }}</div>
      </template>
    </aside>
  </div>
</template>

<style scoped>
.result-line { display: flex; flex-wrap: wrap; gap: 4px 16px; align-items: center; }
.result-line .path { display: inline-flex; align-items: center; gap: 4px; }
.data-view { flex: 1; display: flex; min-height: 0; background: #fff; }
.tree { width: 260px; border-right: 1px solid var(--line); overflow-y: auto; background: var(--pane-bg); flex-shrink: 0; }
.tree-head { display: flex; justify-content: space-between; align-items: center; padding: 12px 12px 6px; font-size: 13px; }
.head-tools { display: flex; align-items: center; gap: 4px; }
.sub { padding: 4px 12px 2px 30px; font-size: 11px; color: var(--fg-3); }
.upload-bar { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 12px; background: #FAF9F8; border: 1px solid var(--line); padding: 6px 10px; }
.upload-bar .spacer { flex: 1; }
.badge { padding: 1px 8px; border-radius: 10px; background: #EDEBE9; }
.badge.shared { background: #EFF6FC; color: #004E8C; }
.badge.everyone { background: #DFF6DD; color: #0E700E; }
.btn.danger { color: var(--danger); }
.search { margin: 0 12px 8px; width: calc(100% - 24px); box-sizing: border-box; }
.group { margin-bottom: 8px; }
.src { display: flex; align-items: center; gap: 6px; padding: 6px 12px; font-size: 12px; font-weight: 600; }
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
.t { width: 18px; color: var(--fg-3); font-size: 11px; flex-shrink: 0; }
.error { color: var(--danger); }
.params { min-width: 0; }
.ptitle { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.need { display: flex; gap: 8px; align-items: flex-start; padding: 8px 12px; background: #EFF6FC; border-left: 3px solid #0078D4; color: #004E8C; font-size: 12px; line-height: 1.6; }
</style>
