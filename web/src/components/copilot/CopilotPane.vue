<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAuthStore } from '@/stores/auth'
import VisualHost from '@/components/visuals/VisualHost.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import type { AgentStep, AskVisual, ChatTurn, Scalar } from '@/api/types'
import { formatValue } from '@/utils/format'
import { renderMarkdown } from '@/utils/markdown'
import { imagesFrom, imageToDataUrl, MAX_IMAGES } from '@/utils/image'

interface Message {
  role: 'user' | 'assistant'
  text: string
  visual?: AskVisual | null
  steps?: AgentStep[]
  meta?: string
  error?: boolean
  pinned?: boolean
  /** 提問時聚焦的內容（顯示在問題上方） */
  focus?: string
  /** 使用者附的圖片（縮圖顯示） */
  images?: string[]
}

const report = useReportStore()
const app = useAppStore()
const router = useRouter()
const auth = useAuthStore()
/**
 * agent：可以問資料，也可以直接建立 / 修改報表（AI 自己判斷）；ask：只問資料，不會動到報表。
 * 記住使用者上次選的模式。
 */
type Mode = 'agent' | 'ask'
const readMode = (): Mode => { try { return localStorage.getItem('fb.copilotMode') === 'ask' ? 'ask' : 'agent' } catch { return 'agent' } }
const mode = ref<Mode>(readMode())
watch(mode, m => { try { localStorage.setItem('fb.copilotMode', m) } catch { /* 無痕模式等：不記住 */ } })
const input = ref('')
const busy = ref(false)
const messages = ref<Message[]>([])
const list = ref<HTMLDivElement>()
let abort: AbortController | undefined

const configured = computed(() => app.status?.llm.configured)

// ── 附加圖片（參考的報表樣式、想對照的圖表）：貼上、拖曳或選擇檔案 ──
const images = ref<string[]>([])
const fileInput = ref<HTMLInputElement>()
const dragging = ref(false)
async function addImages(files: File[]) {
  for (const f of files) {
    if (images.value.length >= MAX_IMAGES) {
      app.notify('error', `一次最多附 ${MAX_IMAGES} 張圖片`)
      break
    }
    try {
      images.value.push(await imageToDataUrl(f))
    } catch (e) {
      app.notify('error', errorMessage(e))
    }
  }
  inputEl.value?.focus()
}
function onPaste(e: ClipboardEvent) {
  const files = imagesFrom(e.clipboardData)
  if (!files.length) return
  e.preventDefault()
  void addImages(files)
}
function onDrop(e: DragEvent) {
  dragging.value = false
  const files = imagesFrom(e.dataTransfer)
  if (files.length) void addImages(files)
}
function onPick(e: Event) {
  const input = e.target as HTMLInputElement
  void addImages([...(input.files ?? [])])
  input.value = ''
}
const sourceNames = computed(() => app.status?.sources.filter(s => s.enabled).map(s => s.name) ?? [])

