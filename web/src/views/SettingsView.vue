<script setup lang="ts">
import { tr, trc } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import SourceEditor from '@/components/settings/SourceEditor.vue'
import UsersPanel from '@/components/settings/UsersPanel.vue'
import AccessPanel from '@/components/settings/AccessPanel.vue'
import UploadedDatasetsPanel from '@/components/uploads/UploadedDatasetsPanel.vue'
import LoginMethodSettings from '@/components/settings/LoginMethodSettings.vue'
import EmbedSettings from '@/components/settings/EmbedSettings.vue'
import BrandingPanel from '@/components/settings/BrandingPanel.vue'
import SnapshotPanel from '@/components/settings/SnapshotPanel.vue'
import DatabaseSettings from '@/components/settings/DatabaseSettings.vue'
import { useAppStore } from '@/stores/app'
import { brand } from '@/utils/brand'
import { api, errorMessage } from '@/api/client'
import { kindLabel, isBuiltInSource, sourceKindIcon } from '@/utils/catalog'
import type { AppSettings, ConnectionTestResult, DataSourceConnection, DataSourceKind, KeyStatus, LlmModelList, LlmProvider, LlmSettings } from '@/api/types'

type Tab = 'sources' | 'public' | 'samples' | 'ai' | 'users' | 'access' | 'sso' | 'embed' | 'database' | 'branding' | 'snapshot' | 'general' | 'about'

const app = useAppStore()
/** 關於頁：作者、授權與原始碼（MIT 授權要保留版權聲明） */
const REPO = 'https://github.com/charliehsu01/FusionBI'
const AUTHOR = 'charliehsu01'
/** 主要使用的開源元件 */
const CREDITS = [
  { name: '.NET / ASP.NET Core', url: 'https://dotnet.microsoft.com/' },
  { name: 'DuckDB', url: 'https://duckdb.org/' },
  { name: 'Vue', url: 'https://vuejs.org/' },
  { name: 'Pinia', url: 'https://pinia.vuejs.org/' },
  { name: 'Apache ECharts', url: 'https://echarts.apache.org/' },
  { name: 'Vite', url: 'https://vite.dev/' },
  { name: 'Model Context Protocol', url: 'https://modelcontextprotocol.io/' },
]
const route = useRoute()
const router = useRouter()
const tab = ref<Tab>((route.query.tab as Tab) ?? 'sources')

// 資料來源清單的篩選
const srcSearch = ref('')
const srcKind = ref('')
const srcState = ref<'' | 'on' | 'off'>('')
/** 「資料來源」底下三個頁籤：公司資料來源、公開資料集、範例資料 */
const isSourceTab = computed(() => tab.value === 'sources' || tab.value === 'public' || tab.value === 'samples')
/** 「資料來源」頁籤只列公司自己的來源；內建範例在「範例資料」頁籤 */
const isSample = (s: DataSourceConnection) => isBuiltInSource(s.id) || !!s.builtIn
const tabSources = computed(() => (settings.value?.sources ?? []).filter(s => (tab.value === 'samples') === isSample(s)))
const srcKinds = computed(() => [...new Set(tabSources.value.map(s => s.kind))])
const shownSources = computed(() => {
  const q = srcSearch.value.trim().toLowerCase()
  return tabSources.value.filter(s =>
    (!srcKind.value || s.kind === srcKind.value) &&
    (srcState.value !== 'on' || s.enabled) && (srcState.value !== 'off' || !s.enabled) &&
    (!q || [s.name, s.id, s.endpoint, s.command, s.database?.host, s.openApi?.baseUrl, s.openApi?.specUrl].filter(Boolean).join(' ').toLowerCase().includes(q)))
})
const settings = ref<AppSettings>()
const editing = ref<DataSourceConnection | 'new'>()
const tests = ref<Record<string, ConnectionTestResult | 'running'>>({})
const llmTest = ref<{ ok: boolean; model?: string; reply?: string; error?: string; toolWarning?: string | null; elapsedMs: number } | 'running'>()
const health = ref<string>()

watch(tab, t => router.replace({ query: { tab: t } }))

onMounted(async () => {
  await load()
  health.value = await fetch('/healthz').then(r => r.text()).catch(() => tr('無法連線'))
})

const keys = ref<{ anthropic: KeyStatus; azureOpenAi: KeyStatus; azureFoundry: KeyStatus; openAi?: KeyStatus }>()

async function load() {
  settings.value = await api.settings()
  keys.value = await api.llmKeyStatus().catch(() => undefined)
  family.value = familyOf(settings.value.llm)
  void loadModels()
}

// ── 模型使用權限：已儲存、連線設定好的模型（伺服器算，含環境變數的金鑰） ──
const models = ref<LlmModelList>()
async function loadModels() {
  models.value = await api.aiModels().catch(() => undefined)
}
/** 其他模型：一行一個（也接受逗號） */
const extraText = (x?: { extraModels?: string[] } | null) => (x?.extraModels ?? []).join('\n')
function setExtra(x: { extraModels?: string[] } | null | undefined, text: string) {
  if (x) x.extraModels = [...new Set(text.split(/[\n,，]/).map(v => v.trim()).filter(Boolean))]
}
/** 一般使用者的預設模型（沒指定 = 清單第一個：使用中的供應商的主要模型） */
const defaultId = computed(() => (settings.value?.llm.defaultModel && models.value?.models.some(m => m.id === settings.value!.llm.defaultModel) ? settings.value.llm.defaultModel : models.value?.models[0]?.id))
function setDefault(id: string) {
  if (settings.value) settings.value.llm.defaultModel = id === models.value?.models[0]?.id ? null : id
}
const allowed = (id: string) => (settings.value?.llm.reportAdminModels ?? []).includes(id)
function toggleAllowed(id: string, on: boolean) {
  if (!settings.value) return
  const list = new Set(settings.value.llm.reportAdminModels ?? [])
  if (on) list.add(id); else list.delete(id)
  settings.value.llm.reportAdminModels = [...list]
}

