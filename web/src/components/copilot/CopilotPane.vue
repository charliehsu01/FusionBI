<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAuthStore } from '@/stores/auth'
import VisualHost from '@/components/visuals/VisualHost.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { api, errorMessage, pickedModel, setPickedModel } from '@/api/client'
import type { ChatTurn, GenerationStep, LlmModelList, ReportSpec, Scalar } from '@/api/types'
import { useCopilotStore, type CopilotMessage } from '@/stores/copilot'
import { formatValue } from '@/utils/format'
import { renderMarkdown } from '@/utils/markdown'
import { imagesFrom, imageToDataUrl, MAX_IMAGES } from '@/utils/image'

type Message = CopilotMessage

/** 建立 / 修改報表的選項 */
interface EditOptions {
  /** 對話裡顯示的一句話（完整指示收在 detail） */
  label?: string
  layoutId?: string | null
  /** 只製作這一頁（新增頁面時） */
  targetPageId?: string
  /** 通過驗證後再美化一次 */
  polish?: boolean
  /** 已經建立好的任務清單（從引導流程來）；沒有就新建一份 */
  tasks?: Message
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
const userMode = ref<Mode>(readMode())
watch(userMode, m => { try { localStorage.setItem('fb.copilotMode', m) } catch { /* 無痕模式等：不記住 */ } })
/** 閱讀模式、快照、用 token 開的常駐 / 嵌入畫面：只能問資料，不能修改報表 */
// 範例報表不能修改，所以和閱讀模式一樣只開放 Ask
const isSample = computed(() => app.isSample(report.spec?.id))
const askOnly = computed(() => report.mode === 'read' || report.embed || !!report.snapshot || isSample.value)
const mode = computed<Mode>({ get: () => (askOnly.value ? 'ask' : userMode.value), set: v => { userMode.value = v } })
const input = ref('')
const busy = ref(false)
const copilot = useCopilotStore()
/** 每份報表各自一段對話（存在 store，切換窗格或頁面再回來都還在） */
const sessionKey = computed(() => report.spec?.id ?? '_')
const messages = computed(() => copilot.messages(sessionKey.value))
/** 推進對話並回傳可修改的那一則（reactive） */
function push(m: Message): Message {
  const list = messages.value
  list.push(m)
  return list[list.length - 1]!
}
const list = ref<HTMLDivElement>()
let abort: AbortController | undefined

/** 嵌入 / 常駐畫面：沒有登入，改問這個畫面能不能用 Copilot */
const embedAvailable = ref<boolean>()
watch(() => (report.embed ? report.spec?.id : undefined), async id => {
  if (!id) return
  try { embedAvailable.value = (await api.embedCopilot(id)).available } catch { embedAvailable.value = false }
}, { immediate: true })
const configured = computed(() => (report.embed ? embedAvailable.value : app.status?.llm.configured))

// ── 附加圖片（參考的報表樣式、想對照的圖表）：貼上、拖曳或選擇檔案 ──
const images = ref<string[]>([])
const fileInput = ref<HTMLInputElement>()
const dragging = ref(false)
async function addImages(files: File[]) {
  for (const f of files) {
    if (images.value.length >= MAX_IMAGES) {
      app.notify('error', tr('一次最多附 {0} 張圖片', MAX_IMAGES))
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
  if (askOnly.value) return
  const files = imagesFrom(e.clipboardData)
  if (!files.length) return
  e.preventDefault()
  void addImages(files)
}
function onDrop(e: DragEvent) {
  dragging.value = false
  if (askOnly.value) return
  const files = imagesFrom(e.dataTransfer)
  if (files.length) void addImages(files)
}
function onPick(e: Event) {
  const input = e.target as HTMLInputElement
  void addImages([...(input.files ?? [])])
  input.value = ''
}
/** 名稱後面括號裡的補充說明（例如「（本機模擬資料，練習用）」）在這裡省略，讓句子好讀 */
const shortName = (name: string) => name.replace(/\s*[（(][^（）()]*[）)]\s*$/, '') || name
/** 輸入框上方：這份報表有幾個資料集（Copilot 只會用這些） */
const datasetCount = computed(() => report.spec?.datasets.length ?? 0)
const datasetList = computed(() => (report.spec?.datasets ?? []).map(d => {
  const src = app.status?.sources.find(s => s.id === d.source)?.name ?? (d.source === 'uploads' ? tr('上傳的檔案') : d.source)
  return `${d.name}（${shortName(src)}）`
}).join('\n'))
/** 有資料集：打開右邊的「資料」窗格看；還沒有：直接打開「加入資料集」（可以編輯時） */
const openData = () => {
  if (!datasetCount.value && !askOnly.value) report.showAddData = true
  else report.pane = 'data'
}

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
  const parts = focusVisuals.value.map(w => `「${w!.title || tr('未命名')}」`)
  if (pointText.value) parts.push(tr('資料點「{0}」', pointText.value))
  if (focus.value?.text) parts.push(tr('反白「{0}」', shortText(focus.value.text)))
  return parts.join('、')
}
/** 依聚焦內容建議問題 */
const focusSuggestions = computed(() => {
  if (!hasFocus.value) return []
  if (focus.value?.point && pointText.value) {
    const c = `「${pointText.value}」`
    return [tr('為什麼{0}是這個數字？', c), tr('拆解{0}的組成', c), tr('{0}和前一期比較', c), tr('列出{0}的明細', c)]
  }
  if (focus.value?.text) {
    const t = `「${shortText(focus.value.text, 30)}」`
    return [tr('解釋{0}', t), tr('{0}背後的資料重點是什麼？', t)]
  }
  return [tr('總結這張圖的重點'), tr('有哪些異常或值得注意的地方？'), tr('拆解成更細的維度'), tr('和前一期比較')]
})
watch(() => report.copilotFocusSeq, async () => {
  await nextTick()
  inputEl.value?.focus()
  void scrollDown()
})

const imageSuggestions = computed(() => mode.value === 'agent'
  ? [tr('照這張圖的版面與配色設計報表'), tr('只參考這張圖的配色，套用到目前的報表'), tr('說明這張圖的重點')]
  : [tr('這張圖和我們的資料比起來有什麼差異？'), tr('說明這張圖的重點')])

const askSuggestions = [tr('哪一區的營收最高？跟去年同期比較如何？'), tr('毛利率最低的 5 個產品是哪些？'), tr('各通路每月訂單數的趨勢'), tr('企業客群中，哪些客戶最近 90 天沒有下單？')]
const editSuggestions = [tr('加一張各產品類別毛利率的橫條圖'), tr('新增一頁「通路分析」：各通路營收、訂單數、客單價'), tr('把明細表改成只顯示前 20 大客戶，並加上毛利欄位')]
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
    report.pane = 'copilot'
    void runEdit(p, [], true)
  }
}
// 引導流程確認過的需求（建立報表 / 新增頁面）
function flushGenerate() {
  const g = report.pendingGenerate
  if (g && hasData.value && configured.value && !busy.value && !report.showAddData) {
    report.pendingGenerate = undefined
    report.pane = 'copilot'
    if (g.prompt) void runEdit(g.prompt, g.images ?? [], true, { label: g.label, layoutId: g.layoutId, targetPageId: g.targetPageId, polish: g.polish })
    else if (g.brief) void generateFromBrief(g)
  }
}