// ── 聚焦：從圖表「問 Copilot」、資料點右鍵、反白文字帶進來 ──
const inputEl = ref<HTMLTextAreaElement>()
const focus = computed(() => report.copilotFocus)
const focusVisuals = computed(() => {
  const ws = report.spec?.pages.flatMap(p => p.widgets) ?? []
  return (focus.value?.visualIds ?? []).map(id => ws.find(w => w.id === id)).filter(w => !!w)
})
const pointText = computed(() => {
  const p = focus.value?.point
  if (!p) return undefined
  const c = p.category === undefined || p.category === null ? '' : formatValue(p.category as Scalar)
  return c + (p.series ? ` · ${p.series}` : '')
})
const hasFocus = computed(() => !!focusVisuals.value.length || !!focus.value?.point || !!focus.value?.text)
const shortText = (t: string, n = 24) => (t.length > n ? t.slice(0, n) + '…' : t)
function removeFocus(kind: 'visual' | 'point' | 'text', id?: string) {
  const f = report.copilotFocus
  if (!f) return
  if (kind === 'visual') {
    f.visualIds = f.visualIds.filter(x => x !== id)
    if (f.point?.visualId === id) f.point = undefined
  }
  if (kind === 'point') f.point = undefined
  if (kind === 'text') f.text = undefined
  if (!f.visualIds.length && !f.point && !f.text) report.copilotFocus = undefined
}
function focusLabel() {
  const parts = focusVisuals.value.map(w => `「${w!.title || '未命名'}」`)
  if (pointText.value) parts.push(`資料點「${pointText.value}」`)
  if (focus.value?.text) parts.push(`反白「${shortText(focus.value.text)}」`)
  return parts.join('、')
}
/** 依聚焦內容建議問題 */
const focusSuggestions = computed(() => {
  if (!hasFocus.value) return []
  if (focus.value?.point && pointText.value) {
    const c = `「${pointText.value}」`
    return [`為什麼${c}是這個數字？`, `拆解${c}的組成`, `${c}和前一期比較`, `列出${c}的明細`]
  }
  if (focus.value?.text) {
    const t = `「${shortText(focus.value.text, 30)}」`
    return [`解釋${t}`, `${t}背後的資料重點是什麼？`]
  }
  return ['總結這張圖的重點', '有哪些異常或值得注意的地方？', '拆解成更細的維度', '和前一期比較']
})
watch(() => report.copilotFocusSeq, async () => {
  await nextTick()
  inputEl.value?.focus()
  void scrollDown()
})

const imageSuggestions = computed(() => mode.value === 'agent'
  ? ['照這張圖的版面與配色設計報表', '只參考這張圖的配色，套用到目前的報表', '說明這張圖的重點']
  : ['這張圖和我們的資料比起來有什麼差異？', '說明這張圖的重點'])

const askSuggestions = ['哪一區的營收最高？跟去年同期比較如何？', '毛利率最低的 5 個產品是哪些？', '各通路每月訂單數的趨勢', '企業客群中，哪些客戶最近 90 天沒有下單？']
const editSuggestions = ['加一張各產品類別毛利率的橫條圖', '新增一頁「通路分析」：各通路營收、訂單數、客單價', '把明細表改成只顯示前 20 大客戶，並加上毛利欄位']
const suggestions = computed(() => mode.value === 'ask' ? askSuggestions : [askSuggestions[0], askSuggestions[2], editSuggestions[0], editSuggestions[1]])
/** 正在做什麼（顯示在「思考中」） */
const phase = ref<'ask' | 'edit'>('ask')

async function scrollDown() {
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight, behavior: 'smooth' })
}

const hasData = computed(() => !!report.spec?.datasets.length)

// 首頁帶來的需求（或 Agent 決定要建立報表但還沒選資料）：資料集選好後直接建立報表
function flushPending() {
  const p = report.pendingPrompt
  if (p && hasData.value && configured.value && !busy.value && !report.showAddData) {
    report.pendingPrompt = undefined
    void runEdit(p, [], true)
  }
}
onMounted(flushPending)
watch(() => [hasData.value, report.showAddData], flushPending)

async function send(text = input.value) {
  const q = text.trim() || (images.value.length && mode.value === 'agent' ? '照這張圖的版面與配色設計報表' : '')
  if (!q || busy.value) return
  input.value = ''
  const attached = images.value
  images.value = []
  const history: ChatTurn[] = messages.value.filter(m => !m.error).map(m => ({ role: m.role, content: m.text }))
  messages.value.push({ role: 'user', text: q, focus: hasFocus.value ? focusLabel() : undefined, images: attached.length ? attached : undefined })
  busy.value = true
  phase.value = 'ask'
  void scrollDown()

  try {
    abort = new AbortController()
    const r = await api.ask(q, history, report.spec, abort.signal, report.buildFocus(), report.params, attached.length ? attached : undefined, mode.value === 'agent')
    abort = undefined
    if (r.answer.trim() || r.visual || !r.editInstruction) {
      messages.value.push({
        role: 'assistant', text: r.answer, visual: r.visual, steps: r.steps,
        meta: `${r.model} · ${(r.inputTokens + r.outputTokens).toLocaleString()} tokens`,
      })
    }
    if (r.editInstruction) {
      // AI 判斷要改報表：還沒有資料集就先選資料，選好後自動接著建立
      if (!hasData.value) {
        report.pendingPrompt = r.editInstruction
        report.showAddData = true
        messages.value.push({ role: 'assistant', text: '要建立報表，請先選擇要用的資料集；選好後我會接著建立。' })
        return
      }
      await runEdit(r.editInstruction, attached, false)
    }
  } catch (e) {
    if ((e as Error)?.name !== 'AbortError') messages.value.push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    busy.value = false
    abort = undefined
    void scrollDown()
  }
}