// ── AI 模型：先選三大類（OpenAI / Azure / Claude），再選連線方式 ──
type Family = 'openai' | 'azure' | 'claude' | 'none'
const family = ref<Family>('none')
function familyOf(llm: LlmSettings): Family {
  switch (llm.provider) {
    case 'openAi': return 'openai'
    case 'azureOpenAi': return 'azure'
    case 'anthropic': return 'claude'
    // Foundry 上的 Claude 歸在 Claude；其他 Foundry 模型歸在 Azure
    case 'azureFoundry': return llm.azureFoundry?.protocol === 'anthropicMessages' ? 'claude' : 'azure'
    default: return 'none'
  }
}
const families: { id: Exclude<Family, 'none'>; title: string; desc: string }[] = [
  { id: 'openai', title: 'OpenAI', desc: tr('GPT 系列，用 platform.openai.com 的 API 金鑰') },
  { id: 'azure', title: 'Azure', desc: tr('Azure OpenAI 或 Azure AI Foundry 上部署的模型') },
  { id: 'claude', title: 'Claude', desc: tr('Anthropic Claude：直接用 API，或透過 Azure AI Foundry') },
]
type Option = { provider: LlmProvider; title: string; desc: string }
const options: Record<'azure' | 'claude', Option[]> = {
  azure: [
    { provider: 'azureOpenAi', title: 'Azure OpenAI', desc: tr('在 Azure OpenAI 資源部署的 GPT 模型（*.openai.azure.com）') },
    { provider: 'azureFoundry', title: 'Azure AI Foundry', desc: tr('Foundry 上的 GPT、DeepSeek、Grok、Llama、Mistral 等（*.services.ai.azure.com）') },
  ],
  claude: [
    { provider: 'anthropic', title: 'Anthropic API', desc: tr('用 console.anthropic.com 的 API 金鑰直接連線') },
    { provider: 'azureFoundry', title: tr('透過 Azure AI Foundry'), desc: tr('公司的 Claude 部署在 Azure AI Foundry 上') },
  ],
}
function chooseFamily(f: Family) {
  family.value = f
  if (f === 'none') return setProvider('none')
  if (f === 'openai') return setProvider('openAi')
  // 已經在這一類裡就維持原本的連線方式，否則選第一個
  const current = settings.value && familyOf(settings.value.llm)
  if (current !== f) chooseOption(options[f][0].provider)
}
function chooseOption(p: LlmProvider) {
  setProvider(p)
  // Foundry：在 Azure 類別用 OpenAI 相容協定，在 Claude 類別用 Anthropic 協定
  if (p === 'azureFoundry' && settings.value) settings.value.llm.azureFoundry.protocol = family.value === 'claude' ? 'anthropicMessages' : 'openAiV1'
}
const optionOn = (p: LlmProvider) => settings.value?.llm.provider === p

function keyText(k?: KeyStatus) {
  if (!k) return ''
  switch (k.source) {
    case 'settings': return tr('目前使用：設定頁儲存的金鑰 {0}（{1} 字元）', k.hint, k.length)
    case 'env': return tr('目前使用：環境變數 {0}（.env）→ {1}（{2} 字元）', k.envVar, k.hint, k.length)
    case 'missing': return tr('找不到環境變數 {0}：請確認 .env 已填寫並執行 bash restart.sh', k.envVar)
    default: return tr('尚未設定金鑰。可在上方貼上，或在 .env 設定 {0} 後執行 bash restart.sh', k.envVar)
  }
}

async function testSource(s: DataSourceConnection) {
  tests.value[s.id] = 'running'
  tests.value[s.id] = await api.testSource(s).catch(e => ({ ok: false, toolCount: 0, tools: [], error: errorMessage(e), elapsedMs: 0 }))
}

async function toggle(s: DataSourceConnection) {
  s.enabled = !s.enabled
  await api.updateSource(s)
  await afterSourceChange()
}

async function remove(s: DataSourceConnection) {
  if (!confirm(tr('刪除資料來源「{0}」？使用它的報表將無法取資料。', s.name))) return
  await api.deleteSource(s.id)
  await afterSourceChange()
}

async function afterSourceChange() {
  editing.value = undefined
  await load()
  await app.loadStatus()
  void app.loadCatalog(true)
}

function setProvider(p: LlmProvider) {
  if (settings.value) {
    settings.value.llm.provider = p
    // 舊版設定檔沒有 Foundry 區段
    settings.value.llm.azureFoundry ??= { endpoint: '', protocol: 'openAiV1', model: '', authMode: 'apiKey' }
    settings.value.llm.openAi ??= { model: 'gpt-6.2-sol', baseUrl: 'https://api.openai.com/v1' }
  }
}

const loadingGuide = ref(false)
const builtInGuide = ref<string>()
/** 編輯框裡的內容和內建規範不同才算自訂（後端也只在不同時才存） */
const guideCustomized = computed(() => {
  const g = settings.value?.llm.designGuide?.trim()
  return !!g && g !== builtInGuide.value?.trim()
})
/** 把內建的設計規範載入編輯框，方便在它的基礎上修改 */
async function loadGuide() {
  if (!settings.value) return
  if (settings.value.llm.designGuide && !confirm(tr('會用內建規範取代目前編輯框裡的內容，確定嗎？'))) return
  loadingGuide.value = true
  try {
    builtInGuide.value = (await api.designGuide()).default
    settings.value.llm.designGuide = builtInGuide.value
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    loadingGuide.value = false
  }
}