/** 先優化需求（對照實際欄位整理成製作指示），接著直接產生 */
async function generateFromBrief(g: NonNullable<typeof report.pendingGenerate>) {
  push({ role: 'user', text: g.label, images: g.images })
  busy.value = true
  phase.value = 'edit'
  const tasks = taskList(!!g.polish, true)
  const refineLabel = g.images?.length ? tr('整理需求、看 {0} 張參考圖片', g.images.length) : tr('整理需求、對照資料欄位')
  setTask(tasks, { id: 'refine', label: refineLabel, state: 'running' })
  void scrollDown()
  try {
    const r = await api.refineBrief({ ...g.brief, baseSpec: report.spec, pageId: g.targetPageId, images: g.images })
    setTask(tasks, { id: 'refine', label: refineLabel, state: 'done', detail: `「${r.title}」` })
    tasks.detail = r.prompt
    if (report.spec) {
      if (g.targetPageId) {
        const page = report.spec.pages.find(p => p.id === g.targetPageId)
        if (page && r.title) page.name = r.title
      } else {
        // 製作指示只是留存紀錄，超過上限就截短（和後端 ReportBrief.PromptMaxLength 一致）
        report.spec.brief = { ...g.brief, prompt: r.prompt.slice(0, 20000) }
        if (r.title) report.spec.title = r.title
      }
    }
    void scrollDown()
    await runEdit(r.prompt, g.images ?? [], false, { layoutId: g.layoutId, targetPageId: g.targetPageId, polish: g.polish, tasks })
  } catch (e) {
    finishTasks(tasks, false)
    push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    busy.value = false
    void scrollDown()
  }
}

// ── 任務清單：產生報表時每個步驟完成就打勾（後端即時回報） ──
const TASK_PLAN: GenerationStep[] = [
  { id: 'design', label: tr('AI 設計版面、撰寫查詢'), state: 'pending' },
  { id: 'check', label: tr('驗證規格並試跑查詢'), state: 'pending' },
]
const POLISH_PLAN: GenerationStep[] = [
  { id: 'polish', label: tr('美化檢查：標題、副標題、KPI 樣式、配色'), state: 'pending' },
  { id: 'polish-check', label: tr('驗證美化後的結果'), state: 'pending' },
]
/** 新增一則任務清單訊息，先列出預計的步驟（灰色），之後依後端回報更新 */
function taskList(polish: boolean, refine = false): Message {
  return push({
    role: 'assistant',
    text: '',
    tasks: [
      ...(refine ? [{ id: 'refine', label: tr('整理需求、對照資料欄位'), state: 'pending' as const }] : []),
      ...TASK_PLAN.map(t => ({ ...t })),
      ...(polish ? POLISH_PLAN.map(t => ({ ...t })) : []),
    ],
  })
}
/** 更新某個步驟；沒有在清單裡的（例如修正問題）插在第一個還沒開始的步驟前面 */
function setTask(m: Message, step: GenerationStep) {
  const tasks = m.tasks ?? (m.tasks = [])
  const i = tasks.findIndex(t => t.id === step.id)
  if (i >= 0) { Object.assign(tasks[i]!, step); return }
  const p = tasks.findIndex(t => t.state === 'pending')
  if (p >= 0) tasks.splice(p, 0, { ...step })
  else tasks.push({ ...step })
}
function finishTasks(m: Message, ok: boolean, problems = 0) {
  for (const t of m.tasks ?? []) {
    if (t.state === 'running') t.state = ok ? 'done' : 'failed'
    else if (t.state === 'pending') t.state = 'skipped'
  }
  if (ok) m.tasks?.push(problems
    ? { id: 'finish', label: tr('已放到報表上，但仍有問題需要手動修正'), detail: tr('{0} 個問題，詳見下方說明', problems), state: 'failed' }
    : { id: 'finish', label: tr('完成，視覺效果已放到報表上'), state: 'done' })
}
/** 中途驗證發現問題、後面會自動修正的那一步：用黃色「需修正」，不算失敗 */
function isRetry(tasks: GenerationStep[], i: number) {
  return tasks[i]!.state === 'failed' && i < tasks.length - 1 && tasks.slice(i + 1).some(t => t.state !== 'pending' && t.state !== 'skipped')
}
onMounted(() => { flushPending(); flushGenerate(); void loadModels() })