/** 建立 / 修改報表：產生規格、試跑驗證後套用到畫面（Agent 模式下由 AI 決定呼叫） */
async function runEdit(instruction: string, attached: string[], standalone: boolean) {
  if (standalone) {
    messages.value.push({ role: 'user', text: instruction })
    busy.value = true
  }
  phase.value = 'edit'
  void scrollDown()
  try {
    const base = report.spec && report.spec.datasets.length ? report.spec : undefined
    const r = await api.generateReport(instruction, base, attached.length ? attached : undefined)
    const isSame = base && r.spec.id === base.id && !report.isNew
    report.load(r.spec, !isSame, !!isSame)
    if (!isSame) await router.replace({ name: 'report', params: { id: r.spec.id }, query: { draft: '1' } })
    messages.value.push({
      role: 'assistant',
      text: (base && base.pages.some(p => p.widgets.length) ? '已依需求修改報表' : '已建立報表') + `「${r.spec.title}」，共 ${r.spec.pages.length} 頁、${r.spec.pages.reduce((n, p) => n + p.widgets.length, 0)} 個視覺效果。` +
        (attached.length && r.spec.theme ? '\n\n已依參考圖片設定報表主題，可在「常用 → 主題」微調顏色。' : '') +
        (r.warnings.length ? '\n\n**仍有問題需要手動修正：**\n' + r.warnings.map(w => '- ' + w).join('\n') : '\n\n確認畫面無誤後，按上方「儲存」即可。之後每次開啟都會依這份規格固定產生，不再經過 AI。'),
      meta: `${r.model} · 嘗試 ${r.attempts} 次`,
      error: r.warnings.length > 0,
    })
  } catch (e) {
    if (!standalone) throw e
    messages.value.push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    if (standalone) { busy.value = false; void scrollDown() }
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

    <div ref="list" class="messages">
      <div v-if="!configured" class="notice">
        <Icon name="key" /> 尚未設定 AI 模型。
        <template v-if="auth.isAdmin">
          <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'ai' } })">前往設定</a>
          選擇 OpenAI、Azure OpenAI、Azure AI Foundry 或 Anthropic Claude。
        </template>
        <template v-else>請聯絡系統管理員設定 AI 模型。你仍然可以用「新增視覺效果」手動建立報表。</template>
      </div>

      <div v-if="!messages.length" class="welcome">
        <div class="logo"><Icon name="sparkle" :size="28" /></div>
        <p>
          用自然語言詢問資料。我會從 <b>{{ sourceNames.join('、') || '已設定的 MCP 資料來源' }}</b> 取資料，必要時跨來源融合後回答，並附上可釘選到報表的圖表。
        </p>
        <p v-if="mode === 'agent'" class="mode-note">
          <b>Agent 模式</b>：也可以直接說「加一張…的圖」「把這張改成…」，我會修改報表並先試跑驗證{{ hasData ? `（只使用這份報表的 ${report.spec?.datasets.length} 個資料集）` : '；還沒選資料集時會先請你選擇' }}。
        </p>
        <p v-else class="mode-note"><b>Ask 模式</b>：只回答問題，不會修改報表。</p>
        <button v-for="s in suggestions" :key="s" class="suggestion" :disabled="!configured" @click="send(s)">{{ s }}</button>
      </div>

      <div v-for="(m, i) in messages" :key="i" class="msg" :class="[m.role, { error: m.error }]">
        <template v-if="m.role === 'user'">
          <div v-if="m.focus" class="asked-about"><Icon name="target" :size="11" /> 針對 {{ m.focus }}</div>
          <div v-if="m.images" class="sent-images"><img v-for="(src, j) in m.images" :key="j" :src="src" alt="附加的圖片" /></div>
          <div class="bubble">{{ m.text }}</div>
        </template>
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
        <div class="thinking"><span class="spinner sm" /> {{ phase === 'ask' ? '正在查詢資料來源並分析…' : '正在修改報表並試跑驗證…' }}
          <button v-if="phase === 'ask'" class="link" @click="stop">停止</button>
        </div>
      </div>
    </div>

    <div v-if="hasFocus" class="focusbar">
      <div class="chips">
        <span class="label">聚焦</span>
        <span v-for="w in focusVisuals" :key="w!.id" class="chip" :title="w!.title"><Icon name="viz" :size="11" /> {{ shortText(w!.title || '未命名') }}
          <button title="移除" @click="removeFocus('visual', w!.id)">×</button></span>
        <span v-if="pointText" class="chip"><Icon name="target" :size="11" /> {{ shortText(pointText) }}
          <button title="移除" @click="removeFocus('point')">×</button></span>
        <span v-if="focus?.text" class="chip" :title="focus.text"><Icon name="quote" :size="11" /> 「{{ shortText(focus.text) }}」
          <button title="移除" @click="removeFocus('text')">×</button></span>
      </div>
      <div v-if="!busy" class="fsugg">
        <button v-for="s in focusSuggestions" :key="s" :disabled="!configured" @click="send(s)">{{ s }}</button>
      </div>
    </div>
    <div v-if="images.length" class="attachments">
      <span v-for="(src, i) in images" :key="i" class="thumb">
        <img :src="src" alt="附加的圖片" />
        <button title="移除" @click="images.splice(i, 1)">×</button>
      </span>
      <span class="att-hint">{{ mode === 'agent' ? 'AI 會參考圖片；要做報表時會參考版面、圖表類型與配色（不會照抄圖上的數字）' : '圖片會一起送給 AI 參考' }}</span>
    </div>
    <div v-if="images.length && !busy && !input.trim()" class="img-sugg">
      <button v-for="s in imageSuggestions" :key="s" :disabled="!configured" @click="send(s)">{{ s }}</button>
    </div>
    <div class="composer" :class="{ dragging }" @dragover.prevent="dragging = true" @dragleave="dragging = false" @drop.prevent="onDrop">
      <textarea
        ref="inputEl"
        v-model="input"
        rows="3"
        :disabled="!configured || busy"
        :placeholder="mode === 'agent' ? (hasFocus ? '針對聚焦的內容提問，或請我修改它…' : '問資料，或請我建立 / 修改報表…') : (hasFocus ? '針對聚焦的內容提問…' : '詢問有關資料的問題（不會修改報表）…')"
        @keydown.enter.exact.prevent="send()"
        @paste="onPaste"
      />
      <input ref="fileInput" type="file" accept="image/*" multiple hidden @change="onPick" />
      <div class="toolbar">
        <button class="attach" :disabled="!configured || busy || images.length >= MAX_IMAGES" title="附加圖片（也可以直接貼上或拖曳）" @click="fileInput?.click()"><Icon name="image" /></button>
        <select v-model="mode" class="mode-select" :disabled="busy" :title="mode === 'agent' ? 'Agent：可以問資料，也可以直接建立 / 修改報表' : 'Ask：只回答問題，不會修改報表'">
          <option value="agent">Agent</option>
          <option value="ask">Ask</option>
        </select>
        <span class="spacer" />
        <button class="send" :disabled="!configured || busy || (!input.trim() && !(images.length && mode === 'agent'))" title="送出（Enter）" @click="send()"><Icon name="send" /></button>
      </div>
    </div>
    <div class="disclaimer">AI 產生的內容可能有誤，數字皆來自實際查詢結果。Shift+Enter 換行，可直接貼上截圖當作樣式參考。</div>
  </div>
