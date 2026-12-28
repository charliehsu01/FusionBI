<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import SourceEditor from '@/components/settings/SourceEditor.vue'
import UsersPanel from '@/components/settings/UsersPanel.vue'
import LoginMethodSettings from '@/components/settings/LoginMethodSettings.vue'
import EmbedSettings from '@/components/settings/EmbedSettings.vue'
import BrandingPanel from '@/components/settings/BrandingPanel.vue'
import DatabaseSettings from '@/components/settings/DatabaseSettings.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { kindLabel, isBuiltInSource, sourceKindIcon } from '@/utils/catalog'
import type { AppSettings, ConnectionTestResult, DataSourceConnection, KeyStatus, LlmProvider, LlmSettings } from '@/api/types'

type Tab = 'sources' | 'ai' | 'users' | 'sso' | 'embed' | 'database' | 'branding' | 'general' | 'about'

const app = useAppStore()
const route = useRoute()
const router = useRouter()
const tab = ref<Tab>((route.query.tab as Tab) ?? 'sources')
const settings = ref<AppSettings>()
const editing = ref<DataSourceConnection | 'new'>()
const tests = ref<Record<string, ConnectionTestResult | 'running'>>({})
const llmTest = ref<{ ok: boolean; model?: string; reply?: string; error?: string; toolWarning?: string | null; elapsedMs: number } | 'running'>()
const health = ref<string>()

watch(tab, t => router.replace({ query: { tab: t } }))

onMounted(async () => {
  await load()
  health.value = await fetch('/healthz').then(r => r.text()).catch(() => '無法連線')
})

const keys = ref<{ anthropic: KeyStatus; azureOpenAi: KeyStatus; azureFoundry: KeyStatus; openAi?: KeyStatus }>()

