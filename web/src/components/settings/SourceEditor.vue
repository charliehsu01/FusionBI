<script setup lang="ts">
import { tr, trc } from '@/i18n'
import { computed, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import DatabaseSourceForm from './DatabaseSourceForm.vue'
import OpenApiSourceForm from './OpenApiSourceForm.vue'
import { api, errorMessage } from '@/api/client'
import type { ConnectionTestResult, DataSourceConnection, DataSourceKind, DatabaseSourceSettings, McpTransportKind, OpenApiSourceSettings, SecretPair } from '@/api/types'

const props = defineProps<{ source?: DataSourceConnection }>()
const emit = defineEmits<{ close: []; saved: [s: DataSourceConnection] }>()

type PresetCat = 'database' | 'api' | 'mcp' | 'file'
interface Preset {
  key: string
  cat: PresetCat
  title: string
  desc: string
  icon: string
  make: () => Partial<DataSourceConnection>
}

/** 資料庫直接連線的預設值 */
const blankDatabase = (): DatabaseSourceSettings => ({
  engine: 'sqlServer', host: '', port: null, database: '', user: '', password: '', options: '',
  maxRows: 100000, tables: [], queries: [],
})

/** REST API（OpenAPI）的預設值 */
const blankOpenApi = (): OpenApiSourceSettings => ({
  specUrl: '', specText: null, baseUrl: '', auth: { type: 'none', in: 'header', name: 'X-Api-Key', username: '', secret: '' },
  maxRows: 100000, operations: [],
})

const presets: Preset[] = [
  {
    key: 'database', cat: 'database', title: tr('資料庫直接連線（SQL Server / Oracle）'), icon: 'database',
    desc: tr('直接連公司的 SQL Server 或 Oracle。由管理員勾選開放的資料表、或寫好查詢（只能 SELECT），員工只看得到開放的部分。'),
    make: () => ({ name: tr('公司資料庫'), kind: 'database', timeoutSeconds: 120, database: blankDatabase() }),
  },
  {
    key: 'openApi', cat: 'api', title: 'REST API（OpenAPI / Swagger）', icon: 'braces',
    desc: tr('公司內部系統有 Swagger 文件（例如 /swagger/v1/swagger.json）就能直接接。由管理員勾選要開放的 GET 端點，每個端點就是一個資料集；金鑰加密存放。'),
    make: () => ({ name: 'REST API', kind: 'openApi', timeoutSeconds: 60, openApi: blankOpenApi() }),
  },
  {
    key: 'toolbox', cat: 'mcp', title: 'Google MCP Toolbox', icon: 'google',
    desc: tr('MCP Toolbox for Databases（tools.yaml），HTTP 連線。每個 tool 是一個資料集。'),
    make: () => ({ name: 'Google Toolbox', kind: 'googleToolbox', transport: 'http', endpoint: 'http://127.0.0.1:5000/mcp' }),
  },
  {
    key: 'toolbox-stdio', cat: 'mcp', title: tr('Google MCP Toolbox（本機啟動）'), icon: 'google',
    desc: tr('以 npx 啟動 @toolbox-sdk/server（stdio），讀你的 tools.yaml。第一次啟動需要能連到 npm 下載 Toolbox（或公司內部的 npm 鏡像）。'),
    make: () => ({
      name: tr('Google Toolbox（本機）'), kind: 'googleToolbox', transport: 'stdio', command: 'npx', timeoutSeconds: 180,
      args: ['-y', '@toolbox-sdk/server@1.20.0', '--stdio', '--disable-version-check', '--config', '{dataDir}/toolbox/tools.yaml'],
    }),
  },
  {
    key: 'tableau-stdio', cat: 'mcp', title: tr('Tableau MCP（本機啟動）'), icon: 'tableau',
    desc: tr('以 npx 啟動官方 @tableau/mcp-server，使用 Personal Access Token。需安裝 Node.js。'),
    make: () => ({
      name: 'Tableau', kind: 'tableau', transport: 'stdio', command: 'npx', args: ['-y', '@tableau/mcp-server@latest'],
      env: [
        { name: 'SERVER', value: 'https://prod-apnortheast-a.online.tableau.com', secret: false },
        { name: 'SITE_NAME', value: '', secret: false },
        { name: 'AUTH', value: 'pat', secret: false },
        { name: 'PAT_NAME', value: '', secret: false },
        { name: 'PAT_VALUE', value: '${TABLEAU_PAT_VALUE}', secret: true },
        { name: 'INCLUDE_TOOLS', value: 'list-datasources,get-datasource-metadata,query-datasource,list-workbooks,list-views,get-view-data', secret: false },
      ],
    }),
  },
  {
    key: 'tableau-http', cat: 'mcp', title: tr('Tableau MCP（HTTP 服務）'), icon: 'tableau',
    desc: tr('連到已部署的 Tableau MCP（TRANSPORT=http，預設 port 3927）。'),
    make: () => ({ name: 'Tableau', kind: 'tableau', transport: 'http', endpoint: 'http://127.0.0.1:3927/mcp' }),
  },
  {
    key: 'generic', cat: 'mcp', title: tr('其他 MCP Server'), icon: 'mcp',
    desc: tr('任何回傳表格資料（JSON / CSV）的 MCP server，HTTP 或 stdio。'),
    make: () => ({ name: 'MCP Server', kind: 'genericMcp', transport: 'http', endpoint: 'http://127.0.0.1:8080/mcp' }),
  },
  {
    key: 'opendata', cat: 'file', title: tr('政府開放資料（本機 CSV）'), icon: 'database',
    desc: tr('把 data.gov.tw 下載的 CSV / JSON 放進 data/opendata，每個檔案就是一個資料集。'),
    make: () => ({ name: tr('政府開放資料'), kind: 'mock', sampleDataPath: 'opendata' }),
  },
  {
    key: 'mock', cat: 'file', title: tr('範例資料'), icon: 'database',
    desc: tr('讀取 data/samples 下的 JSON 檔，用於展示與開發。'),
    make: () => ({ name: tr('範例資料'), kind: 'mock', sampleDataPath: 'samples/tableau' }),
  },
]

// 選範本時的篩選：類別＋關鍵字
const CATS: { key: PresetCat | ''; label: string }[] = [
  { key: '', label: tr('全部') }, { key: 'database', label: tr('資料庫') }, { key: 'api', label: 'REST API' }, { key: 'mcp', label: 'MCP server' }, { key: 'file', label: tr('本機檔案') },
]
const presetCat = ref<PresetCat | ''>('')
const presetSearch = ref('')
const shownPresets = computed(() => {
  const q = presetSearch.value.trim().toLowerCase()
  return presets.filter(p => (!presetCat.value || p.cat === presetCat.value) && (!q || (p.title + ' ' + p.desc).toLowerCase().includes(q)))
})

const blank = (): DataSourceConnection => ({
  id: '', name: '', kind: 'genericMcp', transport: 'http', enabled: true, endpoint: '',
  headers: [], command: '', args: [], env: [], sampleDataPath: '', timeoutSeconds: 120,
})

const form = ref<DataSourceConnection>(props.source ? JSON.parse(JSON.stringify(props.source)) : blank())
const step = ref<'preset' | 'form'>(props.source ? 'form' : 'preset')
const argsText = ref(form.value.args.join('\n'))
const testing = ref(false)
const saving = ref(false)
const test = ref<ConnectionTestResult>()
const error = ref<string>()

const kinds: { value: DataSourceKind; label: string }[] = [
  { value: 'googleToolbox', label: 'Google MCP Toolbox' },
  { value: 'tableau', label: 'Tableau MCP' },
  { value: 'genericMcp', label: tr('其他 MCP Server') },
  { value: 'mock', label: tr('本機檔案（CSV / JSON）') },
  { value: 'database', label: tr('資料庫直接連線（SQL Server / Oracle）') },
  { value: 'openApi', label: 'REST API（OpenAPI / Swagger）' },
]

const isMock = computed(() => form.value.kind === 'mock')
const isDb = computed(() => form.value.kind === 'database')
const isOpenApi = computed(() => form.value.kind === 'openApi')
// 改成資料庫類型時補上預設的連線設定
watch(() => form.value.kind, k => {
  if (k === 'database' && !form.value.database) form.value.database = blankDatabase()
  if (k === 'openApi' && !form.value.openApi) form.value.openApi = blankOpenApi()
}, { immediate: true })

function usePreset(p: Preset) {
  form.value = { ...blank(), ...p.make() } as DataSourceConnection
  argsText.value = form.value.args.join('\n')
  step.value = 'form'
}

function current(): DataSourceConnection {
  return { ...form.value, args: argsText.value.split('\n').map(s => s.trim()).filter(Boolean) }
}

function addPair(list: SecretPair[], secret = false) {
  list.push({ name: '', value: '', secret })
}

async function runTest() {
  testing.value = true
  test.value = undefined
  try {
    test.value = await api.testSource(current())
  } catch (e) {
    test.value = { ok: false, toolCount: 0, tools: [], error: errorMessage(e), elapsedMs: 0 }
  } finally {
    testing.value = false
  }
}

async function save() {
  saving.value = true
  error.value = undefined
  try {
    const c = current()
    const saved = c.id ? await api.updateSource(c) : await api.createSource(c)
    emit('saved', saved)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    saving.value = false
  }
}

function setTransport(t: McpTransportKind) {
  form.value.transport = t
}
</script>

<template>
  <Modal :title="source ? tr('編輯資料來源') : tr('新增資料來源')" :width="(isDb || isOpenApi) && step === 'form' ? '900px' : '720px'" @close="emit('close')">
    <div v-if="step === 'preset'" class="preset-step">
      <div class="preset-filter">
        <input v-model="presetSearch" :placeholder="tr('搜尋，例如 SQL Server、Swagger、Tableau')" />
        <div class="cats">
          <button v-for="c in CATS" :key="c.key" class="chip-btn" :class="{ on: presetCat === c.key }" @click="presetCat = c.key">{{ c.label }}</button>
        </div>
      </div>
      <div class="presets">
        <button v-for="p in shownPresets" :key="p.key" class="preset" @click="usePreset(p)">
          <Icon :name="p.icon" :size="26" />
          <div><b>{{ p.title }}</b><p>{{ p.desc }}</p></div>
        </button>
      </div>
      <p v-if="!shownPresets.length" class="muted small">{{ tr('沒有符合的類型。找不到的話，可以用「其他 MCP Server」連接任何 MCP server。') }}</p>
    </div>

    <div v-else class="form">
      <div class="grid2">
        <label class="field"><span>{{ tr('名稱') }}</span><input v-model="form.name" :placeholder="tr('例如：BigQuery 銷售倉儲')" /></label>
        <label class="field"><span>{{ tr('類型') }}</span>
          <select v-model="form.kind"><option v-for="k in kinds" :key="k.value" :value="k.value">{{ k.label }}</option></select>
        </label>
      </div>

      <template v-if="isMock">
        <label class="field"><span>{{ tr('範例資料夾（相對於 data/）') }}</span><input v-model="form.sampleDataPath" placeholder="samples/tableau" /></label>
      </template>

      <template v-else-if="isDb && form.database">
        <DatabaseSourceForm :source="form" :current="current" />
        <label class="field"><span>{{ tr('識別碼（報表引用，留空自動產生）') }}</span><input v-model="form.id" :disabled="!!source" :placeholder="tr('自動')" /></label>
      </template>

      <template v-else-if="isOpenApi && form.openApi">
        <OpenApiSourceForm :source="form" :current="current" />
        <label class="field"><span>{{ tr('識別碼（報表引用，留空自動產生）') }}</span><input v-model="form.id" :disabled="!!source" :placeholder="tr('自動')" /></label>
      </template>

      <template v-else>
        <div class="field">
          <span>{{ tr('連線方式') }}</span>
          <div class="seg">
            <button :class="{ on: form.transport === 'http' }" @click="setTransport('http')">HTTP（Streamable HTTP）</button>
            <button :class="{ on: form.transport === 'sse' }" @click="setTransport('sse')">{{ tr('SSE（舊版 HTTP+SSE）') }}</button>
            <button :class="{ on: form.transport === 'stdio' }" @click="setTransport('stdio')">{{ tr('stdio（由本服務啟動程序）') }}</button>
          </div>
          <small v-if="form.transport === 'http'" class="muted">{{ tr('目前的 MCP 標準。如果伺服器不支援，會自動改用舊版 SSE 再試一次。') }}</small>
          <small v-else-if="form.transport === 'sse'" class="muted">{{ tr('給還沒支援 Streamable HTTP 的舊版 MCP server，端點網址通常結尾是') }} <code>/sse</code>。</small>
        </div>

        <template v-if="form.transport === 'http' || form.transport === 'sse'">
          <label class="field"><span>{{ tr('端點 URL') }}</span><input v-model="form.endpoint" :placeholder="form.transport === 'sse' ? 'http://127.0.0.1:8000/sse' : 'http://127.0.0.1:5000/mcp'" /></label>
          <div class="field">
            <span>{{ tr('HTTP 標頭（例如 Authorization）') }}</span>
            <div v-for="(h, i) in form.headers" :key="i" class="pair">
              <input v-model="h.name" :placeholder="tr('名稱')" />
              <input v-model="h.value" :type="h.secret ? 'password' : 'text'" :placeholder="tr('值')" />
              <label class="secret"><input v-model="h.secret" type="checkbox" /> {{ tr('機密') }}</label>
              <button class="btn-icon sm" @click="form.headers.splice(i, 1)"><Icon name="close" :size="12" /></button>
            </div>
            <button class="btn sm" @click="addPair(form.headers, true)"><Icon name="plus" :size="12" /> {{ tr('新增標頭') }}</button>
          </div>
        </template>

        <template v-else>
          <label class="field"><span>{{ tr('指令') }}</span><input v-model="form.command" placeholder="npx" /></label>
          <label class="field"><span>{{ tr('參數（一行一個）') }}</span><textarea v-model="argsText" class="code" rows="3" /></label>
          <div class="field">
            <span>{{ tr('環境變數') }}</span>
            <div v-for="(e, i) in form.env" :key="i" class="pair">
              <input v-model="e.name" :placeholder="tr('名稱')" />
              <input v-model="e.value" :type="e.secret ? 'password' : 'text'" :placeholder="tr('值')" />
              <label class="secret"><input v-model="e.secret" type="checkbox" /> {{ tr('機密') }}</label>
              <button class="btn-icon sm" @click="form.env.splice(i, 1)"><Icon name="close" :size="12" /></button>
            </div>
            <button class="btn sm" @click="addPair(form.env)"><Icon name="plus" :size="12" /> {{ tr('新增環境變數') }}</button>
          </div>
        </template>

        <div class="grid2">
          <label class="field"><span>{{ tr('逾時（秒）') }}</span><input v-model.number="form.timeoutSeconds" type="number" min="5" /></label>
          <label class="field"><span>{{ tr('識別碼（報表引用，留空自動產生）') }}</span><input v-model="form.id" :disabled="!!source" :placeholder="tr('自動')" /></label>
        </div>
      </template>

      <label class="check"><input v-model="form.enabled" type="checkbox" /> {{ trc('status', '啟用') }}</label>
      <p class="muted small"><Icon name="key" :size="12" /> {{ tr('標記為「機密」的值會加密後才寫入磁碟，畫面上只顯示遮罩。 也可以填') }} <code>{{ tr('${環境變數名稱}') }}</code>{{ tr('（例如') }} <code>${TABLEAU_PAT_VALUE}</code>{{ tr('），實際值放在專案根目錄的') }} <code>.env</code>{{ tr('（不會進 git）； 參數中的') }} <code>{dataDir}</code> {{ tr('代表 data 資料夾。') }}</p>

      <div v-if="test" class="test" :class="test.ok ? 'ok' : 'bad'">
        <template v-if="test.ok">
          <Icon name="check" /> {{ tr('連線成功（{0} ms），{1}：', test.elapsedMs, isDb ? tr('目前開放 {0} 個資料表 / 查詢', test.toolCount) : isOpenApi ? tr('規格讀取成功，目前開放 {0} 個端點', test.toolCount) : tr('共 {0} 個 tools', test.toolCount)) }}
          <div class="tools"><code v-for="t in test.tools.slice(0, 40)" :key="t">{{ t }}</code></div>
        </template>
        <template v-else><Icon name="warning" /> {{ tr('連線失敗：{0}', test.error) }}</template>
      </div>
      <div v-if="error" class="test bad"><Icon name="warning" /> {{ error }}</div>
    </div>

    <template #footer>
      <button v-if="step === 'form' && !source" class="btn" @click="step = 'preset'"><Icon name="left" :size="12" /> {{ tr('選擇範本') }}</button>
      <div class="spacer" />
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <template v-if="step === 'form'">
        <button class="btn" :disabled="testing" @click="runTest"><span v-if="testing" class="spinner sm" /> {{ tr('測試連線') }}</button>
        <button class="btn primary" :disabled="saving || !form.name" @click="save">{{ tr('儲存') }}</button>
      </template>
    </template>
  </Modal>
</template>

<style scoped>
.preset-filter { display: flex; flex-direction: column; gap: 8px; margin-bottom: 12px; }
.preset-filter input { width: 100%; box-sizing: border-box; }
.cats { display: flex; gap: 6px; flex-wrap: wrap; }
.chip-btn { border: 1px solid var(--line); background: #fff; border-radius: 14px; padding: 3px 12px; font: inherit; font-size: 12px; cursor: pointer; color: var(--fg-2); }
.chip-btn:hover { border-color: var(--accent); }
.chip-btn.on { background: var(--accent); border-color: var(--accent); color: #fff; }
.presets { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
.preset { display: flex; gap: 12px; align-items: flex-start; text-align: left; border: 1px solid var(--line); background: #fff; padding: 14px; cursor: pointer; font: inherit; }
.preset:hover { border-color: var(--accent); background: #F3F9FF; }
.preset :deep(svg) { color: var(--accent); margin-top: 2px; }
.preset p { margin: 4px 0 0; font-size: 12px; color: var(--fg-2); line-height: 1.5; }
.form { display: flex; flex-direction: column; gap: 10px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.seg { display: flex; border: 1px solid var(--line); width: fit-content; }
.seg button { border: none; background: #fff; padding: 6px 12px; font-size: 12px; cursor: pointer; }
.seg button.on { background: #252423; color: #fff; }
.pair { display: grid; grid-template-columns: 1fr 1.4fr auto 24px; gap: 6px; align-items: center; margin-bottom: 4px; }
.secret { display: flex; align-items: center; gap: 4px; font-size: 12px; white-space: nowrap; }
.check { display: flex; align-items: center; gap: 6px; font-size: 13px; }
.test { padding: 10px 12px; font-size: 12px; line-height: 1.6; }
.test.ok { background: #DFF6DD; color: #0B5A0B; }
.test.bad { background: #FDE7E9; color: #A4262C; white-space: pre-wrap; }
.tools { display: flex; flex-wrap: wrap; gap: 4px; margin-top: 6px; }
.tools code { background: #fff; }
.spacer { flex: 1; }
/* 窄螢幕：範本一個一列；標頭 / 環境變數的列換行 */
@media (max-width: 700px) {
  .presets, .grid2 { grid-template-columns: 1fr; }
  .pair { grid-template-columns: 1fr auto 24px; }
  .pair > :first-child { grid-column: 1 / -1; }
}
</style>
