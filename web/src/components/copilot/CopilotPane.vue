<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAuthStore } from '@/stores/auth'
import VisualHost from '@/components/visuals/VisualHost.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import type { AgentStep, AskVisual, ChatTurn } from '@/api/types'
import { renderMarkdown } from '@/utils/markdown'

interface Message {
  role: 'user' | 'assistant'
  text: string
  visual?: AskVisual | null
  steps?: AgentStep[]
  meta?: string
  error?: boolean
  pinned?: boolean
}

const report = useReportStore()
const app = useAppStore()
const router = useRouter()
const auth = useAuthStore()
const mode = ref<'ask' | 'build'>('ask')
const input = ref('')
const busy = ref(false)
const messages = ref<Message[]>([])
const list = ref<HTMLDivElement>()
let abort: AbortController | undefined

const configured = computed(() => app.status?.llm.configured)
const sourceNames = computed(() => app.status?.sources.filter(s => s.enabled).map(s => s.name) ?? [])

const suggestions = computed(() => mode.value === 'ask'
  ? ['哪一區的營收最高？跟去年同期比較如何？', '毛利率最低的 5 個產品是哪些？', '各通路每月訂單數的趨勢', '企業客群中，哪些客戶最近 90 天沒有下單？']
  : ['加一張各產品類別毛利率的橫條圖', '新增一頁「通路分析」：各通路營收、訂單數、客單價', '把明細表改成只顯示前 20 大客戶，並加上毛利欄位'])

async function scrollDown() {
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight, behavior: 'smooth' })
}

const hasData = computed(() => !!report.spec?.datasets.length)

// 首頁帶來的需求：資料集選好後自動以「建立報表」模式送出
function flushPending() {
  const p = report.pendingPrompt
  if (p && hasData.value && configured.value && !busy.value && !report.showAddData) {
    report.pendingPrompt = undefined
    mode.value = 'build'
    void send(p)
  }
}
onMounted(flushPending)
watch(() => [hasData.value, report.showAddData], flushPending)

async function send(text = input.value) {
  const q = text.trim()
  if (!q || busy.value) return
  if (mode.value === 'build' && !hasData.value) {
    // 報表一律先選資料來源
    report.pendingPrompt = q
    input.value = ''
    report.showAddData = true
    return
  }
  input.value = ''
  const history: ChatTurn[] = messages.value.filter(m => !m.error).map(m => ({ role: m.role, content: m.text }))
  messages.value.push({ role: 'user', text: q })
  busy.value = true
  void scrollDown()

  try {
    if (mode.value === 'ask') {
      abort = new AbortController()
      const r = await api.ask(q, history, report.spec, abort.signal)
      messages.value.push({
        role: 'assistant', text: r.answer, visual: r.visual, steps: r.steps,
        meta: `${r.model} · ${(r.inputTokens + r.outputTokens).toLocaleString()} tokens`,
      })
    } else {
      const base = report.spec && report.spec.datasets.length ? report.spec : undefined
      const r = await api.generateReport(q, base)
      const isSame = base && r.spec.id === base.id && !report.isNew
      report.load(r.spec, !isSame, !!isSame)
      if (!isSame) await router.replace({ name: 'report', params: { id: r.spec.id }, query: { draft: '1' } })
      messages.value.push({
        role: 'assistant',
        text: (base && base.pages.some(p => p.widgets.length) ? '已依需求修改報表' : '已建立報表') + `「${r.spec.title}」，共 ${r.spec.pages.length} 頁、${r.spec.pages.reduce((n, p) => n + p.widgets.length, 0)} 個視覺效果。` +
          (r.warnings.length ? '\n\n**仍有問題需要手動修正：**\n' + r.warnings.map(w => '- ' + w).join('\n') : '\n\n確認畫面無誤後，按上方「儲存」即可。之後每次開啟都會依這份規格固定產生，不再經過 AI。'),
        meta: `${r.model} · 嘗試 ${r.attempts} 次`,
        error: r.warnings.length > 0,
      })
    }
  } catch (e) {
    messages.value.push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    busy.value = false
    abort = undefined
    void scrollDown()
  }
}