// ── 模型：報表管理員、系統管理員可以切換（一般使用者固定用預設模型，不顯示選單） ──
const models = ref<LlmModelList>()
const canPickModel = computed(() => !report.embed && !!models.value?.canPick)
async function loadModels() {
  if (report.embed || !(auth.isAdmin || auth.user?.role === 'reportAdmin')) return
  models.value = await api.aiModels().catch(() => undefined)
  // 記住的模型已經不能用：清掉，改用預設
  if (models.value && pickedModel() && models.value.current !== pickedModel()) setPickedModel(null)
}
const modelId = computed({
  get: () => models.value?.current ?? '',
  set: (id: string) => {
    setPickedModel(id && id !== models.value?.defaultModel ? id : null)
    if (models.value) models.value = { ...models.value, current: id }
  },
})
// 從別的窗格切回來（或換到另一份報表的對話）：捲到最新一則
watch(() => [report.pane, sessionKey.value], async () => {
  if (report.pane !== 'copilot') return
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight })
})
watch(() => [hasData.value, report.showAddData], flushPending)
watch(() => [report.pendingGenerate, hasData.value, configured.value], flushGenerate)

/** 清除這份報表的對話紀錄：之後的提問不會再帶入先前的對話（報表本身不變） */
function clearChat() {
  if (busy.value || !messages.value.length) return
  if (!confirm(tr('清除這份報表的 Copilot 對話紀錄？\n\n報表本身不會改變；之後的提問不會再參考先前的對話。'))) return
  copilot.clear(sessionKey.value)
}

async function send(text = input.value) {
  const q = text.trim() || (images.value.length && mode.value === 'agent' ? tr('照這張圖的版面與配色設計報表') : '')
  if (!q || busy.value) return
  // 報表還沒有資料集：Copilot 不能查任何資料（也不會用範例資料），先請使用者加入資料集
  if (!report.embed && !report.snapshot && !hasData.value) {
    input.value = ''
    push({ role: 'user', text: q })
    push({ role: 'assistant', text: tr('這份報表還沒有資料集，Copilot 只能根據報表加入的資料集回答。請先按功能區的「加入資料集」（或在右邊的「資料」窗格）選擇要用的資料，再問我。') })
    return
  }
  input.value = ''
  const attached = images.value
  images.value = []
  const history: ChatTurn[] = messages.value.filter(m => !m.error).map(m => ({ role: m.role, content: m.text }))
  push({ role: 'user', text: q, focus: hasFocus.value ? focusLabel() : undefined, images: attached.length ? attached : undefined })
  busy.value = true
  phase.value = 'ask'
  void scrollDown()

  try {
    abort = new AbortController()
    const r = report.embed && report.spec
      ? await api.embedAsk(report.spec.id, { question: q, history, focus: report.buildFocus(), parameters: report.params, snapshot: !!report.snapshot }, abort.signal)
      : report.snapshot && report.spec
        ? await api.snapshotAsk(report.spec.id, { question: q, history, focus: report.buildFocus(), parameters: report.params }, abort.signal)
        : await api.ask(q, history, report.spec, abort.signal, report.buildFocus(), report.params, attached.length ? attached : undefined, mode.value === 'agent')
    abort = undefined
    if (r.answer.trim() || r.visual || !r.editInstruction) {
      push({
        role: 'assistant', text: r.answer, visual: r.visual, steps: r.steps,
        meta: `${r.model} · ${(r.inputTokens + r.outputTokens).toLocaleString()} tokens`,
      })
    }
    if (r.editInstruction) {
      // AI 判斷要改報表：還沒有資料集就先選資料，選好後自動接著建立
      if (!hasData.value) {
        report.pendingPrompt = r.editInstruction
        report.showAddData = true
        push({ role: 'assistant', text: tr('要建立報表，請先選擇要用的資料集；選好後我會接著建立。') })
        return
      }
      await runEdit(r.editInstruction, attached, false)
    }
  } catch (e) {
    if ((e as Error)?.name !== 'AbortError') push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    busy.value = false
    abort = undefined
    void scrollDown()
  }
}

