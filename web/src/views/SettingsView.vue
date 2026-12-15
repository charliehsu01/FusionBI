<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import SourceEditor from '@/components/settings/SourceEditor.vue'
import UsersPanel from '@/components/settings/UsersPanel.vue'
import EntraSettings from '@/components/settings/EntraSettings.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { kindIcon, kindLabel } from '@/utils/catalog'
import type { AppSettings, ConnectionTestResult, DataSourceConnection, KeyStatus, LlmProvider } from '@/api/types'

type Tab = 'sources' | 'ai' | 'users' | 'sso' | 'general' | 'about'

const app = useAppStore()
const route = useRoute()
const router = useRouter()
const tab = ref<Tab>((route.query.tab as Tab) ?? 'sources')
const settings = ref<AppSettings>()
const editing = ref<DataSourceConnection | 'new'>()
const tests = ref<Record<string, ConnectionTestResult | 'running'>>({})
const llmTest = ref<{ ok: boolean; model?: string; reply?: string; error?: string; elapsedMs: number } | 'running'>()
const health = ref<string>()

watch(tab, t => router.replace({ query: { tab: t } }))

onMounted(async () => {
  await load()
  health.value = await fetch('/healthz').then(r => r.text()).catch(() => '無法連線')
})

const keys = ref<{ anthropic: KeyStatus; azureOpenAi: KeyStatus }>()

async function load() {
  settings.value = await api.settings()
  keys.value = await api.llmKeyStatus().catch(() => undefined)
}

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
  if (settings.value) settings.value.llm.provider = p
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
</script>

<template>
  <div class="settings">
    <nav class="nav">
      <h1>設定</h1>
      <button :class="{ on: tab === 'sources' }" @click="tab = 'sources'"><Icon name="plug" /> 資料來源</button>
      <button :class="{ on: tab === 'ai' }" @click="tab = 'ai'"><Icon name="sparkle" /> AI 模型</button>
      <button :class="{ on: tab === 'general' }" @click="tab = 'general'"><Icon name="settings" /> 一般</button>
      <button :class="{ on: tab === 'users' }" @click="tab = 'users'"><Icon name="key" /> 使用者</button>
      <button :class="{ on: tab === 'sso' }" @click="tab = 'sso'"><Icon name="plug" /> 單一登入</button>
      <button :class="{ on: tab === 'about' }" @click="tab = 'about'"><Icon name="info" /> 關於</button>
    </nav>

    <main v-if="settings" class="content">
      <!-- 資料來源 -->
      <section v-if="tab === 'sources'">
        <div class="head">
          <div>
            <h2>資料來源（MCP 連線）</h2>
            <p class="muted">每個連線都是一個 MCP server。Google MCP Toolbox 的每個 tool、Tableau 的每個已發佈資料來源都會成為可用的資料集，並可在報表中跨來源融合。只有系統管理員能新增與修改連線；一般員工只能使用。</p>
            <p class="muted small">🔒 標示「內建範例」的三個來源都在這台伺服器本機執行（不需網路與帳號），用來 demo 與練習，不能修改或刪除，不需要時可以停用。</p>
          </div>
          <button class="btn primary" @click="editing = 'new'"><Icon name="plus" /> 新增資料來源</button>
        </div>

        <div v-for="s in settings.sources" :key="s.id" class="source" :class="{ off: !s.enabled }">
          <div class="src-icon"><Icon :name="kindIcon[s.kind]" :size="22" /></div>
          <div class="info">
            <div class="name"><b>{{ s.name }}</b> <span class="tag">{{ kindLabel[s.kind] }}</span> <span v-if="s.builtIn" class="tag lock" title="內建範例：不能修改或刪除，只能啟用 / 停用">🔒 內建範例</span> <span v-if="!s.enabled" class="tag">已停用</span></div>
            <div class="muted small mono">
              {{ s.id }} ·
              <template v-if="s.kind === 'mock'">data/{{ s.sampleDataPath }}</template>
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

        <div class="providers">
          <button class="provider" :class="{ on: settings.llm.provider === 'azureOpenAi' }" @click="setProvider('azureOpenAi')">
            <b>Azure OpenAI</b><span>使用你在 Azure 部署的 GPT 模型</span>
          </button>
          <button class="provider" :class="{ on: settings.llm.provider === 'anthropic' }" @click="setProvider('anthropic')">
            <b>Anthropic Claude</b><span>使用 Claude API（Claude Opus / Sonnet / Haiku）</span>
          </button>
          <button class="provider" :class="{ on: settings.llm.provider === 'none' }" @click="setProvider('none')">
            <b>不使用</b><span>停用 AI 功能</span>
          </button>
        </div>

        <div v-if="settings.llm.provider === 'azureOpenAi'" class="card">
          <label class="field"><span>端點</span><input v-model="settings.llm.azureOpenAi.endpoint" placeholder="https://你的資源.openai.azure.com" /></label>
          <label class="field"><span>API 金鑰</span><input v-model="settings.llm.azureOpenAi.apiKey" type="password" placeholder="輸入金鑰" autocomplete="off" /></label>
          <div v-if="keys" class="keyst" :class="keys.azureOpenAi.source"><Icon name="key" :size="12" /> {{ keyText(keys.azureOpenAi) }}</div>
          <div class="grid2">
            <label class="field"><span>部署名稱</span><input v-model="settings.llm.azureOpenAi.deployment" placeholder="例如 gpt-4.1" /></label>
            <label class="field"><span>API 版本</span><input v-model="settings.llm.azureOpenAi.apiVersion" /></label>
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

        <div class="row">
          <button class="btn" :disabled="settings.llm.provider === 'none' || llmTest === 'running'" @click="testLlm">
            <span v-if="llmTest === 'running'" class="spinner sm" /> 測試連線
          </button>
          <button class="btn primary" @click="saveLlm">儲存</button>
        </div>
        <div v-if="llmTest && llmTest !== 'running'" class="result" :class="llmTest.ok ? 'ok' : 'bad'">
          <template v-if="llmTest.ok">✓ {{ llmTest.model }} 回應：「{{ llmTest.reply }}」（{{ llmTest.elapsedMs }} ms）</template>
          <ErrorHint v-else :error="llmTest.error ?? '連線失敗'" />
        </div>
        <p class="muted small"><Icon name="key" :size="12" /> 金鑰加密儲存於伺服器（data/settings.json），不會回傳到瀏覽器。</p>
      </section>

      <!-- 一般 -->
      <UsersPanel v-else-if="tab === 'users'" />
      <EntraSettings v-else-if="tab === 'sso'" />

      <section v-else-if="tab === 'general'" class="narrow">
        <h2>一般</h2>
        <div class="card">
          <label class="field"><span>資料快取（秒）：同樣的 tool 與參數在此時間內不重新向資料來源取資料</span><input v-model.number="settings.general.dataCacheSeconds" type="number" min="0" /></label>
          <label class="field"><span>每個視覺效果最多顯示列數</span><input v-model.number="settings.general.maxRowsPerVisual" type="number" min="10" /></label>
          <label class="field"><span>每次 tool 呼叫最多載入列數</span><input v-model.number="settings.general.maxRowsPerDataset" type="number" min="100" /></label>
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
            <li><b>Infrastructure</b>：MCP client（HTTP / stdio）、Toolbox / Tableau connectors、DuckDB 融合引擎、Azure OpenAI / Claude、檔案儲存與金鑰加密</li>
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
.providers { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; margin: 16px 0; }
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
</style>