function stop() {
  abort?.abort()
}

function pin(m: Message) {
  if (!m.visual) return
  report.pin(m.visual)
  m.pinned = true
  app.notify('success', '已釘選到「' + (report.page?.name ?? '') + '」')
}
</script>

<template>
  <div class="pane copilot">
    <div class="pane-head">
      <h2><Icon name="sparkle" /> Copilot</h2>
      <button class="btn-icon" title="關閉" @click="report.pane = null"><Icon name="right" /></button>
    </div>

    <div class="modes">
      <button :class="{ on: mode === 'ask' }" @click="mode = 'ask'">問資料</button>
      <button :class="{ on: mode === 'build' }" @click="mode = 'build'">建立 / 修改報表</button>
    </div>

    <div ref="list" class="messages">
      <div v-if="!configured" class="notice">
        <Icon name="key" /> 尚未設定 AI 模型。
        <template v-if="auth.isAdmin">
          <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'ai' } })">前往設定</a>
          選擇 Azure OpenAI 或 Anthropic Claude。
        </template>
        <template v-else>請聯絡系統管理員設定 AI 模型。你仍然可以用「新增視覺效果」手動建立報表。</template>
      </div>

      <div v-if="!messages.length" class="welcome">
        <div class="logo"><Icon name="sparkle" :size="28" /></div>
        <p v-if="mode === 'ask'">
          用自然語言詢問資料。我會從 <b>{{ sourceNames.join('、') || '已設定的 MCP 資料來源' }}</b> 取資料，必要時跨來源融合後回答，並附上可釘選到報表的圖表。
        </p>
        <template v-else>
          <p v-if="!hasData">建立報表前請先選擇資料來源。我只會用你選的資料集組報表。</p>
          <p v-else>描述想要的報表或修改內容，我只會使用這份報表已加入的 {{ report.spec?.datasets.length }} 個資料集（{{ report.spec?.datasets.map(d => d.name).join('、') }}），產生規格並先試跑驗證。</p>
          <button v-if="!hasData" class="btn primary sm" @click="report.showAddData = true"><Icon name="plus" :size="12" /> 選擇資料集</button>
        </template>
        <button v-for="s in suggestions" :key="s" class="suggestion" :disabled="!configured" @click="send(s)">{{ s }}</button>
      </div>

      <div v-for="(m, i) in messages" :key="i" class="msg" :class="[m.role, { error: m.error }]">
        <div v-if="m.role === 'user'" class="bubble">{{ m.text }}</div>
        <template v-else>
          <details v-if="m.steps?.length" class="steps">
            <summary>
              <Icon name="database" :size="12" />
              執行了 {{ m.steps.length }} 個步驟（{{ (m.steps.reduce((s, x) => s + x.elapsedMs, 0) / 1000).toFixed(1) }} 秒）
            </summary>
            <ol>
              <li v-for="(s, j) in m.steps" :key="j" :class="{ bad: s.isError }">{{ s.summary }}</li>
            </ol>
          </details>
          <div v-if="m.visual" class="visual-card">
            <VisualHost :widget="m.visual.widget" :result="m.visual.result" class="mini" />
            <button class="btn sm" :disabled="m.pinned || !report.spec" @click="pin(m)">
              <Icon :name="m.pinned ? 'check' : 'pin'" :size="12" /> {{ m.pinned ? '已釘選' : '釘選到目前頁面' }}
            </button>
          </div>
          <div class="answer" v-html="renderMarkdown(m.text)" />
          <div v-if="m.meta" class="meta">{{ m.meta }}</div>
        </template>
      </div>

      <div v-if="busy" class="msg assistant">
        <div class="thinking"><span class="spinner sm" /> {{ mode === 'ask' ? '正在查詢資料來源並分析…' : '正在設計報表並試跑驗證…' }}
          <button v-if="mode === 'ask'" class="link" @click="stop">停止</button>
        </div>
      </div>
    </div>

    <div class="composer">
      <textarea
        v-model="input"
        rows="3"
        :disabled="!configured || busy"
        :placeholder="mode === 'ask' ? '詢問有關資料的問題…' : '描述要建立或修改的報表…'"
        @keydown.enter.exact.prevent="send()"
      />
      <button class="send" :disabled="!configured || busy || !input.trim()" title="送出（Enter）" @click="send()"><Icon name="send" /></button>
    </div>
    <div class="disclaimer">AI 產生的內容可能有誤，數字皆來自實際查詢結果。Shift+Enter 換行。</div>
  </div>