/** 建立 / 修改報表：產生規格、試跑驗證後套用到畫面（Agent 模式下由 AI 決定呼叫） */
async function runEdit(instruction: string, attached: string[], standalone: boolean, opts: EditOptions = {}) {
  if (standalone) {
    push({ role: 'user', text: opts.label ?? instruction, detail: opts.label ? instruction : undefined })
    busy.value = true
  }
  phase.value = 'edit'
  const started = Date.now()
  const tasks = opts.tasks ?? taskList(!!opts.polish)
  const oldKey = sessionKey.value
  void scrollDown()
  try {
    const base = report.spec && report.spec.datasets.length ? report.spec : undefined
    const current = report.pageId
    const before = base ? (JSON.parse(JSON.stringify(base)) as ReportSpec) : undefined
    const r = await api.generateReport(instruction, base, attached.length ? attached : undefined,
      { layoutId: opts.layoutId, currentPageId: current || undefined, targetPageId: opts.targetPageId, polish: opts.polish },
      step => { setTask(tasks, step); void scrollDown() })
    finishTasks(tasks, true, r.warnings.length)
    const isSame = base && r.spec.id === base.id && !report.isNew
    // 新報表第一次產生後換了 id：對話跟著搬過去
    if (r.spec.id !== oldKey) copilot.rekey(oldKey, r.spec.id)
    // 停在有變動的頁面（新增頁面時就是那一頁；修改時優先留在目前這一頁）
    const landing = landingPage(before, r.spec, current, opts.targetPageId)
    report.load(r.spec, !isSame, !!isSame, landing)
    report.revealSeq++
    if (!isSame) await router.replace({ name: 'report', params: { id: r.spec.id }, query: { draft: '1' } })
    const target = opts.targetPageId ? r.spec.pages.find(p => p.id === opts.targetPageId) : undefined
    push({
      role: 'assistant',
      text: (target
        ? tr('已製作頁面「{0}」，共 {1} 個視覺效果。', target.name, target.widgets.length)
        : (before && before.pages.some(p => p.widgets.length) ? tr('已依需求修改報表') : tr('已建立報表')) + tr('「{0}」，共 {1} 頁、{2} 個視覺效果。', r.spec.title, r.spec.pages.length, r.spec.pages.reduce((n, p) => n + p.widgets.length, 0))) +
        (landing && r.spec.pages.length > 1 && !target ? tr('\n\n目前顯示「{0}」。', r.spec.pages.find(p => p.id === landing)?.name) : '') +
        (attached.length && r.spec.theme ? tr('\n\n已依參考圖片設定報表主題，可在「常用 → 主題」微調顏色。') : '') +
        (r.warnings.length ? tr('\n\n**仍有問題需要手動修正：**\n') + r.warnings.map(w => '- ' + w).join('\n') : tr('\n\n確認畫面無誤後，按上方「儲存」即可。之後每次開啟都會依這份規格固定產生，不再經過 AI。')),
      meta: tr('{0} · 呼叫 {1} 次{2} · {3} 秒', r.model, r.attempts, r.polished ? tr(' · 已美化') : '', Math.round((Date.now() - started) / 1000)),
      error: r.warnings.length > 0,
    })
  } catch (e) {
    if (!standalone) throw e
    finishTasks(tasks, false)
    push({ role: 'assistant', text: errorMessage(e), error: true })
  } finally {
    if (standalone) { busy.value = false; void scrollDown() }
  }
}


/** 產生後要停在哪一頁：指定的頁 → 目前這一頁（有變動或都沒變動時）→ 第一個有變動的頁 */
function landingPage(before: ReportSpec | undefined, after: ReportSpec, currentId: string, targetId?: string) {
  if (targetId && after.pages.some(p => p.id === targetId)) return targetId
  const widgets = (id: string, s?: ReportSpec) => JSON.stringify(s?.pages.find(p => p.id === id)?.widgets ?? null)
  const changed = after.pages.filter(p => widgets(p.id, before) !== widgets(p.id, after)).map(p => p.id)
  const hasCurrent = after.pages.some(p => p.id === currentId)
  if (hasCurrent && (changed.includes(currentId) || !changed.length)) return currentId
  return changed[0] ?? after.pages[0]?.id
}

function stop() {
  abort?.abort()
}

function pin(m: Message) {
  if (!m.visual) return
  report.pin(m.visual)
  m.pinned = true
  app.notify('success', tr('已釘選到「') + (report.page?.name ?? '') + '」')
}
</script>