</template>

<style scoped>
.copilot { display: flex; flex-direction: column; }
.pane-head h2 { display: flex; align-items: center; gap: 6px; }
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
.composer { margin: 0 12px; border: 1px solid #8A8886; border-radius: 6px; display: flex; flex-direction: column; background: #fff; }
.toolbar { display: flex; align-items: center; gap: 4px; padding: 0 4px 2px; }
.toolbar .spacer { flex: 1; }
.mode-select { font: inherit; font-size: 12px; border: 1px solid transparent; background: #F3F2F1; border-radius: 10px; padding: 2px 6px; cursor: pointer; color: var(--fg-1); }
.mode-select:hover:not(:disabled) { border-color: #C8C6C4; }
.mode-note { font-size: 12px; color: var(--fg-2); }
.composer:focus-within { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
.composer textarea { flex: 1; border: none; outline: none; resize: none; font: inherit; font-size: 13px; padding: 8px 10px; background: transparent; }
.attach { border: none; background: none; color: var(--fg-2); padding: 6px; cursor: pointer; display: flex; }
.attach:hover:not(:disabled) { color: var(--accent); }
.attach:disabled { color: #C8C6C4; cursor: default; }
.composer.dragging { border-style: dashed; border-color: var(--accent); background: #F3F9FF; }
.attachments { margin: 0 12px 6px; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.thumb { position: relative; width: 56px; height: 42px; border: 1px solid var(--line); background: #fff; }
.thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
.thumb button { position: absolute; top: -6px; right: -6px; width: 16px; height: 16px; border-radius: 50%; border: none; background: #252423; color: #fff; font-size: 11px; line-height: 16px; padding: 0; cursor: pointer; }
.att-hint { font-size: 11px; color: var(--fg-3); flex-basis: 100%; }
.img-sugg { margin: 0 12px 6px; display: flex; flex-wrap: wrap; gap: 4px; }
.img-sugg button { font: inherit; font-size: 12px; border: 1px solid var(--line); background: #fff; padding: 3px 8px; border-radius: 12px; cursor: pointer; }
.img-sugg button:hover:not(:disabled) { border-color: var(--accent); background: #F3F9FF; }
.sent-images { display: flex; gap: 4px; justify-content: flex-end; margin-bottom: 4px; flex-wrap: wrap; }
.sent-images img { max-width: 120px; max-height: 80px; border: 1px solid var(--line); object-fit: cover; }
.send { border: none; background: none; color: var(--accent); padding: 6px 8px; cursor: pointer; display: flex; }
.send:disabled { color: #C8C6C4; cursor: default; }
.disclaimer { font-size: 10px; color: var(--fg-3); padding: 6px 12px 10px; }
.focusbar { border-top: 1px solid var(--line); padding: 8px 12px 0; display: grid; gap: 6px; background: #FBFAFD; }
.focusbar .chips { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.focusbar .label { font-size: 11px; color: #5C2E91; font-weight: 600; margin-right: 2px; }
.focusbar .chip { display: inline-flex; align-items: center; gap: 4px; font-size: 12px; background: #EFE9F7; color: #3B1C61; padding: 2px 4px 2px 8px; border-radius: 10px; max-width: 100%; }
.focusbar .chip button { border: 0; background: none; cursor: pointer; color: #5C2E91; font-size: 14px; line-height: 1; padding: 0 3px; }
.focusbar .fsugg { display: flex; flex-wrap: wrap; gap: 4px; }
.focusbar .fsugg button { font: inherit; font-size: 12px; border: 1px solid #D9CCEB; background: #fff; color: #3B1C61; padding: 3px 8px; border-radius: 12px; cursor: pointer; }
.focusbar .fsugg button:hover { background: #F3EEFA; }
.asked-about { font-size: 11px; color: #5C2E91; margin: 0 0 3px auto; text-align: right; display: flex; gap: 4px; align-items: center; justify-content: flex-end; }
</style>