</template>

<style scoped>
.copilot { display: flex; flex-direction: column; }
.pane-head h2 { display: flex; align-items: center; gap: 6px; }
.modes { display: flex; gap: 4px; padding: 0 12px 8px; }
.modes button { flex: 1; border: 1px solid var(--line); background: #fff; padding: 5px; font-size: 12px; cursor: pointer; border-radius: 14px; }
.modes button.on { background: #252423; color: #fff; border-color: #252423; }
.messages { flex: 1; overflow-y: auto; padding: 4px 12px 12px; display: flex; flex-direction: column; gap: 12px; min-height: 0; }
.notice { background: #FFF4CE; border: 1px solid #F2C811; padding: 8px 10px; font-size: 12px; line-height: 1.6; }
.welcome { text-align: center; padding: 12px 4px; display: flex; flex-direction: column; gap: 8px; align-items: stretch; }
.welcome p { font-size: 13px; color: var(--fg-2); line-height: 1.6; margin: 4px 0 8px; }
.logo { color: #fff; background: linear-gradient(135deg, #118DFF, #744EC2 60%, #E044A7); width: 48px; height: 48px; border-radius: 12px; display: flex; align-items: center; justify-content: center; margin: 0 auto; }
.suggestion { text-align: left; border: 1px solid var(--line); background: #fff; padding: 8px 10px; font-size: 12px; cursor: pointer; border-radius: 6px; line-height: 1.4; }
.suggestion:hover:not(:disabled) { border-color: var(--accent); background: #F3F9FF; }
.msg.user { align-self: flex-end; max-width: 88%; }
.bubble { background: #252423; color: #fff; padding: 8px 12px; border-radius: 12px 12px 2px 12px; font-size: 13px; white-space: pre-wrap; }
.msg.assistant { display: flex; flex-direction: column; gap: 8px; }
.answer { font-size: 13px; line-height: 1.65; }
.answer :deep(p) { margin: 0 0 8px; }
.answer :deep(ul), .answer :deep(ol) { margin: 0 0 8px; padding-left: 20px; }
.answer :deep(code) { background: #F3F2F1; padding: 0 4px; font-size: 12px; }
.msg.error .answer { color: #A4262C; }
.meta { font-size: 11px; color: var(--fg-3); }
.steps { font-size: 11px; color: var(--fg-2); }
.steps summary { cursor: pointer; display: flex; align-items: center; gap: 4px; }
.steps ol { margin: 4px 0 0; padding-left: 20px; line-height: 1.6; }
.steps li.bad { color: var(--danger); }
.visual-card { border: 1px solid var(--line); background: #FAF9F8; padding: 6px; display: flex; flex-direction: column; gap: 6px; }
.mini { height: 240px; }
.thinking { font-size: 12px; color: var(--fg-2); display: flex; align-items: center; gap: 8px; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; font-size: 12px; }
.composer { margin: 0 12px; border: 1px solid #8A8886; border-radius: 6px; display: flex; align-items: flex-end; background: #fff; }
.composer:focus-within { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
.composer textarea { flex: 1; border: none; outline: none; resize: none; font: inherit; font-size: 13px; padding: 8px 10px; background: transparent; }
.send { border: none; background: none; color: var(--accent); padding: 8px; cursor: pointer; }
.send:disabled { color: #C8C6C4; cursor: default; }
.disclaimer { font-size: 10px; color: var(--fg-3); padding: 6px 12px 10px; }
</style>
