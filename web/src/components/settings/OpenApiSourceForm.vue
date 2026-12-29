<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, reactive, ref } from 'vue'
import yaml from 'js-yaml'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { DatabasePreview, DataSourceConnection, OpenApiEndpoint, OpenApiOperation, OpenApiSourceSettings, OpenApiSpecInfo } from '@/api/types'

/** REST API（OpenAPI / Swagger）連線：規格檔、驗證方式、勾選要開放的 GET 端點、分頁與預覽。 */
const props = defineProps<{ source: DataSourceConnection; current: () => DataSourceConnection }>()

const o = computed(() => props.source.openApi as OpenApiSourceSettings)
const specMode = ref<'url' | 'file'>(o.value.specText ? 'file' : 'url')
const fileName = ref<string>(o.value.specText ? tr('（已上傳的規格檔）') : '')
const fileInput = ref<HTMLInputElement>()
const fileError = ref<string>()

// ── 規格檔 ──
function pickFile() {
  fileInput.value?.click()
}

function onFile(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  fileError.value = undefined
  if (!file) return
  if (file.size > 5 * 1024 * 1024) { fileError.value = tr('規格檔太大（最多 5 MB）。'); return }
  const reader = new FileReader()
  reader.onload = () => {
    const text = String(reader.result ?? '')
    try {
      // YAML 在瀏覽器先轉成 JSON（後端只讀 JSON）
      const doc = /\.ya?ml$/i.test(file.name) || !/^\s*[{[]/.test(text) ? yaml.load(text) : JSON.parse(text)
      if (!doc || typeof doc !== 'object' || !('openapi' in doc || 'swagger' in doc))
        throw new Error(tr('看不出是 OpenAPI 規格：檔案裡沒有 openapi 或 swagger 版本欄位。'))
      o.value.specText = JSON.stringify(doc)
      fileName.value = `${file.name}（${Math.max(1, Math.round(file.size / 1024))} KB）`
      spec.value = undefined
    } catch (err) {
      fileError.value = tr('讀不懂這個檔案：') + errorMessage(err)
    }
  }
  reader.readAsText(file)
}

function useUrl() {
  specMode.value = 'url'
  o.value.specText = null
  fileName.value = ''
  spec.value = undefined
}

// ── 讀取規格，列出 GET 端點 ──
const spec = ref<OpenApiSpecInfo>()
const loading = ref(false)
const loadError = ref<string>()
const search = ref('')

async function inspect() {
  loading.value = true
  loadError.value = undefined
  try {
    spec.value = await api.openApiInspect(props.current())
  } catch (e) {
    loadError.value = errorMessage(e)
    spec.value = undefined
  } finally {
    loading.value = false
  }
}

const enabled = computed(() => new Set(o.value.operations.map(op => op.path)))
const filtered = computed(() => {
  const q = search.value.trim().toLowerCase()
  const list = spec.value?.endpoints ?? []
  return q ? list.filter(e => [e.path, e.summary, e.tag, e.operationId].some(x => x?.toLowerCase().includes(q))) : list
})
const groups = computed(() => {
  const m = new Map<string, OpenApiEndpoint[]>()
  for (const e of filtered.value) {
    const g = e.tag || tr('其他')
    m.set(g, [...(m.get(g) ?? []), e])
  }
  return [...m.entries()]
})
const endpointOf = (op: OpenApiOperation) => spec.value?.endpoints.find(e => e.path === op.path)

/** 規格裡有 page / offset / cursor 這類參數時，幫忙預先設定分頁 */
function guessPaging(e: OpenApiEndpoint): OpenApiOperation['paging'] {
  const names = e.parameters.filter(p => p.in === 'query').map(p => p.name)
  const find = (re: RegExp) => names.find(n => re.test(n))
  const size = find(/^(page_?size|per_?page|size|limit|pagesize|take|top)$/i) ?? null
  const base = { pageSize: 100, startAt: 1, maxPages: 50, nextPath: null, sizeParam: size }
  const page = find(/^(page|page_?number|pageindex|page_?no|p)$/i)
  if (page) return { ...base, type: 'page', param: page }
  const offset = find(/^(offset|skip|start)$/i)
  if (offset) return { ...base, type: 'offset', param: offset, startAt: 0 }
  const cursor = find(/^(cursor|next|after|continuation_?token|page_?token)$/i)
  if (cursor) return { ...base, type: 'cursor', param: cursor, nextPath: '/next_cursor' }
  return { ...base, type: 'none', param: null, sizeParam: null }
}

function toggle(e: OpenApiEndpoint, on: boolean) {
  const ops = o.value.operations
  if (!on) { o.value.operations = ops.filter(op => op.path !== e.path); return }
  if (ops.some(op => op.path === e.path)) return
  let key = e.suggestedKey
  for (let i = 2; ops.some(op => op.key === key); i++) key = `${e.suggestedKey}_${i}`
  ops.push({ key, path: e.path, label: e.summary ?? null, description: null, dataPath: e.itemsPath ?? null, paging: guessPaging(e) })
}

function remove(op: OpenApiOperation) {
  o.value.operations = o.value.operations.filter(x => x !== op)
  delete previews[op.path]
}

// ── 預覽 ──
interface PreviewState { loading: boolean; result?: DatabasePreview; error?: string; args: Record<string, string> }
const previews = reactive<Record<string, PreviewState>>({})
const state = (path: string) => (previews[path] ??= { loading: false, args: {} })
const showParams = (op: OpenApiOperation) => (endpointOf(op)?.parameters ?? []).filter(p => !(op.paging.type !== 'none' && (p.name === op.paging.param || p.name === op.paging.sizeParam)))

async function preview(op: OpenApiOperation) {
  const st = state(op.path)
  st.loading = true
  st.error = undefined
  st.result = undefined
  try {
    const args: Record<string, string> = {}
    for (const [k, v] of Object.entries(st.args)) if (v) args[k] = v
    st.result = await api.openApiPreview(props.current(), op, args)
  } catch (e) {
    st.error = errorMessage(e)
  } finally {
    st.loading = false
  }
}

const secretLabel = computed(() => ({ apiKey: 'API Key', bearer: 'Token', basic: tr('密碼'), none: '' })[o.value.auth.type])
const cell = (v: unknown) => (v === null || v === undefined ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v))
</script>

<template>
  <div class="oa-form">
    <!-- 規格檔 -->
    <section>
      <h4>{{ tr('規格檔（OpenAPI 3 / Swagger 2）') }}</h4>
      <div class="seg">
        <button type="button" :class="{ on: specMode === 'url' }" @click="useUrl">{{ tr('網址') }}</button>
        <button type="button" :class="{ on: specMode === 'file' }" @click="specMode = 'file'">{{ tr('上傳檔案') }}</button>
      </div>
      <label v-if="specMode === 'url'" class="field"><span>{{ tr('規格檔網址') }}</span>
        <input v-model.trim="o.specUrl" placeholder="https://erp.company.local/swagger/v1/swagger.json" spellcheck="false" />
      </label>
      <div v-else class="file-row">
        <button type="button" class="btn sm" @click="pickFile"><Icon name="upload" :size="12" /> {{ o.specText ? tr('換一個檔案') : tr('選擇檔案') }}</button>
        <span v-if="o.specText" class="muted small">{{ fileName }}</span>
        <span v-else class="muted small">{{ tr('JSON 或 YAML（.json / .yaml / .yml），5 MB 以下') }}</span>
        <input ref="fileInput" type="file" accept=".json,.yaml,.yml,application/json" hidden @change="onFile" />
      </div>
      <div v-if="fileError" class="bad-box">{{ fileError }}</div>
      <label class="field"><span>{{ tr('API 伺服器網址（選填）') }}</span>
        <input v-model.trim="o.baseUrl" :placeholder="spec?.baseUrl ? tr('留空 = 用規格裡的 {0}', spec.baseUrl) : tr('留空 = 用規格裡寫的伺服器，例如換成測試機時再填')" spellcheck="false" />
      </label>
    </section>

    <!-- 驗證 -->
    <section>
      <h4>{{ tr('驗證方式') }}</h4>
      <div class="seg">
        <button type="button" :class="{ on: o.auth.type === 'none' }" @click="o.auth.type = 'none'">{{ tr('不需要') }}</button>
        <button type="button" :class="{ on: o.auth.type === 'apiKey' }" @click="o.auth.type = 'apiKey'">API Key</button>
        <button type="button" :class="{ on: o.auth.type === 'bearer' }" @click="o.auth.type = 'bearer'">Bearer token</button>
        <button type="button" :class="{ on: o.auth.type === 'basic' }" @click="o.auth.type = 'basic'">{{ tr('帳號密碼（Basic）') }}</button>
      </div>
      <div v-if="o.auth.type === 'apiKey'" class="grid3k">
        <label class="field"><span>{{ tr('放在') }}</span>
          <select v-model="o.auth.in"><option value="header">{{ tr('標頭（Header）') }}</option><option value="query">{{ tr('網址參數') }}</option></select>
        </label>
        <label class="field"><span>{{ tr('名稱') }}</span><input v-model.trim="o.auth.name" :placeholder="o.auth.in === 'header' ? 'X-Api-Key' : 'api_key'" /></label>
        <label class="field"><span>API Key</span><input v-model="o.auth.secret" type="password" autocomplete="new-password" :placeholder="tr('也可以寫 ${ERP_API_KEY}')" /></label>
      </div>
      <label v-else-if="o.auth.type === 'bearer'" class="field"><span>Token</span>
        <input v-model="o.auth.secret" type="password" autocomplete="new-password" :placeholder="tr('也可以寫 ${ERP_TOKEN}')" />
      </label>
      <div v-else-if="o.auth.type === 'basic'" class="grid2">
        <label class="field"><span>{{ tr('帳號') }}</span><input v-model.trim="o.auth.username" autocomplete="off" /></label>
        <label class="field"><span>{{ tr('密碼') }}</span><input v-model="o.auth.secret" type="password" autocomplete="new-password" :placeholder="tr('也可以寫 ${ERP_PASSWORD}')" /></label>
      </div>
      <p v-if="o.auth.type !== 'none'" class="note"><Icon name="key" :size="12" /> {{ tr('{0}加密後才存檔，畫面上只顯示遮罩，留白 = 維持原本的值。只在後端使用，不會送到瀏覽器、AI 或 log。讀規格檔時，只有和 API 同一台主機才會帶上。', secretLabel) }}</p>
      <div class="grid2">
        <label class="field"><span>{{ tr('每次最多取回列數（含分頁合計）') }}</span><input v-model.number="o.maxRows" type="number" min="1" max="1000000" /></label>
        <label class="field"><span>{{ tr('每次呼叫逾時（秒）') }}</span><input v-model.number="source.timeoutSeconds" type="number" min="5" max="600" /></label>
      </div>
    </section>

    <!-- 端點 -->
    <section>
      <div class="sec-head">
        <h4>{{ tr('開放的端點') }} <span class="count">{{ o.operations.length }}</span></h4>
        <button type="button" class="btn sm" :disabled="loading || (!o.specUrl && !o.specText)" @click="inspect">
          <span v-if="loading" class="spinner sm" /><Icon v-else name="refresh" :size="12" /> {{ tr('讀取規格') }}
        </button>
      </div>
      <p class="muted small">{{ tr('只會列出、也只會呼叫') }} <b>GET</b>{{ tr('（讀取資料）的端點；新增、修改、刪除的端點不會出現。每個勾選的端點就是一個資料集，參數會變成報表可以傳的參數。') }}</p>
      <div v-if="loadError" class="bad-box">{{ loadError }}</div>
      <template v-if="spec">
        <div class="spec-meta"><b>{{ spec.title }}</b> <span class="tag">{{ spec.specVersion }}</span> <span v-if="spec.version" class="tag">{{ /^v/i.test(spec.version) ? spec.version : 'v' + spec.version }}</span>
          <span class="muted small">{{ tr('伺服器：') }}<code>{{ o.baseUrl || spec.baseUrl || tr('（規格沒寫，請填上面的 API 伺服器網址）') }}</code> {{ tr('· {0} 個 GET 端點', spec.endpoints.length) }}</span></div>
        <p v-for="w in spec.warnings" :key="w" class="warn small"><Icon name="info" :size="12" /> {{ w }}</p>
        <input v-if="spec.endpoints.length > 8" v-model="search" class="search" :placeholder="tr('搜尋 {0} 個端點', spec.endpoints.length)" />
        <div class="endpoints">
          <template v-for="[g, list] in groups" :key="g">
            <div class="grp">{{ g }}</div>
            <label v-for="e in list" :key="e.path" class="ep" :class="{ dep: e.deprecated }">
              <input type="checkbox" :checked="enabled.has(e.path)" @change="ev => toggle(e, (ev.target as HTMLInputElement).checked)" />
              <span class="get">GET</span><span class="nm">{{ e.path }}</span>
              <span class="muted small sum">{{ e.summary }}</span>
              <span v-if="e.parameters.some(p => p.required)" class="tag">{{ tr('必填參數') }}</span>
              <span v-if="e.deprecated" class="tag">{{ tr('已停用') }}</span>
            </label>
          </template>
          <p v-if="!filtered.length" class="muted small">{{ tr('找不到符合的端點。') }}</p>
        </div>
      </template>
      <p v-else-if="!o.operations.length && !loadError" class="muted small">{{ tr('先填好規格檔，按「讀取規格」列出端點。') }}</p>

      <div v-for="op in o.operations" :key="op.path" class="item">
        <div class="item-head">
          <span class="get">GET</span><b class="mono">{{ op.path }}</b>
          <span v-if="spec && !endpointOf(op)" class="warn small">{{ tr('規格裡已經沒有這個端點') }}</span>
          <span class="spacer" />
          <button type="button" class="btn sm" :disabled="state(op.path).loading" @click="preview(op)">{{ tr('預覽') }}</button>
          <button type="button" class="btn-icon sm" :title="tr('不開放這個端點')" @click="remove(op)"><Icon name="close" :size="12" /></button>
        </div>
        <div class="grid3o">
          <label class="field"><span>{{ tr('識別碼') }}</span><input v-model.trim="op.key" class="mono" placeholder="list_orders" /></label>
          <label class="field"><span>{{ tr('顯示名稱') }}</span><input v-model="op.label" :placeholder="tr('例如：訂單清單')" /></label>
          <label class="field"><span>{{ tr('資料位置（選填）') }}</span><input v-model.trim="op.dataPath" class="mono" :placeholder="tr('自動，例如 /data/items')" /></label>
        </div>
        <input v-model="op.description" class="desc" :placeholder="tr('說明（選填，AI 與使用者會看到）')" />
        <div class="paging">
          <label class="field"><span>{{ tr('分頁') }}</span>
            <select v-model="op.paging.type">
              <option value="none">{{ tr('不分頁（只呼叫一次）') }}</option>
              <option value="page">{{ tr('頁碼（page=1、2、3…）') }}</option>
              <option value="offset">{{ tr('位移（offset=0、100、200…）') }}</option>
              <option value="cursor">{{ tr('游標（回應裡有下一頁的 cursor）') }}</option>
            </select>
          </label>
          <template v-if="op.paging.type !== 'none'">
            <label class="field"><span>{{ op.paging.type === 'page' ? tr('頁碼參數') : op.paging.type === 'offset' ? tr('位移參數') : tr('游標參數') }}</span><input v-model.trim="op.paging.param" class="mono" /></label>
            <label class="field"><span>{{ tr('每頁筆數參數（選填）') }}</span><input v-model.trim="op.paging.sizeParam" class="mono" placeholder="pageSize / limit" /></label>
            <label class="field narrow"><span>{{ tr('每頁筆數') }}</span><input v-model.number="op.paging.pageSize" type="number" min="1" max="10000" /></label>
            <label v-if="op.paging.type === 'page'" class="field narrow"><span>{{ tr('第一頁') }}</span><input v-model.number="op.paging.startAt" type="number" min="0" /></label>
            <label v-if="op.paging.type === 'cursor'" class="field"><span>{{ tr('下一頁游標位置') }}</span><input v-model.trim="op.paging.nextPath" class="mono" placeholder="/next_cursor" /></label>
            <label class="field narrow"><span>{{ tr('最多頁數') }}</span><input v-model.number="op.paging.maxPages" type="number" min="1" max="1000" /></label>
          </template>
        </div>
        <div v-if="showParams(op).length" class="pv-row">
          <label v-for="p in showParams(op)" :key="p.name" class="pv-arg" :title="p.description ?? ''">
            {{ p.name }}{{ p.required ? ' *' : '' }}
            <select v-if="p.enum?.length" v-model="state(op.path).args[p.name]"><option value="">{{ tr('（不指定）') }}</option><option v-for="v in p.enum" :key="v" :value="v">{{ v }}</option></select>
            <input v-else v-model="state(op.path).args[p.name]" :type="p.format === 'date' ? 'date' : 'text'" :placeholder="p.default != null ? String(p.default) : p.type" />
          </label>
          <span class="muted small">{{ tr('預覽用的參數值（報表裡由參數或篩選帶入）') }}</span>
        </div>
        <div v-if="previews[op.path] && (previews[op.path]!.loading || previews[op.path]!.error || previews[op.path]!.result)" class="preview-wrap">
          <div v-if="previews[op.path]!.loading" class="muted small"><span class="spinner sm" /> {{ tr('呼叫中…') }}</div>
          <div v-else-if="previews[op.path]!.error" class="bad-box">{{ previews[op.path]!.error }}</div>
          <template v-else-if="previews[op.path]!.result">
            <div class="pv-meta">{{ tr('{0} 列{1} · {2} ms', previews[op.path]!.result!.rows.length, previews[op.path]!.result!.truncated ? tr('（只顯示前 50 列，只讀第一頁）') : tr('（只讀第一頁）'), previews[op.path]!.result!.elapsedMs) }}
              <button type="button" class="btn-icon sm" :title="tr('關閉預覽')" @click="delete previews[op.path]"><Icon name="close" :size="10" /></button></div>
            <div class="pv"><table><thead><tr><th v-for="c in previews[op.path]!.result!.columns" :key="c.name">{{ c.name }}<small>{{ c.type }}</small></th></tr></thead>
              <tbody><tr v-for="(r, i) in previews[op.path]!.result!.rows" :key="i"><td v-for="c in previews[op.path]!.result!.columns" :key="c.name">{{ cell(r[c.name]) }}</td></tr></tbody></table></div>
          </template>
        </div>
      </div>
    </section>
  </div>
</template>

<style scoped>
.oa-form { display: flex; flex-direction: column; gap: 14px; }
section { border: 1px solid var(--line); border-radius: 10px; padding: 12px 14px; display: flex; flex-direction: column; gap: 8px; }
h4 { margin: 0; font-size: 14px; display: flex; align-items: center; gap: 6px; }
.count { font-size: 11px; font-weight: 600; background: #F2F4F7; color: #475467; border-radius: 10px; padding: 0 7px; }
.sec-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.field { margin: 0; }
.seg { display: inline-flex; border: 1px solid var(--line); border-radius: 8px; overflow: hidden; align-self: flex-start; }
.seg button { border: 0; background: #fff; padding: 5px 12px; font-size: 12.5px; cursor: pointer; border-right: 1px solid var(--line); }
.seg button:last-child { border-right: 0; }
.seg button.on { background: #0F6CBD; color: #fff; }
.file-row { display: flex; align-items: center; gap: 8px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
.grid3k { display: grid; grid-template-columns: 150px 1fr 1.4fr; gap: 10px; }
.grid3o { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 8px; }
.note { font-size: 12px; color: var(--fg-2); margin: 0; line-height: 1.5; }
.search { width: 100%; }
.spec-meta { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; font-size: 13px; }
.endpoints { max-height: 260px; overflow: auto; border: 1px solid var(--line); border-radius: 8px; padding: 4px 8px; }
.grp { font-size: 11px; font-weight: 600; color: var(--fg-3); padding: 6px 0 2px; text-transform: none; }
.ep { display: flex; align-items: center; gap: 8px; font-size: 12.5px; padding: 3px 0; cursor: pointer; }
.ep.dep .nm { text-decoration: line-through; color: var(--fg-3); }
.ep .nm { font-family: var(--mono, monospace); white-space: nowrap; }
.ep .sum { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.get { font-size: 10px; font-weight: 700; color: #027A48; background: #ECFDF3; border-radius: 4px; padding: 0 5px; flex: none; }
.tag { font-size: 10.5px; color: #475467; background: #F2F4F7; border-radius: 6px; padding: 0 6px; flex: none; }
.mono { font-family: var(--mono, monospace); }
.item { border: 1px solid var(--line); border-radius: 8px; padding: 10px; display: flex; flex-direction: column; gap: 8px; }
.item-head { display: flex; align-items: center; gap: 8px; }
.item-head b { font-size: 12.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.spacer { flex: 1; }
.desc { width: 100%; }
.paging { display: flex; flex-wrap: wrap; gap: 8px; align-items: flex-end; }
.paging .field { min-width: 150px; }
.paging .field.narrow { min-width: 0; width: 90px; }
.pv-row { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 8px; }
.pv-arg { display: flex; flex-direction: column; font-size: 11px; color: var(--fg-2); gap: 2px; }
.pv-arg input, .pv-arg select { width: 140px; }
.pv-meta { font-size: 11.5px; color: var(--fg-2); display: flex; align-items: center; gap: 6px; }
.pv { max-height: 220px; overflow: auto; border: 1px solid var(--line); border-radius: 8px; }
.pv table { border-collapse: collapse; font-size: 12px; width: 100%; }
.pv th { position: sticky; top: 0; background: #F9FAFB; text-align: left; padding: 4px 8px; border-bottom: 1px solid var(--line); white-space: nowrap; }
.pv th small { display: block; font-weight: 400; color: #98A2B3; font-size: 10px; }
.pv td { padding: 3px 8px; border-bottom: 1px solid #F2F4F7; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
.bad-box { background: #FEF3F2; color: #B42318; border-radius: 8px; padding: 8px 10px; font-size: 12.5px; white-space: pre-wrap; }
.warn { color: #B54708; margin: 0; }
@media (max-width: 760px) { .grid2, .grid3k, .grid3o { grid-template-columns: 1fr; } }
/* 窄螢幕：欄位改成一欄 */
@media (max-width: 700px) {
  .grid2, .grid3k, .grid3o { grid-template-columns: 1fr; }
  .file-row { flex-wrap: wrap; }
}
</style>