<template>
  <div class="pane copilot">
    <div class="pane-head">
      <h2><Icon name="sparkle" /> Copilot</h2>
      <div class="head-actions">
        <button class="btn-icon" :title="tr('清除對話紀錄（重新開始）')" :disabled="busy || !messages.length" @click="clearChat"><Icon name="trash" /></button>
        <button class="btn-icon" :title="tr('關閉')" @click="report.pane = null"><Icon name="right" /></button>
      </div>
    </div>

    <div ref="list" class="messages">
      <div v-if="report.embed && embedAvailable === false" class="notice"><Icon name="info" /> {{ tr('這個畫面目前沒有開放 Copilot（系統還沒有設定 AI 模型）。') }}</div>
      <div v-else-if="!configured && !report.embed" class="notice">
        <Icon name="key" /> {{ tr('尚未設定 AI 模型。') }}
        <template v-if="auth.isAdmin">
          <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'ai' } })">{{ tr('前往設定') }}</a>
          {{ tr('選擇 OpenAI、Azure OpenAI、Azure AI Foundry 或 Anthropic Claude。') }}
        </template>
        <template v-else>{{ tr('請聯絡系統管理員設定 AI 模型。你仍然可以用「新增視覺效果」手動建立報表。') }}</template>
      </div>

      <div v-if="!messages.length" class="welcome">
        <div class="logo"><Icon name="sparkle" :size="28" /></div>
        <!-- 可以修改報表時：直接選 Ask 或 Agent（同下方輸入框的模式選單） -->
        <div v-if="!askOnly" class="modes" role="radiogroup" :aria-label="tr('Copilot 模式')">
          <button type="button" role="radio" class="mode-card" :class="{ on: mode === 'ask' }" :aria-checked="mode === 'ask'" :disabled="busy" @click="mode = 'ask'">
            <span class="mc-head"><Icon name="eye" :size="14" /> <b>Ask</b><span class="mc-sub">{{ tr('詢問資料') }}</span></span>
            <span class="mc-desc">{{ tr('回答問題並附上圖表，可以釘選到報表；不會修改報表。') }}</span>
          </button>
          <button type="button" role="radio" class="mode-card" :class="{ on: mode === 'agent' }" :aria-checked="mode === 'agent'" :disabled="busy" @click="mode = 'agent'">
            <span class="mc-head"><Icon name="sparkle" :size="14" /> <b>Agent</b><span class="mc-sub">{{ tr('修改報表') }}</span></span>
            <span class="mc-desc">{{ tr('也可以說「加一張…的圖」「把這張改成…」，我會修改報表並先試跑驗證。') }}</span>
          </button>
        </div>
        <p v-else class="mode-note"><b>{{ tr('Ask 模式') }}</b>{{ tr('：{0}不會修改報表。', report.snapshot ? tr('根據 {0} 發佈的快照回答，', new Date(report.snapshot.publishedAt).toLocaleString(dateLocale)) : tr('只查詢這份報表的資料，')) }}<template v-if="isSample">{{ tr('範例報表不能修改；想請 Copilot 幫你改，請先「另存副本」。') }}</template></p>
        <p v-if="!hasData && !report.embed && !report.snapshot" class="scope">{{ tr('這份報表還沒有資料集，先在「資料」窗格加入要用的資料集。') }}</p>
        <button v-for="s in suggestions" :key="s" class="suggestion" :disabled="!configured" @click="send(s)">{{ s }}</button>
      </div>

      <div v-for="(m, i) in messages" :key="i" class="msg" :class="[m.role, { error: m.error }]">
        <template v-if="m.role === 'user'">
          <div v-if="m.focus" class="asked-about"><Icon name="target" :size="11" /> {{ tr('針對 {0}', m.focus) }}</div>
          <div v-if="m.images" class="sent-images"><img v-for="(src, j) in m.images" :key="j" :src="src" :alt="tr('附加的圖片')" /></div>
          <div class="bubble">{{ m.text }}</div>
          <details v-if="m.detail" class="detail"><summary>{{ tr('製作指示') }}</summary><div class="detail-body">{{ m.detail }}</div></details>
        </template>
        <template v-else>
          <details v-if="m.steps?.length" class="steps">
            <summary>
              <Icon name="database" :size="12" />
              {{ tr('執行了 {0} 個步驟（{1} 秒）', m.steps.length, (m.steps.reduce((s, x) => s + x.elapsedMs, 0) / 1000).toFixed(1)) }}
            </summary>
            <ol>
              <li v-for="(s, j) in m.steps" :key="j" :class="{ bad: s.isError }">{{ s.summary }}</li>
            </ol>
          </details>
          <div v-if="m.visual" class="visual-card">
            <VisualHost :widget="m.visual.widget" :result="m.visual.result" class="mini" />
            <button v-if="!askOnly" class="btn sm" :disabled="m.pinned || !report.spec" @click="pin(m)">
              <Icon :name="m.pinned ? 'check' : 'pin'" :size="12" /> {{ m.pinned ? tr('已釘選') : tr('釘選到目前頁面') }}
            </button>
          </div>
          <div v-if="m.text" class="answer" v-html="renderMarkdown(m.text)" />
          <ol v-if="m.tasks" class="tasks">
            <li v-for="(t, ti) in m.tasks" :key="t.id" :class="isRetry(m.tasks, ti) ? 'retry' : t.state">
              <span class="ti">
                <span v-if="t.state === 'running'" class="spinner sm" />
                <svg v-else-if="t.state === 'done'" viewBox="0 0 16 16" width="16" height="16"><circle cx="8" cy="8" r="7.5" fill="#12B76A" /><path d="M4.8 8.2l2.1 2.1 4.3-4.4" fill="none" stroke="#fff" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" /></svg>
                <svg v-else-if="isRetry(m.tasks, ti)" viewBox="0 0 16 16" width="16" height="16"><circle cx="8" cy="8" r="7.5" fill="#F79009" /><path d="M8 4.6v4.2" stroke="#fff" stroke-width="1.7" stroke-linecap="round" /><circle cx="8" cy="11.2" r="1" fill="#fff" /></svg>
                <svg v-else-if="t.state === 'failed'" viewBox="0 0 16 16" width="16" height="16"><circle cx="8" cy="8" r="7.5" fill="#F04438" /><path d="M5.5 5.5l5 5M10.5 5.5l-5 5" stroke="#fff" stroke-width="1.7" stroke-linecap="round" /></svg>
                <svg v-else viewBox="0 0 16 16" width="16" height="16"><circle cx="8" cy="8" r="6.8" fill="none" stroke="#D0D5DD" stroke-width="1.4" :stroke-dasharray="t.state === 'skipped' ? '2 2' : undefined" /></svg>
              </span>
              <span class="tl">{{ t.label }}<small v-if="t.detail">{{ t.detail }}</small></span>
              <span v-if="t.state === 'done'" class="tag done">Done</span>
              <span v-else-if="t.state === 'running'" class="tag run">{{ tr('進行中') }}</span>
              <span v-else-if="isRetry(m.tasks, ti)" class="tag warn">{{ tr('需修正') }}</span>
              <span v-else-if="t.state === 'failed'" class="tag fail">{{ tr('有問題') }}</span>
            </li>
          </ol>
          <details v-if="m.detail" class="detail mine"><summary>{{ tr('整理好的製作指示') }}</summary><div class="detail-body answer" v-html="renderMarkdown(m.detail)" /></details>
          <div v-if="m.meta" class="meta">{{ m.meta }}</div>
        </template>
      </div>

      <div v-if="busy" class="msg assistant">
        <div v-if="phase === 'ask' || !messages[messages.length - 1]?.tasks" class="thinking"><span class="spinner sm" /> {{ phase === 'ask' ? tr('正在查詢資料來源並分析…') : tr('AI 正在處理…') }}
          <button v-if="phase === 'ask'" class="link" @click="stop">{{ tr('停止') }}</button>
        </div>
      </div>
    </div>

    <div v-if="hasFocus" class="focusbar">
      <div class="chips">
        <span class="label">{{ tr('聚焦') }}</span>
        <span v-for="w in focusVisuals" :key="w!.id" class="chip" :title="w!.title"><Icon name="viz" :size="11" /> {{ shortText(w!.title || tr('未命名')) }}
          <button :title="tr('移除')" @click="removeFocus('visual', w!.id)">×</button></span>
        <span v-if="pointText" class="chip"><Icon name="target" :size="11" /> {{ shortText(pointText) }}
          <button :title="tr('移除')" @click="removeFocus('point')">×</button></span>
        <span v-if="focus?.text" class="chip" :title="focus.text"><Icon name="quote" :size="11" /> 「{{ shortText(focus.text) }}」
          <button :title="tr('移除')" @click="removeFocus('text')">×</button></span>
      </div>
      <div v-if="!busy" class="fsugg">
        <button v-for="s in focusSuggestions" :key="s" :disabled="!configured" @click="send(s)">{{ s }}</button>
      </div>
    </div>
    <!-- Copilot 只用這份報表的資料集：在輸入框上方標出有幾個 -->
    <div v-if="!report.embed && !report.snapshot" class="ds-bar" :class="{ empty: !datasetCount }">
      <Icon name="database" :size="12" />
      <template v-if="datasetCount">
        <span :title="datasetList">{{ tr('資料集 {0} 個', datasetCount) }}</span>
        <span class="muted">{{ tr('· Copilot 只用這些資料回答') }}</span>
      </template>
      <span v-else>{{ tr('還沒有資料集，Copilot 不能回答') }}</span>
      <button type="button" class="link" @click="openData">{{ datasetCount ? tr('查看') : tr('加入資料集') }}</button>
    </div>
    <div v-if="images.length" class="attachments">
      <span v-for="(src, i) in images" :key="i" class="thumb">
        <img :src="src" :alt="tr('附加的圖片')" />
        <button :title="tr('移除')" @click="images.splice(i, 1)">×</button>
      </span>
      <span class="att-hint">{{ mode === 'agent' ? tr('AI 會參考圖片；要做報表時會參考版面、圖表類型與配色（不會照抄圖上的數字）') : tr('圖片會一起送給 AI 參考') }}</span>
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
        :placeholder="mode === 'agent' ? (hasFocus ? tr('針對聚焦的內容提問，或請我修改它…') : tr('問資料，或請我建立 / 修改報表…')) : (hasFocus ? tr('針對聚焦的內容提問…') : tr('詢問有關資料的問題（不會修改報表）…'))"
        @keydown.enter.exact.prevent="send()"
        @paste="onPaste"
      />
      <input ref="fileInput" type="file" accept="image/*" multiple hidden @change="onPick" />
      <div class="toolbar">
        <button v-if="!askOnly" class="attach" :disabled="!configured || busy || images.length >= MAX_IMAGES" :title="tr('附加圖片（也可以直接貼上或拖曳）')" @click="fileInput?.click()"><Icon name="image" /></button>
        <span v-if="askOnly" class="ask-only"><Icon name="eye" :size="12" /> {{ tr('Ask 模式') }}</span>
        <select v-else v-model="mode" class="mode-select" :disabled="busy" :title="mode === 'agent' ? tr('Agent：可以問資料，也可以直接建立 / 修改報表') : tr('Ask：只回答問題，不會修改報表')">
          <option value="agent">Agent</option>
          <option value="ask">Ask</option>
        </select>
        <select v-if="canPickModel" v-model="modelId" class="mode-select model-select" :disabled="busy" :title="tr('Copilot 用的 AI 模型（報表管理員、系統管理員可以切換）')" :aria-label="tr('AI 模型')">
          <option v-for="m in models!.models" :key="m.id" :value="m.id">{{ m.model }}{{ m.id === models!.defaultModel ? tr('（預設）') : '' }}</option>
        </select>
        <span class="spacer" />
        <button class="send" :disabled="!configured || busy || (!input.trim() && !(images.length && mode === 'agent'))" :title="tr('送出（Enter）')" @click="send()"><Icon name="send" /></button>
      </div>
    </div>
    <div class="disclaimer">{{ tr('AI 產生的內容可能有誤，數字皆來自{0}。Shift+Enter 換行{1}', report.snapshot ? tr('快照的結果') : tr('實際查詢結果'), askOnly ? '。' : tr('，可直接貼上截圖當作樣式參考。')) }}</div>
  </div>