async function saveLlm() {
  if (!settings.value) return
  try {
    settings.value.llm = await api.saveLlm(settings.value.llm)
    await app.loadStatus()
    keys.value = await api.llmKeyStatus().catch(() => undefined)
    await loadModels()
    app.notify('success', tr('AI 模型設定已儲存'))
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

async function testLlm() {
  if (!settings.value) return
  llmTest.value = 'running'
  llmTest.value = await api.testLlm(settings.value.llm).catch(e => ({ ok: false, error: errorMessage(e), elapsedMs: 0 }))
}

async function saveGeneral() {
  if (!settings.value) return
  try {
    settings.value.general = await api.saveGeneral(settings.value.general)
    app.notify('success', tr('已儲存'))
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const claudeModels = ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5']
/** OpenAI 目前的模型（可以自己輸入其他名稱） */
const openAiModels = [
  { id: 'gpt-6.2-sol', label: tr('一般用途（建議）') },
  { id: 'gpt-6.3-astra', label: tr('最強，適合複雜推理，較貴') },
  { id: 'gpt-6.1-terra', label: tr('較快、較便宜') },
  { id: 'gpt-6-luna', label: tr('最便宜，適合大量簡單工作') },
]
</script>

<template>
  <div class="settings">
    <nav class="nav">
      <h1>{{ tr('設定') }}</h1>
      <button :class="{ on: isSourceTab }" @click="tab = 'sources'"><Icon name="plug" /> {{ tr('資料來源') }}</button>
      <button :class="{ on: tab === 'ai' }" @click="tab = 'ai'"><Icon name="sparkle" /> {{ tr('AI 模型') }}</button>
      <button :class="{ on: tab === 'general' }" @click="tab = 'general'"><Icon name="settings" /> {{ trc('settings', '一般') }}</button>
      <button :class="{ on: tab === 'users' }" @click="tab = 'users'"><Icon name="key" /> {{ tr('使用者') }}</button>
      <button :class="{ on: tab === 'access' }" @click="tab = 'access'"><Icon name="shield" /> {{ tr('角色與權限') }}</button>
      <button :class="{ on: tab === 'sso' }" @click="tab = 'sso'"><Icon name="key" /> {{ tr('登入方式') }}</button>
      <button :class="{ on: tab === 'embed' }" @click="tab = 'embed'"><Icon name="focus" /> {{ tr('嵌入') }}</button>
      <button :class="{ on: tab === 'snapshot' }" @click="tab = 'snapshot'"><Icon name="image" /> {{ tr('快照') }}</button>
      <button :class="{ on: tab === 'database' }" @click="tab = 'database'"><Icon name="table" /> {{ tr('資料庫') }}</button>
      <button :class="{ on: tab === 'branding' }" @click="tab = 'branding'"><Icon name="palette" /> {{ tr('品牌') }}</button>
      <button :class="{ on: tab === 'about' }" @click="tab = 'about'"><Icon name="info" /> {{ tr('關於') }}</button>
    </nav>

    <main v-if="settings" class="content">
      <!-- 資料來源 -->
      <div v-if="isSourceTab" class="subtabs" role="tablist">
        <button role="tab" :aria-selected="tab === 'sources'" :class="{ on: tab === 'sources' }" @click="tab = 'sources'"><Icon name="plug" :size="14" /> {{ tr('公司資料來源') }}</button>
        <button role="tab" :aria-selected="tab === 'public'" :class="{ on: tab === 'public' }" @click="tab = 'public'"><Icon name="table" :size="14" /> {{ tr('公開資料集') }}</button>
        <button role="tab" :aria-selected="tab === 'samples'" :class="{ on: tab === 'samples' }" @click="tab = 'samples'"><Icon name="data" :size="14" /> {{ tr('範例資料') }}</button>
      </div>
      <section v-if="tab === 'sources' || tab === 'samples'">
        <div v-if="tab === 'sources'" class="head">
          <div>
            <h2>{{ tr('公司資料來源') }}</h2>
            <p class="muted">{{ tr('公司自己的資料來源：MCP server、資料庫、REST API（OpenAPI）。每個工具都會成為可用的資料集，並可在報表中跨來源融合。只有系統管理員能新增與修改連線；一般員工依角色使用（在「角色與權限」設定）。') }}</p>
          </div>
          <button class="btn primary" @click="editing = 'new'"><Icon name="plus" /> {{ tr('新增資料來源') }}</button>
        </div>
        <div v-else class="head">
          <div>
            <h2>{{ tr('範例資料') }}</h2>
            <p class="muted">{{ tr('系統內建的練習資料，都存在這台伺服器上，不需要帳號，也不會用到公司的資料；示範報表都用它們，所有人都能用、不受角色限制。不能修改或刪除，不需要時可以停用（停用後用到它的示範報表會沒有資料）。') }}</p>
          </div>
        </div>

        <div v-if="tabSources.length > 3" class="src-filters">
          <input v-model="srcSearch" :placeholder="tr('搜尋名稱、識別碼或網址')" />
          <select v-if="tab === 'sources'" v-model="srcKind"><option value="">{{ tr('全部類型') }}</option><option v-for="k in srcKinds" :key="k" :value="k">{{ kindLabel[k as DataSourceKind] ?? k }}</option></select>
          <select v-model="srcState"><option value="">{{ tr('全部狀態') }}</option><option value="on">{{ tr('啟用中') }}</option><option value="off">{{ tr('已停用') }}</option></select>
          <span class="muted small">{{ shownSources.length }} / {{ tabSources.length }}</span>
        </div>
        <div v-for="s in shownSources" :key="s.id" class="source" :class="{ off: !s.enabled }">
          <div class="src-icon"><Icon :name="sourceKindIcon(s.kind, s.id)" :size="22" /></div>
          <div class="info">
            <div class="name"><b>{{ s.name }}</b> <span v-if="isBuiltInSource(s.id)" class="tag lock" :title="tr('內建範例：資料都在這台伺服器上，不能修改或刪除，只能啟用 / 停用')">{{ tr('🔒 內建範例') }}</span><template v-else><span class="tag">{{ kindLabel[s.kind] }}</span> <span v-if="s.builtIn" class="tag lock" :title="tr('內建：不能修改或刪除，只能啟用 / 停用')">{{ tr('🔒 內建') }}</span></template> <span v-if="!s.enabled" class="tag">{{ tr('已停用') }}</span></div>
            <div v-if="isBuiltInSource(s.id)" class="muted small">{{ tr('內建範例資料，存在這台伺服器上，給大家練習與示範用') }}</div>
            <div v-else class="muted small mono">
              {{ s.id }} ·
              <template v-if="s.kind === 'mock'">data/{{ s.sampleDataPath }}</template>
              <template v-else-if="s.kind === 'database'">{{ s.database?.engine === 'oracle' ? 'Oracle' : 'SQL Server' }} {{ s.database?.host }}</template>
              <template v-else-if="s.kind === 'openApi'">{{ tr('REST API {0} · {1} 個端點', s.openApi?.baseUrl || s.openApi?.specUrl || tr('（上傳的規格檔）'), s.openApi?.operations.length ?? 0) }}</template>
              <template v-else-if="s.transport === 'http'">HTTP {{ s.endpoint }}</template>
              <template v-else-if="s.transport === 'sse'">SSE {{ s.endpoint }}</template>
              <template v-else>stdio {{ s.command }} {{ s.args.join(' ') }}</template>
            </div>
            <div v-if="tests[s.id] === 'running'" class="small"><span class="spinner sm" /> {{ tr('測試中…') }}</div>
            <div v-else-if="tests[s.id]" class="small" :class="(tests[s.id] as ConnectionTestResult).ok ? 'ok' : 'bad'">
              <template v-if="(tests[s.id] as ConnectionTestResult).ok">{{ tr('✓ 連線成功，{0} 個 tools（{1} ms）', (tests[s.id] as ConnectionTestResult).toolCount, (tests[s.id] as ConnectionTestResult).elapsedMs) }}</template>
              <ErrorHint v-else :error="(tests[s.id] as ConnectionTestResult).error ?? tr('連線失敗')" compact />
            </div>
          </div>
          <div class="actions">
            <button class="btn sm" @click="testSource(s)">{{ tr('測試') }}</button>
            <button class="btn sm" @click="toggle(s)">{{ s.enabled ? tr('停用') : tr('啟用') }}</button>
            <template v-if="!s.builtIn">
              <button class="btn sm" @click="editing = s"><Icon name="edit" :size="12" /> {{ tr('編輯') }}</button>
              <button class="btn-icon" :title="tr('刪除')" @click="remove(s)"><Icon name="trash" /></button>
            </template>
          </div>
        </div>
        <p v-if="!tabSources.length" class="muted">{{ tab === 'sources' ? tr('還沒有公司的資料來源。按「新增資料來源」連接 MCP server、資料庫或 REST API。') : tr('沒有內建範例資料。') }}</p>
        <p v-else-if="!shownSources.length" class="muted">{{ tr('沒有符合的資料來源。') }}<a href="#" @click.prevent="srcSearch = ''; srcKind = ''; srcState = ''">{{ tr('清除篩選') }}</a></p>
      </section>
      <UploadedDatasetsPanel v-else-if="tab === 'public'" mode="public" />

      <!-- AI 模型 -->
      <section v-else-if="tab === 'ai'" class="narrow">
        <h2>{{ tr('AI 模型') }}</h2>
        <p class="muted">{{ tr('用於自然語言問答（Copilot）與自動組合報表。報表存檔後的執行不會呼叫 AI。') }}</p>

        <div class="step-label"><span class="num">1</span> {{ tr('選擇 AI 服務') }}</div>
        <div class="providers">
          <button v-for="f in families" :key="f.id" class="provider" :class="{ on: family === f.id }" @click="chooseFamily(f.id)">
            <b>{{ f.title }}</b><span>{{ f.desc }}</span>
          </button>
        </div>
        <button class="link off-ai" :class="{ on: family === 'none' }" @click="chooseFamily('none')">
          {{ family === 'none' ? tr('✓ 目前不使用 AI（Copilot 與 AI 建立報表會停用）') : tr('不使用 AI') }}
        </button>

        <template v-if="family === 'azure' || family === 'claude'">
          <div class="step-label"><span class="num">2</span> {{ tr('連線方式') }}</div>
          <div class="sub-options">
            <button v-for="o in options[family]" :key="o.provider" class="sub" :class="{ on: optionOn(o.provider) }" @click="chooseOption(o.provider)">
              <span class="radio" /><span><b>{{ o.title }}</b><small>{{ o.desc }}</small></span>
            </button>
          </div>
        </template>
        <div v-if="family !== 'none'" class="step-label"><span class="num">{{ family === 'openai' ? 2 : 3 }}</span> {{ tr('填寫設定') }}</div>

        <div v-if="settings.llm.provider === 'azureOpenAi'" class="card">
          <label class="field"><span>{{ tr('端點') }}</span><input v-model="settings.llm.azureOpenAi.endpoint" :placeholder="tr('https://你的資源.openai.azure.com')" /></label>
          <label class="field"><span>{{ tr('API 金鑰') }}</span><input v-model="settings.llm.azureOpenAi.apiKey" type="password" :placeholder="tr('輸入金鑰')" autocomplete="off" /></label>
          <div v-if="keys" class="keyst" :class="keys.azureOpenAi.source"><Icon name="key" :size="12" /> {{ keyText(keys.azureOpenAi) }}</div>
          <div class="grid2">
            <label class="field"><span>{{ tr('部署名稱') }}</span><input v-model="settings.llm.azureOpenAi.deployment" :placeholder="tr('例如 gpt-4.1')" /></label>
            <label class="field"><span>{{ tr('API 版本') }}</span><input v-model="settings.llm.azureOpenAi.apiVersion" /></label>
          </div>
          <label class="field"><span>{{ tr('其他模型（選填，一行一個）') }}</span>
            <textarea class="extra" rows="2" :value="extraText(settings.llm.azureOpenAi)" spellcheck="false" :placeholder="tr('同一組金鑰可以用的其他模型或部署名稱，給報表管理員、系統管理員在 Copilot 切換')" @change="e => setExtra(settings!.llm.azureOpenAi, (e.target as HTMLTextAreaElement).value)" />
          </label>
        </div>

        <div v-if="settings.llm.provider === 'azureFoundry' && settings.llm.azureFoundry" class="card">
          <label class="field"><span>{{ tr('端點（Foundry 資源網址）') }}</span><input v-model="settings.llm.azureFoundry.endpoint" :placeholder="tr('https://你的資源.services.ai.azure.com')" /></label>
          <small class="muted">{{ tr('貼上 Foundry 入口網站顯示的網址即可，後面的 /models、/openai/v1、/anthropic 會自動處理。') }}</small>
          <label class="field"><span>{{ tr('部署名稱') }}</span><input v-model="settings.llm.azureFoundry.model" :placeholder="settings.llm.azureFoundry.protocol === 'anthropicMessages' ? tr('例如 claude-sonnet-5-5') : tr('例如 gpt-6.2-sol、DeepSeek-V3.2')" /></label>
          <label class="field"><span>{{ tr('其他模型（選填，一行一個）') }}</span>
            <textarea class="extra" rows="2" :value="extraText(settings.llm.azureFoundry)" spellcheck="false" :placeholder="tr('同一組金鑰可以用的其他模型或部署名稱，給報表管理員、系統管理員在 Copilot 切換')" @change="e => setExtra(settings!.llm.azureFoundry, (e.target as HTMLTextAreaElement).value)" />
          </label>
          <label class="field"><span>{{ tr('驗證方式') }}</span>
            <select v-model="settings.llm.azureFoundry.authMode">
              <option value="apiKey">{{ tr('API 金鑰') }}</option>
              <option value="entraId">{{ tr('Microsoft Entra ID（服務主體或受控識別，不用金鑰）') }}</option>
            </select>
          </label>
          <template v-if="settings.llm.azureFoundry.authMode === 'apiKey'">
            <label class="field"><span>{{ tr('API 金鑰') }}</span><input v-model="settings.llm.azureFoundry.apiKey" type="password" :placeholder="tr('留空 = 使用 .env 的 AZURE_FOUNDRY_API_KEY')" autocomplete="off" /></label>
            <div v-if="keys?.azureFoundry" class="keyst" :class="keys.azureFoundry.source"><Icon name="key" :size="12" /> {{ keyText(keys.azureFoundry) }}</div>
          </template>
          <template v-else>
            <small class="muted">
              {{ tr('在 Azure 上執行（App Service、VM）且已開啟受控識別時，下面三欄可以留空。在公司內部的 IIS 上執行時，請建立應用程式註冊（服務主體）並填入； 服務主體或受控識別需要在 Foundry 資源上有「Azure AI User」或「Cognitive Services User」角色。') }}
            </small>
            <div class="grid2">
              <label class="field"><span>{{ tr('租用戶識別碼（Tenant ID）') }}</span><input v-model="settings.llm.azureFoundry.tenantId" :placeholder="tr('留空 = AZURE_TENANT_ID 或受控識別')" /></label>
              <label class="field"><span>{{ tr('用戶端識別碼（Client ID）') }}</span><input v-model="settings.llm.azureFoundry.clientId" :placeholder="tr('留空 = AZURE_CLIENT_ID')" /></label>
            </div>
            <label class="field"><span>{{ tr('用戶端密碼（Client secret 的「值」）') }}</span><input v-model="settings.llm.azureFoundry.clientSecret" type="password" :placeholder="tr('留空 = AZURE_CLIENT_SECRET 或受控識別')" autocomplete="off" /></label>
          </template>
        </div>

        <div v-if="settings.llm.provider === 'openAi' && settings.llm.openAi" class="card">
          <label class="field"><span>{{ tr('API 金鑰') }}</span><input v-model="settings.llm.openAi.apiKey" type="password" :placeholder="tr('sk-…（留空 = 使用 .env 的 OPENAI_API_KEY）')" autocomplete="off" /></label>
          <div v-if="keys?.openAi" class="keyst" :class="keys.openAi.source"><Icon name="key" :size="12" /> {{ keyText(keys.openAi) }}</div>
          <div class="grid2">
            <label class="field"><span>{{ tr('模型') }}</span>
              <input v-model="settings.llm.openAi.model" list="openai-models" placeholder="gpt-6.2-sol" />
              <datalist id="openai-models"><option v-for="m in openAiModels" :key="m.id" :value="m.id">{{ m.label }}</option></datalist>
            </label>
            <label class="field"><span>{{ tr('API 位址') }}</span><input v-model="settings.llm.openAi.baseUrl" placeholder="https://api.openai.com/v1" /></label>
          </div>
          <small class="muted">{{ tr('模型清單可以直接輸入其他名稱。API 位址也可以改成公司內部相容 OpenAI 的 API 閘道。') }}</small>
          <label class="field"><span>{{ tr('其他模型（選填，一行一個）') }}</span>
            <textarea class="extra" rows="2" :value="extraText(settings.llm.openAi)" spellcheck="false" :placeholder="tr('同一組金鑰可以用的其他模型或部署名稱，給報表管理員、系統管理員在 Copilot 切換')" @change="e => setExtra(settings!.llm.openAi, (e.target as HTMLTextAreaElement).value)" />
          </label>
          <div class="grid2">
            <label class="field"><span>{{ tr('組織識別碼（選填）') }}</span><input v-model="settings.llm.openAi.organization" placeholder="org-…" /></label>
            <label class="field"><span>{{ tr('專案識別碼（選填）') }}</span><input v-model="settings.llm.openAi.project" placeholder="proj_…" /></label>
          </div>
        </div>

        <div v-if="settings.llm.provider === 'anthropic'" class="card">
          <label class="field"><span>{{ tr('API 金鑰') }}</span><input v-model="settings.llm.anthropic.apiKey" type="password" :placeholder="tr('留空 = 使用 .env 的 ANTHROPIC_API_KEY')" autocomplete="off" /></label>
          <div v-if="keys" class="keyst" :class="keys.anthropic.source"><Icon name="key" :size="12" /> {{ keyText(keys.anthropic) }}</div>
          <div class="grid2">
            <label class="field"><span>{{ tr('模型') }}</span>
              <input v-model="settings.llm.anthropic.model" list="claude-models" />
              <datalist id="claude-models"><option v-for="m in claudeModels" :key="m" :value="m" /></datalist>
            </label>
            <label class="field"><span>{{ tr('API 位址') }}</span><input v-model="settings.llm.anthropic.baseUrl" /></label>
          </div>
          <label class="field"><span>{{ tr('其他模型（選填，一行一個）') }}</span>
            <textarea class="extra" rows="2" :value="extraText(settings.llm.anthropic)" spellcheck="false" :placeholder="tr('同一組金鑰可以用的其他模型或部署名稱，給報表管理員、系統管理員在 Copilot 切換')" @change="e => setExtra(settings!.llm.anthropic, (e.target as HTMLTextAreaElement).value)" />
          </label>
        </div>

        <div v-if="settings.llm.provider !== 'none'" class="card perms">
          <h3>{{ tr('模型使用權限') }}</h3>
          <p class="muted small">{{ tr('一般使用者一律用「預設」的模型。報表管理員可以在 Copilot 切換打勾的模型；系統管理員可以切換所有模型。這裡列出已儲存、連線設定好的模型：要加其他供應商，切換到上面的供應商填好後儲存（使用中的供應商會跟著變，預設模型可以在這裡改回來）。') }}</p>
          <table v-if="models?.models.length" class="ptable">
            <thead><tr><th>{{ tr('模型') }}</th><th class="c">{{ tr('一般使用者的預設') }}</th><th class="c">{{ tr('報表管理員可以用') }}</th></tr></thead>
            <tbody>
              <tr v-for="m in models.models" :key="m.id">
                <td><b>{{ m.model }}</b><span class="muted small"> · {{ m.label.split(' · ')[0] }}</span></td>
                <td class="c"><input type="radio" name="default-model" :checked="defaultId === m.id" :aria-label="tr('{0} 設為預設', m.model)" @change="setDefault(m.id)" /></td>
                <td class="c">
                  <span v-if="defaultId === m.id" class="muted small" :title="tr('預設模型大家都能用')">{{ tr('預設') }}</span>
                  <input v-else type="checkbox" :checked="allowed(m.id)" :aria-label="tr('報表管理員可以用 {0}', m.model)" @change="e => toggleAllowed(m.id, (e.target as HTMLInputElement).checked)" />
                </td>
              </tr>
            </tbody>
          </table>
          <p v-else class="muted small">{{ tr('還沒有設定好的模型。填好上面的連線設定並儲存後，這裡會列出可以用的模型。') }}</p>
        </div>

        <details v-if="settings.llm.provider !== 'none'" class="card advanced">
          <summary>{{ tr('進階') }}</summary>
          <div class="grid2">
            <label class="field"><span>{{ tr('Temperature（留空不送；推理模型請留空）') }}</span>
              <input :value="settings.llm.temperature ?? ''" type="number" step="0.1" min="0" max="2"
                     @change="e => (settings!.llm.temperature = (e.target as HTMLInputElement).value === '' ? null : Number((e.target as HTMLInputElement).value))" />
            </label>
            <label class="field"><span>{{ tr('最大輸出 tokens（Claude）') }}</span><input v-model.number="settings.llm.maxOutputTokens" type="number" min="256" /></label>
          </div>
        </details>

        <details v-if="settings.llm.provider !== 'none'" class="card advanced guide">
          <summary>{{ tr('報表設計規範') }} <span class="muted small">{{ guideCustomized ? tr('（已自訂）') : tr('（使用內建規範）') }}</span></summary>
          <p class="muted small">
            {{ tr('AI 產生報表時遵守的版面、圖表選擇與用字原則（Markdown）。可以改成公司自己的規範，例如固定的指標名稱、配色、哪些圖不要用。留空就使用內建規範。') }}
          </p>
          <textarea v-model="settings.llm.designGuide" class="code guide-text" spellcheck="false" maxlength="8000"
                    :placeholder="tr('留空 = 使用內建的報表設計規範。按「載入內建規範」可以在內建的基礎上修改。')" />
          <div class="row">
            <button class="btn sm" :disabled="loadingGuide" @click="loadGuide">{{ tr('載入內建規範') }}</button>
            <button class="btn sm" :disabled="!settings.llm.designGuide" @click="settings.llm.designGuide = null">{{ tr('還原為內建規範') }}</button>
            <span class="muted small">{{ tr('{0} / 8,000 字；改完記得按下方「儲存」', (settings.llm.designGuide ?? '').length.toLocaleString()) }}</span>
          </div>
        </details>

        <div class="row">
          <button class="btn" :disabled="settings.llm.provider === 'none' || llmTest === 'running'" @click="testLlm">
            <span v-if="llmTest === 'running'" class="spinner sm" /> {{ tr('測試連線') }}
          </button>
          <button class="btn primary" @click="saveLlm">{{ tr('儲存') }}</button>
        </div>
        <div v-if="llmTest && llmTest !== 'running'" class="result" :class="llmTest.ok ? 'ok' : 'bad'">
          <template v-if="llmTest.ok">{{ tr('✓ {0} 回應：「{1}」（{2} ms）', llmTest.model, llmTest.reply, llmTest.elapsedMs) }}
            <div v-if="llmTest.toolWarning" class="toolwarn">⚠ {{ llmTest.toolWarning }}</div>
            <div v-else class="muted small">{{ tr('工具呼叫（function calling）正常，可以使用 Copilot 與 AI 建立報表。') }}</div>
          </template>
          <ErrorHint v-else :error="llmTest.error ?? tr('連線失敗')" />
        </div>
        <p class="muted small"><Icon name="key" :size="12" /> {{ tr('金鑰加密儲存於伺服器（data/settings.json），不會回傳到瀏覽器。') }}</p>
      </section>

      <!-- 一般 -->
      <UsersPanel v-else-if="tab === 'users'" />
      <AccessPanel v-else-if="tab === 'access'" />
      <LoginMethodSettings v-else-if="tab === 'sso'" />
      <EmbedSettings v-else-if="tab === 'embed'" />
      <DatabaseSettings v-else-if="tab === 'database'" />
      <BrandingPanel v-else-if="tab === 'branding'" />
      <SnapshotPanel v-else-if="tab === 'snapshot'" />

      <section v-else-if="tab === 'general'" class="narrow">
        <h2>{{ trc('settings', '一般') }}</h2>
        <div class="card">
          <label class="field"><span>{{ tr('資料快取（秒）：同樣的 tool 與參數在此時間內不重新向資料來源取資料') }}</span><input v-model.number="settings.general.dataCacheSeconds" type="number" min="0" /></label>
          <label class="field"><span>{{ tr('每個視覺效果最多顯示列數') }}</span><input v-model.number="settings.general.maxRowsPerVisual" type="number" min="10" /></label>
          <label class="field"><span>{{ tr('每次 tool 呼叫最多載入列數') }}</span><input v-model.number="settings.general.maxRowsPerDataset" type="number" min="100" /></label>
          <label class="field"><span>{{ tr('自訂資料集：單一上傳檔案上限（MB）') }}</span><input v-model.number="settings.general.uploadMaxFileMb" type="number" min="1" max="1000" /></label>
          <label class="field"><span>{{ tr('自訂資料集：每人上傳空間（MB，管理員不受限）') }}</span><input v-model.number="settings.general.uploadQuotaMbPerUser" type="number" min="0" /></label>
          <label class="toggle-row"><input v-model="settings.general.allowPersonalDatabases" type="checkbox" />
            <span><b>{{ tr('允許使用者連線自己的資料庫') }}</b><br /><span class="muted small">{{ tr('在「個人資料」用自己的帳號密碼連 SQL Server / Oracle，建立資料集並分享給別人（只能讀取）。關閉後，已經建立的資料庫資料集也會停止查詢。') }}</span></span>
          </label>
          <label class="field"><span>{{ tr('Copilot 每次問答最多工具步驟') }}</span><input v-model.number="settings.general.maxAgentSteps" type="number" min="2" max="30" /></label>
        </div>
        <button class="btn primary" @click="saveGeneral">{{ tr('儲存') }}</button>
      </section>

      <!-- 關於 -->
      <section v-else class="narrow">
        <h2>{{ tr('關於 {0}', brand.name) }}</h2>
        <p v-if="brand.name !== 'FusionBI'" class="muted based">{{ tr('以 FusionBI 為基礎') }}</p>

        <div class="card about credit">
          <dl>
            <dt>{{ tr('作者') }}</dt>
            <dd><a :href="`https://github.com/${AUTHOR}`" target="_blank" rel="noopener">{{ AUTHOR }}</a></dd>
            <dt>{{ tr('授權') }}</dt>
            <dd><a :href="`${REPO}/blob/main/LICENSE`" target="_blank" rel="noopener">MIT License</a><span class="muted"> · Copyright (c) 2026 {{ AUTHOR }}</span></dd>
            <dt>{{ tr('原始碼') }}</dt>
            <dd><a :href="REPO" target="_blank" rel="noopener">github.com/charliehsu01/FusionBI</a></dd>
            <dt>{{ tr('問題回報') }}</dt>
            <dd><a :href="`${REPO}/issues`" target="_blank" rel="noopener">{{ tr('到 GitHub 開 issue') }}</a></dd>
          </dl>
          <p class="muted small">{{ tr('使用的開源元件：') }}<template v-for="(c, i) in CREDITS" :key="c.name"><a :href="c.url" target="_blank" rel="noopener">{{ c.name }}</a>{{ i < CREDITS.length - 1 ? '、' : '' }}</template></p>
        </div>

        <div class="card about">
          <div><b>{{ tr('版本') }}</b> {{ app.status?.version }}</div>
          <div><b>{{ tr('健康檢查') }}</b> <code>/healthz</code>：{{ health }}</div>
          <div><b>{{ tr('架構') }}</b></div>
          <ul>
            <li><b>Domain</b>{{ tr('：報表規格、資料來源、語意模型（純模型，無相依）') }}</li>
            <li><b>Application</b>{{ tr('：報表執行、目錄、AI 問答與報表產生（只依賴抽象介面）') }}</li>
            <li><b>Infrastructure</b>{{ tr('：MCP client（HTTP / stdio）、Toolbox / Tableau connectors、DuckDB 融合引擎、Azure OpenAI / Claude / Foundry、後台儲存（資料夾 / SQLite / SQL Server）與金鑰加密') }}</li>
            <li><b>Api</b>{{ tr('：ASP.NET Core Minimal API、ProblemDetails、健康檢查') }}</li>
            <li><b>Web</b>：Vue 3 + TypeScript + Pinia + ECharts</li>
          </ul>
        </div>
      </section>
    </main>

    <SourceEditor v-if="editing" :source="editing === 'new' ? undefined : editing" @close="editing = undefined" @saved="afterSourceChange" />
  </div>
</template>

<style scoped>
.toggle-row { display: flex; gap: 8px; align-items: flex-start; margin: 4px 0 10px; font-size: 12.5px; line-height: 1.55; cursor: pointer; }
.toggle-row input { margin-top: 3px; }
.guide-text { width: 100%; box-sizing: border-box; min-height: 280px; font-size: 12px; line-height: 1.6; resize: vertical; }
.guide p { margin: 6px 0; }
.settings { flex: 1; display: flex; min-height: 0; min-width: 0; background: #FAF9F8; }
.nav { width: 220px; background: #fff; border-right: 1px solid var(--line); padding: 20px 8px; display: flex; flex-direction: column; gap: 2px; }
.nav h1 { font-size: 20px; font-weight: 600; margin: 0 12px 16px; }
.nav button { display: flex; gap: 10px; align-items: center; border: none; background: none; padding: 9px 12px; font-size: 14px; cursor: pointer; text-align: left; border-radius: 4px; }
.nav button:hover { background: #F3F2F1; }
.nav button.on { background: #EDEBE9; font-weight: 600; box-shadow: inset 3px 0 0 var(--brand); }
.content { flex: 1; min-width: 0; overflow-y: auto; padding: 24px 32px; }
/* 寬螢幕：設定內容限制寬度並置中，按鈕不會離文字太遠 */
.content > * { max-width: 1440px; margin-left: auto; margin-right: auto; }
.narrow { max-width: 960px; }
h2 { margin: 0 0 6px; font-size: 20px; font-weight: 600; }
.head { display: flex; justify-content: space-between; align-items: flex-start; gap: 24px; margin-bottom: 16px; }
.head p { margin: 4px 0 0; max-width: 720px; line-height: 1.6; }
.tag.lock { background: #FFF4CE; color: #5C4A00; }
.subtabs { display: flex; gap: 2px; border-bottom: 1px solid var(--line); margin-bottom: 18px; }
.subtabs button { border: none; background: none; padding: 9px 16px; font: inherit; font-size: 14px; cursor: pointer; color: var(--fg-2); border-bottom: 2px solid transparent; margin-bottom: -1px; display: inline-flex; gap: 6px; align-items: center; }
.subtabs button:hover { color: var(--fg-1); }
.subtabs button.on { color: var(--fg-1); font-weight: 600; border-bottom-color: var(--accent); }
.subtabs button:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.src-filters { display: flex; gap: 8px; align-items: center; margin-bottom: 10px; }
.src-filters input { flex: 1; }
.src-filters select { width: auto; }
.source { display: flex; gap: 14px; align-items: center; background: #fff; border: 1px solid var(--line); padding: 14px 16px; margin-bottom: 8px; }
.source.off { opacity: 0.6; }
.src-icon { width: 40px; height: 40px; background: #F3F2F1; display: flex; align-items: center; justify-content: center; border-radius: 6px; color: var(--accent); }
.info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.name { display: flex; align-items: center; gap: 8px; }
.tag { font-size: 12px; background: #F3F2F1; padding: 1px 8px; border-radius: 10px; color: var(--fg-2); }
.mono { font-family: Consolas, Menlo, monospace; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.actions { display: flex; gap: 6px; align-items: center; }
.ok { color: #107C10; }
.bad { color: #A4262C; }
.keyst { font-size: 12px; padding: 6px 10px; margin: -4px 0 10px; background: #F3F2F1; color: var(--fg-2); display: flex; gap: 6px; align-items: center; font-family: ui-monospace, Menlo, monospace; }
.keyst.env, .keyst.settings { background: #DFF6DD; color: #0B5A08; }
.keyst.missing { background: #FDE7E9; color: #A4262C; }
.providers { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; margin: 0 0 6px; }
.provider b { font-size: 16px; }
.step-label { display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 600; margin: 18px 0 8px; }
.step-label .num { width: 20px; height: 20px; border-radius: 50%; background: #252423; color: #fff; font-size: 12px; display: inline-flex; align-items: center; justify-content: center; }
.off-ai { border: none; background: none; padding: 2px 0; font: inherit; font-size: 12px; color: var(--fg-2); cursor: pointer; text-decoration: underline; }
.off-ai.on { color: #8A6100; text-decoration: none; }
.sub-options { display: grid; grid-template-columns: repeat(2, 1fr); gap: 8px; }
.sub { display: flex; gap: 10px; align-items: flex-start; text-align: left; border: 1px solid var(--line); background: #fff; padding: 10px 12px; cursor: pointer; font: inherit; }
.sub b { display: block; font-size: 13px; }
.sub small { display: block; font-size: 12px; color: var(--fg-2); margin-top: 2px; line-height: 1.5; }
.sub .radio { width: 14px; height: 14px; border-radius: 50%; border: 1px solid #8A8886; flex-shrink: 0; margin-top: 2px; }
.sub.on { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); background: #F3F9FF; }
.sub.on .radio { border: 4px solid var(--accent); }
.provider { border: 1px solid var(--line); background: #fff; padding: 14px; text-align: left; cursor: pointer; display: flex; flex-direction: column; gap: 4px; font: inherit; }
.provider span { font-size: 12px; color: var(--fg-2); }
.provider.on { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); background: #F3F9FF; }
.card { background: #fff; border: 1px solid var(--line); padding: 16px; display: flex; flex-direction: column; gap: 10px; margin-bottom: 12px; }
.perms h3 { margin: 0; font-size: 14px; }
.perms p { margin: 0; line-height: 1.6; }
.ptable { width: 100%; border-collapse: collapse; font-size: 13px; }
.ptable th { text-align: left; font-weight: 600; font-size: 12px; color: var(--fg-2); padding: 6px 8px; border-bottom: 1px solid var(--line); }
.ptable td { padding: 7px 8px; border-bottom: 1px solid #F3F2F1; }
.ptable .c { text-align: center; width: 140px; }
.ptable input { width: auto; margin: 0; cursor: pointer; }
textarea.extra { font: inherit; font-size: 13px; padding: 6px 8px; border: 1px solid var(--line); resize: vertical; }
.advanced summary { cursor: pointer; font-size: 13px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.row { display: flex; gap: 8px; margin: 8px 0; }
.result { padding: 10px 12px; font-size: 13px; }
.result.ok { background: #DFF6DD; }
.result.bad { background: #FDE7E9; white-space: pre-wrap; }
.about { font-size: 13px; line-height: 1.7; }
.based { margin: -6px 0 12px; }
.credit { margin-bottom: 12px; }
.credit dl { display: grid; grid-template-columns: max-content 1fr; gap: 4px 18px; margin: 0 0 8px; }
.credit dt { font-weight: 600; }
.credit dd { margin: 0; }
.credit a { color: #0F6CBD; text-decoration: none; }
.credit a:hover { text-decoration: underline; }
.credit p { margin: 0; }
.about ul { margin: 0; padding-left: 20px; }
.toolwarn { margin-top: 6px; color: #8A6100; background: #FFF4CE; padding: 6px 8px; font-size: 12px; }
/* 平板以下：左側選單改成上方可左右滑動的一排；手機：卡片與表單改成一欄 */
@media (max-width: 900px) {
  .settings { flex-direction: column; }
  .nav { width: auto; flex: none; flex-direction: row; overflow-x: auto; padding: 6px 8px; border-right: none; border-bottom: 1px solid var(--line); gap: 2px; scrollbar-width: thin; }
  .nav h1 { display: none; }
  .nav button { white-space: nowrap; flex: none; padding: 8px 12px; font-size: 13px; }
  .nav button.on { box-shadow: inset 0 -3px 0 var(--brand); }
  .content { padding: 18px 20px; }
  .providers { grid-template-columns: repeat(2, 1fr); }
}
@media (max-width: 600px) {
  .content { padding: 14px 12px; }
  .head { flex-direction: column; align-items: stretch; gap: 12px; }
  .subtabs { overflow-x: auto; }
  .subtabs button { white-space: nowrap; flex: none; padding: 9px 12px; }
  .src-filters { flex-wrap: wrap; }
  .src-filters input { flex: 1 1 100%; }
  .source { flex-wrap: wrap; padding: 12px; }
  .source .info { flex: 1 1 calc(100% - 60px); }
  .source .actions { flex: 1 1 100%; flex-wrap: wrap; }
  .mono { white-space: normal; word-break: break-all; }
  .providers, .sub-options, .grid2 { grid-template-columns: 1fr; }
  .row { flex-wrap: wrap; }
}
</style>