async function load() {
  settings.value = await api.settings()
  keys.value = await api.llmKeyStatus().catch(() => undefined)
  family.value = familyOf(settings.value.llm)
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
  { id: 'openai', title: 'OpenAI', desc: 'GPT 系列，用 platform.openai.com 的 API 金鑰' },
  { id: 'azure', title: 'Azure', desc: 'Azure OpenAI 或 Azure AI Foundry 上部署的模型' },
  { id: 'claude', title: 'Claude', desc: 'Anthropic Claude：直接用 API，或透過 Azure AI Foundry' },
]
type Option = { provider: LlmProvider; title: string; desc: string }
const options: Record<'azure' | 'claude', Option[]> = {
  azure: [
    { provider: 'azureOpenAi', title: 'Azure OpenAI', desc: '在 Azure OpenAI 資源部署的 GPT 模型（*.openai.azure.com）' },
    { provider: 'azureFoundry', title: 'Azure AI Foundry', desc: 'Foundry 上的 GPT、DeepSeek、Grok、Llama、Mistral 等（*.services.ai.azure.com）' },
  ],
  claude: [
    { provider: 'anthropic', title: 'Anthropic API', desc: '用 console.anthropic.com 的 API 金鑰直接連線' },
    { provider: 'azureFoundry', title: '透過 Azure AI Foundry', desc: '公司的 Claude 部署在 Azure AI Foundry 上' },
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
    case 'settings': return `目前使用：設定頁儲存的金鑰 ${k.hint}（${k.length} 字元）`
    case 'env': return `目前使用：環境變數 ${k.envVar}（.env）→ ${k.hint}（${k.length} 字元）`
    case 'missing': return `找不到環境變數 ${k.envVar}：請確認 .env 已填寫並執行 bash restart.sh`
    default: return `尚未設定金鑰。可在上方貼上，或在 .env 設定 ${k.envVar} 後執行 bash restart.sh`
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
  if (!confirm(`刪除資料來源「${s.name}」？使用它的報表將無法取資料。`)) return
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
  if (settings.value.llm.designGuide && !confirm('會用內建規範取代目前編輯框裡的內容，確定嗎？')) return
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
    app.notify('success', 'AI 模型設定已儲存')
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
    app.notify('success', '已儲存')
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const claudeModels = ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5']
/** OpenAI 目前的模型（可以自己輸入其他名稱） */
const openAiModels = [
  { id: 'gpt-6.2-sol', label: '一般用途（建議）' },
  { id: 'gpt-6.3-astra', label: '最強，適合複雜推理，較貴' },
  { id: 'gpt-6.1-terra', label: '較快、較便宜' },
  { id: 'gpt-6-luna', label: '最便宜，適合大量簡單工作' },
]
</script>

<template>
  <div class="settings">
    <nav class="nav">
      <h1>設定</h1>
      <button :class="{ on: tab === 'sources' }" @click="tab = 'sources'"><Icon name="plug" /> 資料來源</button>
      <button :class="{ on: tab === 'ai' }" @click="tab = 'ai'"><Icon name="sparkle" /> AI 模型</button>
      <button :class="{ on: tab === 'general' }" @click="tab = 'general'"><Icon name="settings" /> 一般</button>
      <button :class="{ on: tab === 'users' }" @click="tab = 'users'"><Icon name="key" /> 使用者</button>
      <button :class="{ on: tab === 'sso' }" @click="tab = 'sso'"><Icon name="key" /> 登入方式</button>
      <button :class="{ on: tab === 'embed' }" @click="tab = 'embed'"><Icon name="focus" /> 嵌入</button>
      <button :class="{ on: tab === 'database' }" @click="tab = 'database'"><Icon name="table" /> 資料庫</button>
      <button :class="{ on: tab === 'branding' }" @click="tab = 'branding'"><Icon name="palette" /> 品牌</button>
      <button :class="{ on: tab === 'about' }" @click="tab = 'about'"><Icon name="info" /> 關於</button>
    </nav>

    <main v-if="settings" class="content">
      <!-- 資料來源 -->
      <section v-if="tab === 'sources'">
        <div class="head">
          <div>
            <h2>資料來源（MCP 連線）</h2>
            <p class="muted">每個連線都是一個 MCP server。Google MCP Toolbox 的每個 tool、Tableau 的每個已發佈資料來源都會成為可用的資料集，並可在報表中跨來源融合。只有系統管理員能新增與修改連線；一般員工只能使用。</p>
            <p class="muted small">🔒 標示「內建範例」的來源是系統內建的練習資料，都存在這台伺服器上，不需要帳號，也不會用到公司的資料；示範報表都用它們。不能修改或刪除，不需要時可以停用（停用後用到它的示範報表會沒有資料）。</p>
          </div>
          <button class="btn primary" @click="editing = 'new'"><Icon name="plus" /> 新增資料來源</button>
        </div>

        <div v-for="s in settings.sources" :key="s.id" class="source" :class="{ off: !s.enabled }">
          <div class="src-icon"><Icon :name="sourceKindIcon(s.kind, s.id)" :size="22" /></div>
          <div class="info">
            <div class="name"><b>{{ s.name }}</b> <span v-if="isBuiltInSource(s.id)" class="tag lock" title="內建範例：資料都在這台伺服器上，不能修改或刪除，只能啟用 / 停用">🔒 內建範例</span><template v-else><span class="tag">{{ kindLabel[s.kind] }}</span> <span v-if="s.builtIn" class="tag lock" title="內建：不能修改或刪除，只能啟用 / 停用">🔒 內建</span></template> <span v-if="!s.enabled" class="tag">已停用</span></div>
            <div v-if="isBuiltInSource(s.id)" class="muted small">內建範例資料，存在這台伺服器上，給大家練習與示範用</div>
            <div v-else class="muted small mono">
              {{ s.id }} ·
              <template v-if="s.kind === 'mock'">data/{{ s.sampleDataPath }}</template>
              <template v-else-if="s.kind === 'database'">{{ s.database?.engine === 'oracle' ? 'Oracle' : 'SQL Server' }} {{ s.database?.host }}</template>
              <template v-else-if="s.kind === 'openApi'">REST API {{ s.openApi?.baseUrl || s.openApi?.specUrl || '（上傳的規格檔）' }} · {{ s.openApi?.operations.length ?? 0 }} 個端點</template>
              <template v-else-if="s.transport === 'http'">HTTP {{ s.endpoint }}</template>
              <template v-else-if="s.transport === 'sse'">SSE {{ s.endpoint }}</template>
              <template v-else>stdio {{ s.command }} {{ s.args.join(' ') }}</template>
            </div>
            <div v-if="tests[s.id] === 'running'" class="small"><span class="spinner sm" /> 測試中…</div>
            <div v-else-if="tests[s.id]" class="small" :class="(tests[s.id] as ConnectionTestResult).ok ? 'ok' : 'bad'">
              <template v-if="(tests[s.id] as ConnectionTestResult).ok">✓ 連線成功，{{ (tests[s.id] as ConnectionTestResult).toolCount }} 個 tools（{{ (tests[s.id] as ConnectionTestResult).elapsedMs }} ms）</template>
              <ErrorHint v-else :error="(tests[s.id] as ConnectionTestResult).error ?? '連線失敗'" compact />
            </div>
          </div>
          <div class="actions">
            <button class="btn sm" @click="testSource(s)">測試</button>
            <button class="btn sm" @click="toggle(s)">{{ s.enabled ? '停用' : '啟用' }}</button>
            <template v-if="!s.builtIn">
              <button class="btn sm" @click="editing = s"><Icon name="edit" :size="12" /> 編輯</button>
              <button class="btn-icon" title="刪除" @click="remove(s)"><Icon name="trash" /></button>
            </template>
          </div>
        </div>
        <p v-if="!settings.sources.length" class="muted">尚未設定任何資料來源。</p>
      </section>

      <!-- AI 模型 -->
      <section v-else-if="tab === 'ai'" class="narrow">
        <h2>AI 模型</h2>
        <p class="muted">用於自然語言問答（Copilot）與自動組合報表。報表存檔後的執行不會呼叫 AI。</p>

        <div class="step-label"><span class="num">1</span> 選擇 AI 服務</div>
        <div class="providers">
          <button v-for="f in families" :key="f.id" class="provider" :class="{ on: family === f.id }" @click="chooseFamily(f.id)">
            <b>{{ f.title }}</b><span>{{ f.desc }}</span>
          </button>
        </div>
        <button class="link off-ai" :class="{ on: family === 'none' }" @click="chooseFamily('none')">
          {{ family === 'none' ? '✓ 目前不使用 AI（Copilot 與 AI 建立報表會停用）' : '不使用 AI' }}
        </button>

        <template v-if="family === 'azure' || family === 'claude'">
          <div class="step-label"><span class="num">2</span> 連線方式</div>
          <div class="sub-options">
            <button v-for="o in options[family]" :key="o.provider" class="sub" :class="{ on: optionOn(o.provider) }" @click="chooseOption(o.provider)">
              <span class="radio" /><span><b>{{ o.title }}</b><small>{{ o.desc }}</small></span>
            </button>
          </div>
        </template>
        <div v-if="family !== 'none'" class="step-label"><span class="num">{{ family === 'openai' ? 2 : 3 }}</span> 填寫設定</div>

        <div v-if="settings.llm.provider === 'azureOpenAi'" class="card">
          <label class="field"><span>端點</span><input v-model="settings.llm.azureOpenAi.endpoint" placeholder="https://你的資源.openai.azure.com" /></label>
          <label class="field"><span>API 金鑰</span><input v-model="settings.llm.azureOpenAi.apiKey" type="password" placeholder="輸入金鑰" autocomplete="off" /></label>
          <div v-if="keys" class="keyst" :class="keys.azureOpenAi.source"><Icon name="key" :size="12" /> {{ keyText(keys.azureOpenAi) }}</div>
          <div class="grid2">
            <label class="field"><span>部署名稱</span><input v-model="settings.llm.azureOpenAi.deployment" placeholder="例如 gpt-4.1" /></label>
            <label class="field"><span>API 版本</span><input v-model="settings.llm.azureOpenAi.apiVersion" /></label>
          </div>
        </div>

        <div v-if="settings.llm.provider === 'azureFoundry' && settings.llm.azureFoundry" class="card">
          <label class="field"><span>端點（Foundry 資源網址）</span><input v-model="settings.llm.azureFoundry.endpoint" placeholder="https://你的資源.services.ai.azure.com" /></label>
          <small class="muted">貼上 Foundry 入口網站顯示的網址即可，後面的 /models、/openai/v1、/anthropic 會自動處理。</small>
          <label class="field"><span>部署名稱</span><input v-model="settings.llm.azureFoundry.model" :placeholder="settings.llm.azureFoundry.protocol === 'anthropicMessages' ? '例如 claude-sonnet-5-5' : '例如 gpt-6.2-sol、DeepSeek-V3.2'" /></label>
          <label class="field"><span>驗證方式</span>
            <select v-model="settings.llm.azureFoundry.authMode">
              <option value="apiKey">API 金鑰</option>
              <option value="entraId">Microsoft Entra ID（服務主體或受控識別，不用金鑰）</option>
            </select>
          </label>
          <template v-if="settings.llm.azureFoundry.authMode === 'apiKey'">
            <label class="field"><span>API 金鑰</span><input v-model="settings.llm.azureFoundry.apiKey" type="password" placeholder="留空 = 使用 .env 的 AZURE_FOUNDRY_API_KEY" autocomplete="off" /></label>
            <div v-if="keys?.azureFoundry" class="keyst" :class="keys.azureFoundry.source"><Icon name="key" :size="12" /> {{ keyText(keys.azureFoundry) }}</div>
          </template>
          <template v-else>
            <small class="muted">
              在 Azure 上執行（App Service、VM）且已開啟受控識別時，下面三欄可以留空。在公司內部的 IIS 上執行時，請建立應用程式註冊（服務主體）並填入；
              服務主體或受控識別需要在 Foundry 資源上有「Azure AI User」或「Cognitive Services User」角色。
            </small>
            <div class="grid2">
              <label class="field"><span>租用戶識別碼（Tenant ID）</span><input v-model="settings.llm.azureFoundry.tenantId" placeholder="留空 = AZURE_TENANT_ID 或受控識別" /></label>
              <label class="field"><span>用戶端識別碼（Client ID）</span><input v-model="settings.llm.azureFoundry.clientId" placeholder="留空 = AZURE_CLIENT_ID" /></label>
            </div>
            <label class="field"><span>用戶端密碼（Client secret 的「值」）</span><input v-model="settings.llm.azureFoundry.clientSecret" type="password" placeholder="留空 = AZURE_CLIENT_SECRET 或受控識別" autocomplete="off" /></label>
          </template>
        </div>

        <div v-if="settings.llm.provider === 'openAi' && settings.llm.openAi" class="card">
          <label class="field"><span>API 金鑰</span><input v-model="settings.llm.openAi.apiKey" type="password" placeholder="sk-…（留空 = 使用 .env 的 OPENAI_API_KEY）" autocomplete="off" /></label>
          <div v-if="keys?.openAi" class="keyst" :class="keys.openAi.source"><Icon name="key" :size="12" /> {{ keyText(keys.openAi) }}</div>
          <div class="grid2">
            <label class="field"><span>模型</span>
              <input v-model="settings.llm.openAi.model" list="openai-models" placeholder="gpt-6.2-sol" />
              <datalist id="openai-models"><option v-for="m in openAiModels" :key="m.id" :value="m.id">{{ m.label }}</option></datalist>
            </label>
            <label class="field"><span>API 位址</span><input v-model="settings.llm.openAi.baseUrl" placeholder="https://api.openai.com/v1" /></label>
          </div>
          <small class="muted">模型清單可以直接輸入其他名稱。API 位址也可以改成公司內部相容 OpenAI 的 API 閘道。</small>
          <div class="grid2">
            <label class="field"><span>組織識別碼（選填）</span><input v-model="settings.llm.openAi.organization" placeholder="org-…" /></label>
            <label class="field"><span>專案識別碼（選填）</span><input v-model="settings.llm.openAi.project" placeholder="proj_…" /></label>
          </div>
        </div>

        <div v-if="settings.llm.provider === 'anthropic'" class="card">
          <label class="field"><span>API 金鑰</span><input v-model="settings.llm.anthropic.apiKey" type="password" placeholder="留空 = 使用 .env 的 ANTHROPIC_API_KEY" autocomplete="off" /></label>
          <div v-if="keys" class="keyst" :class="keys.anthropic.source"><Icon name="key" :size="12" /> {{ keyText(keys.anthropic) }}</div>
          <div class="grid2">
            <label class="field"><span>模型</span>
              <input v-model="settings.llm.anthropic.model" list="claude-models" />
              <datalist id="claude-models"><option v-for="m in claudeModels" :key="m" :value="m" /></datalist>
            </label>
            <label class="field"><span>API 位址</span><input v-model="settings.llm.anthropic.baseUrl" /></label>
          </div>
        </div>

        <details v-if="settings.llm.provider !== 'none'" class="card advanced">
          <summary>進階</summary>
          <div class="grid2">
            <label class="field"><span>Temperature（留空不送；推理模型請留空）</span>
              <input :value="settings.llm.temperature ?? ''" type="number" step="0.1" min="0" max="2"
                     @change="e => (settings!.llm.temperature = (e.target as HTMLInputElement).value === '' ? null : Number((e.target as HTMLInputElement).value))" />
            </label>
            <label class="field"><span>最大輸出 tokens（Claude）</span><input v-model.number="settings.llm.maxOutputTokens" type="number" min="256" /></label>
          </div>
        </details>

        <details v-if="settings.llm.provider !== 'none'" class="card advanced guide">
          <summary>報表設計規範 <span class="muted small">{{ guideCustomized ? '（已自訂）' : '（使用內建規範）' }}</span></summary>
          <p class="muted small">
            AI 產生報表時遵守的版面、圖表選擇與用字原則（Markdown）。可以改成公司自己的規範，例如固定的指標名稱、配色、哪些圖不要用。留空就使用內建規範。
          </p>
          <textarea v-model="settings.llm.designGuide" class="code guide-text" spellcheck="false" maxlength="8000"
                    placeholder="留空 = 使用內建的報表設計規範。按「載入內建規範」可以在內建的基礎上修改。" />
          <div class="row">
            <button class="btn sm" :disabled="loadingGuide" @click="loadGuide">載入內建規範</button>
            <button class="btn sm" :disabled="!settings.llm.designGuide" @click="settings.llm.designGuide = null">還原為內建規範</button>
            <span class="muted small">{{ (settings.llm.designGuide ?? '').length.toLocaleString() }} / 8,000 字；改完記得按下方「儲存」</span>
          </div>
        </details>

        <div class="row">
          <button class="btn" :disabled="settings.llm.provider === 'none' || llmTest === 'running'" @click="testLlm">
            <span v-if="llmTest === 'running'" class="spinner sm" /> 測試連線
          </button>
          <button class="btn primary" @click="saveLlm">儲存</button>
        </div>
        <div v-if="llmTest && llmTest !== 'running'" class="result" :class="llmTest.ok ? 'ok' : 'bad'">
          <template v-if="llmTest.ok">✓ {{ llmTest.model }} 回應：「{{ llmTest.reply }}」（{{ llmTest.elapsedMs }} ms）
            <div v-if="llmTest.toolWarning" class="toolwarn">⚠ {{ llmTest.toolWarning }}</div>
            <div v-else class="muted small">工具呼叫（function calling）正常，可以使用 Copilot 與 AI 建立報表。</div>
          </template>
          <ErrorHint v-else :error="llmTest.error ?? '連線失敗'" />
        </div>
        <p class="muted small"><Icon name="key" :size="12" /> 金鑰加密儲存於伺服器（data/settings.json），不會回傳到瀏覽器。</p>
      </section>

      <!-- 一般 -->
      <UsersPanel v-else-if="tab === 'users'" />
      <LoginMethodSettings v-else-if="tab === 'sso'" />
      <EmbedSettings v-else-if="tab === 'embed'" />
      <DatabaseSettings v-else-if="tab === 'database'" />
      <BrandingPanel v-else-if="tab === 'branding'" />

      <section v-else-if="tab === 'general'" class="narrow">
        <h2>一般</h2>
        <div class="card">
          <label class="field"><span>資料快取（秒）：同樣的 tool 與參數在此時間內不重新向資料來源取資料</span><input v-model.number="settings.general.dataCacheSeconds" type="number" min="0" /></label>
          <label class="field"><span>每個視覺效果最多顯示列數</span><input v-model.number="settings.general.maxRowsPerVisual" type="number" min="10" /></label>
          <label class="field"><span>每次 tool 呼叫最多載入列數</span><input v-model.number="settings.general.maxRowsPerDataset" type="number" min="100" /></label>
          <label class="field"><span>自訂資料集：單一上傳檔案上限（MB）</span><input v-model.number="settings.general.uploadMaxFileMb" type="number" min="1" max="1000" /></label>
          <label class="field"><span>自訂資料集：每人上傳空間（MB，管理員不受限）</span><input v-model.number="settings.general.uploadQuotaMbPerUser" type="number" min="0" /></label>
          <label class="field"><span>Copilot 每次問答最多工具步驟</span><input v-model.number="settings.general.maxAgentSteps" type="number" min="2" max="30" /></label>
        </div>
        <button class="btn primary" @click="saveGeneral">儲存</button>
      </section>

      <!-- 關於 -->
      <section v-else class="narrow">
        <h2>關於 FusionBI</h2>
        <div class="card about">
          <div><b>版本</b> {{ app.status?.version }}</div>
          <div><b>健康檢查</b> <code>/healthz</code>：{{ health }}</div>
          <div><b>架構</b></div>
          <ul>
            <li><b>Domain</b>：報表規格、資料來源、語意模型（純模型，無相依）</li>
            <li><b>Application</b>：報表執行、目錄、AI 問答與報表產生（只依賴抽象介面）</li>
            <li><b>Infrastructure</b>：MCP client（HTTP / stdio）、Toolbox / Tableau connectors、DuckDB 融合引擎、Azure OpenAI / Claude / Foundry、後台儲存（資料夾 / SQLite / SQL Server）與金鑰加密</li>
            <li><b>Api</b>：ASP.NET Core Minimal API、ProblemDetails、健康檢查</li>
            <li><b>Web</b>：Vue 3 + TypeScript + Pinia + ECharts</li>
          </ul>
        </div>
      </section>
    </main>

    <SourceEditor v-if="editing" :source="editing === 'new' ? undefined : editing" @close="editing = undefined" @saved="afterSourceChange" />
  </div>
</template>

<style scoped>
.guide-text { width: 100%; box-sizing: border-box; min-height: 280px; font-size: 12px; line-height: 1.6; resize: vertical; }
.guide p { margin: 6px 0; }
.settings { flex: 1; display: flex; min-height: 0; min-width: 0; background: #FAF9F8; }
.nav { width: 220px; background: #fff; border-right: 1px solid var(--line); padding: 20px 8px; display: flex; flex-direction: column; gap: 2px; }
.nav h1 { font-size: 20px; font-weight: 600; margin: 0 12px 16px; }
.nav button { display: flex; gap: 10px; align-items: center; border: none; background: none; padding: 9px 12px; font-size: 14px; cursor: pointer; text-align: left; border-radius: 4px; }
.nav button:hover { background: #F3F2F1; }
.nav button.on { background: #EDEBE9; font-weight: 600; box-shadow: inset 3px 0 0 var(--brand); }
.content { flex: 1; min-width: 0; overflow-y: auto; padding: 24px 32px; }
.narrow { max-width: 760px; }
h2 { margin: 0 0 6px; font-size: 20px; font-weight: 600; }
.head { display: flex; justify-content: space-between; align-items: flex-start; gap: 24px; margin-bottom: 16px; }
.head p { margin: 4px 0 0; max-width: 720px; line-height: 1.6; }
.tag.lock { background: #FFF4CE; color: #5C4A00; }
.source { display: flex; gap: 14px; align-items: center; background: #fff; border: 1px solid var(--line); padding: 14px 16px; margin-bottom: 8px; }
.source.off { opacity: 0.6; }
.src-icon { width: 40px; height: 40px; background: #F3F2F1; display: flex; align-items: center; justify-content: center; border-radius: 6px; color: var(--accent); }
.info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.name { display: flex; align-items: center; gap: 8px; }
.tag { font-size: 11px; background: #F3F2F1; padding: 1px 8px; border-radius: 10px; color: var(--fg-2); }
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
.step-label .num { width: 20px; height: 20px; border-radius: 50%; background: #252423; color: #fff; font-size: 11px; display: inline-flex; align-items: center; justify-content: center; }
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
.advanced summary { cursor: pointer; font-size: 13px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.row { display: flex; gap: 8px; margin: 8px 0; }
.result { padding: 10px 12px; font-size: 13px; }
.result.ok { background: #DFF6DD; }
.result.bad { background: #FDE7E9; white-space: pre-wrap; }
.about { font-size: 13px; line-height: 1.7; }
.about ul { margin: 0; padding-left: 20px; }
.toolwarn { margin-top: 6px; color: #8A6100; background: #FFF4CE; padding: 6px 8px; font-size: 12px; }
</style>