</template>

<style scoped>
.copilot { display: flex; flex-direction: column; }
.pane-head h2 { display: flex; align-items: center; gap: 6px; }
.head-actions { display: flex; align-items: center; gap: 2px; }
.head-actions .btn-icon:disabled { opacity: .35; cursor: default; }
.messages { flex: 1; overflow-y: auto; padding: 4px 12px 12px; display: flex; flex-direction: column; gap: 12px; min-height: 0; }
.notice { background: #FFF4CE; border: 1px solid #F2C811; padding: 8px 10px; font-size: 12px; line-height: 1.6; }
.welcome { text-align: center; padding: 12px 4px; display: flex; flex-direction: column; gap: 8px; align-items: stretch; }
.welcome p { font-size: 13px; color: var(--fg-2); line-height: 1.6; margin: 4px 0 8px; }
.modes { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; text-align: left; }
.mode-card { display: flex; flex-direction: column; gap: 4px; padding: 10px 12px; border: 1px solid var(--line); border-radius: 6px; background: #fff; font: inherit; cursor: pointer; color: var(--fg-1); text-align: left; }
.mode-card:hover:not(:disabled) { border-color: #C8C6C4; }
.mode-card.on { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent) inset; background: #EFF6FC; }
.mode-card:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; }
.mode-card:disabled { cursor: default; opacity: 0.7; }
.mc-head { display: flex; align-items: center; gap: 6px; font-size: 13px; }
.mode-card.on .mc-head { color: var(--accent); }
.mc-sub { color: var(--fg-2); font-size: 12px; }
.mc-desc { font-size: 12px; color: var(--fg-2); line-height: 1.5; }
.welcome p.scope { font-size: 12px; color: var(--fg-3); margin: 0 0 4px; display: flex; align-items: center; justify-content: center; gap: 4px; }
@media (max-width: 420px) { .modes { grid-template-columns: 1fr; } }
.logo { color: #6D4FD6; background: #F1EDFC; width: 48px; height: 48px; border-radius: 50%; display: flex; align-items: center; justify-content: center; margin: 0 auto; }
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
.meta { font-size: 12px; color: var(--fg-3); }
.steps { font-size: 12px; color: var(--fg-2); }
.steps summary { cursor: pointer; display: flex; align-items: center; gap: 4px; }
.steps ol { margin: 4px 0 0; padding-left: 20px; line-height: 1.6; }
.steps li.bad { color: var(--danger); }
.visual-card { border: 1px solid var(--line); background: #FAF9F8; padding: 6px; display: flex; flex-direction: column; gap: 6px; }
.mini { height: 240px; }
.tasks { list-style: none; margin: 2px 0 0; padding: 10px 12px; display: flex; flex-direction: column; gap: 8px; background: #fff; border: 1px solid #EAECF0; border-radius: 10px; }
.tasks li { display: flex; align-items: center; gap: 9px; font-size: 13px; color: #344054; }
.tasks li.pending, .tasks li.skipped { color: #98A2B3; }
.tasks li.failed .tl { color: #B42318; }
.tasks .ti { width: 16px; height: 16px; flex: none; display: flex; align-items: center; justify-content: center; }
.tasks .tl { flex: 1; min-width: 0; line-height: 1.35; }
.tasks .tl small { display: block; font-size: 12.5px; color: #667085; margin-top: 1px; }
.tasks .tag { font-size: 12px; font-weight: 600; padding: 1px 8px; border-radius: 10px; flex: none; }
.tasks .tag.done { color: #067647; background: #DCFAE6; }
.tasks .tag.run { color: #5925DC; background: #F4F3FF; }
.tasks .tag.warn { color: #B54708; background: #FEF0C7; }
.tasks .tag.fail { color: #B42318; background: #FEE4E2; }
.thinking { font-size: 12px; color: var(--fg-2); display: flex; align-items: center; gap: 8px; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; font-size: 12px; }
.composer { margin: 0 12px; border: 1px solid #8A8886; border-radius: 6px; display: flex; flex-direction: column; background: #fff; }
.toolbar { display: flex; align-items: center; gap: 4px; padding: 0 4px 2px; }
.toolbar .spacer { flex: 1; }
.mode-select { font: inherit; font-size: 12px; border: 1px solid transparent; background: #F3F2F1; border-radius: 10px; padding: 2px 6px; cursor: pointer; color: var(--fg-1); }
.mode-select:hover:not(:disabled) { border-color: #C8C6C4; }
.model-select { max-width: 170px; overflow: hidden; text-overflow: ellipsis; }
.mode-note { font-size: 12px; color: var(--fg-2); }
.ds-bar { margin: 0 12px 6px; display: flex; align-items: center; gap: 6px; font-size: 12px; color: var(--fg-2); }
.ds-bar span[title] { color: var(--fg-1); font-weight: 600; cursor: help; }
.ds-bar.empty { color: #93370D; }
.ds-bar .link { margin-left: auto; padding: 0; }
.ask-only { font-size: 12px; color: var(--fg-2); background: #F3F2F1; border-radius: 10px; padding: 2px 8px; display: inline-flex; align-items: center; gap: 4px; }
.composer:focus-within { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
.composer textarea { flex: 1; border: none; outline: none; resize: none; font: inherit; font-size: 13px; padding: 8px 10px; background: transparent; }
.attach { border: none; background: none; color: var(--fg-2); padding: 6px; cursor: pointer; display: flex; }
.attach:hover:not(:disabled) { color: var(--accent); }
.attach:disabled { color: #C8C6C4; cursor: default; }
.composer.dragging { border-style: dashed; border-color: var(--accent); background: #F3F9FF; }
.attachments { margin: 0 12px 6px; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.thumb { position: relative; width: 56px; height: 42px; border: 1px solid var(--line); background: #fff; }
.thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
.thumb button { position: absolute; top: -6px; right: -6px; width: 16px; height: 16px; border-radius: 50%; border: none; background: #252423; color: #fff; font-size: 12px; line-height: 16px; padding: 0; cursor: pointer; }
.att-hint { font-size: 12px; color: var(--fg-3); flex-basis: 100%; }
.img-sugg { margin: 0 12px 6px; display: flex; flex-wrap: wrap; gap: 4px; }
.img-sugg button { font: inherit; font-size: 12px; border: 1px solid var(--line); background: #fff; padding: 3px 8px; border-radius: 12px; cursor: pointer; }
.img-sugg button:hover:not(:disabled) { border-color: var(--accent); background: #F3F9FF; }
.sent-images { display: flex; gap: 4px; justify-content: flex-end; margin-bottom: 4px; flex-wrap: wrap; }
.sent-images img { max-width: 120px; max-height: 80px; border: 1px solid var(--line); object-fit: cover; }
.send { border: none; background: none; color: var(--accent); padding: 6px 8px; cursor: pointer; display: flex; }
.send:disabled { color: #C8C6C4; cursor: default; }
.disclaimer { font-size: 11px; color: var(--fg-3); padding: 6px 12px 10px; }
.focusbar { border-top: 1px solid var(--line); padding: 8px 12px 0; display: grid; gap: 6px; background: #FBFAFD; }
.focusbar .chips { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.focusbar .label { font-size: 12px; color: #5C2E91; font-weight: 600; margin-right: 2px; }
.focusbar .chip { display: inline-flex; align-items: center; gap: 4px; font-size: 12px; background: #EFE9F7; color: #3B1C61; padding: 2px 4px 2px 8px; border-radius: 10px; max-width: 100%; }
.focusbar .chip button { border: 0; background: none; cursor: pointer; color: #5C2E91; font-size: 14px; line-height: 1; padding: 0 3px; }
.focusbar .fsugg { display: flex; flex-wrap: wrap; gap: 4px; }
.focusbar .fsugg button { font: inherit; font-size: 12px; border: 1px solid #D9CCEB; background: #fff; color: #3B1C61; padding: 3px 8px; border-radius: 12px; cursor: pointer; }
.focusbar .fsugg button:hover { background: #F3EEFA; }
.detail { margin-top: 4px; font-size: 12px; }
.detail summary { cursor: pointer; color: var(--fg-2); text-align: right; }
.detail.mine summary { text-align: left; color: #5C2E91; }
.detail.mine .detail-body { white-space: normal; background: #F7F4FB; }
.detail-body { white-space: pre-wrap; background: #F3F2F1; padding: 8px 10px; border-radius: 6px; margin-top: 4px; line-height: 1.6; max-height: 260px; overflow: auto; }
.asked-about { font-size: 12px; color: #5C2E91; margin: 0 0 3px auto; text-align: right; display: flex; gap: 4px; align-items: center; justify-content: flex-end; }
</style>
