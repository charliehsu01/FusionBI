<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ReportCanvas from '@/components/report/ReportCanvas.vue'
import PageTabs from '@/components/report/PageTabs.vue'
import FilterBar from '@/components/report/FilterBar.vue'
import VisualizationsPane from '@/components/panes/VisualizationsPane.vue'
import DataPane from '@/components/panes/DataPane.vue'
import CopilotPane from '@/components/copilot/CopilotPane.vue'
import ShareReportDialog from '@/components/report/ShareReportDialog.vue'
import ThemePane from '@/components/panes/ThemePane.vue'
import Modal from '@/components/common/Modal.vue'
import PublishDialog from '@/components/report/PublishDialog.vue'
import DataSourceWizard from '@/components/report/DataSourceWizard.vue'
import BriefDialog from '@/components/brief/BriefDialog.vue'
import { useReportStore, blankReport, type RightPane } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import NewPageDialog from '@/components/report/NewPageDialog.vue'
import type { ReportBrief, ReportSpec } from '@/api/types'
import { findLayout } from '@/utils/layouts'
import { visualTypeGroups } from '@/utils/visualTypes'

const report = useReportStore()
const app = useAppStore()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const ribbon = ref<'home' | 'insert' | 'view'>('home')
const showJson = ref(false)
/** 報表主題的浮動面板（上方「主題」按鈕） */
const themeOpen = ref(false)
const jsonText = ref('')
const jsonError = ref<string>()
const saveAs = ref(false)
const saveId = ref('')
const loadError = ref<string>()
const showPublish = ref(false)
const showWizard = ref(false)

async function init(id: string) {
  loadError.value = undefined
  // 打開報表一律是編輯狀態；要給人看時再按「閱讀模式」
  report.mode = 'edit'
  if (report.spec?.id === id && (report.isNew || route.query.draft)) return // AI 草稿已在 store 中
  report.briefFlow = undefined
  // 進入報表時預設打開 Copilot
  report.pane = 'copilot'
  if (id === 'new') {
    // 建立報表：先選資料來源，再問報告對象、目的、說明與版面風格（需求要對照資料欄位才整理得好）
    report.load(blankReport(), true)
    report.briefFlow = { scope: 'report', stage: 'data', brief: {} }
    return
  }
  try {
    await report.open(id)
    // ?page=…：打開到某一頁（例如轉移報表的「編輯這一頁」）
    const landing = typeof route.query.page === 'string' ? route.query.page : ''
    if (landing && report.spec?.pages.some(p => p.id === landing)) report.pageId = landing
    // 分享給我的權限是「只能看」：直接進閱讀模式（可以問 Copilot、另存副本）
    if (viewOnly.value) {
      report.pane = 'copilot'
      report.mode = 'read'
    }
    // ?read=1：直接用閱讀模式打開（例如左側選單的「平台總覽」），按「離開閱讀模式」就能修改
    else if (route.query.read) {
      report.pane = null
      report.mode = 'read'
    }
  } catch (e) {
    loadError.value = errorMessage(e)
  }
}

// ── 引導流程：（還沒有資料時）選資料 → 填需求 → 交給 Copilot 優化需求並產生 ──
const flow = computed(() => report.briefFlow)
const flowPageName = computed(() => report.spec?.pages.find(p => p.id === flow.value?.pageId)?.name)
const hasData = computed(() => !!report.spec?.datasets.length)

function briefNext(brief: ReportBrief, images: string[]) {
  if (!report.briefFlow) return
  report.briefFlow.brief = brief
  report.briefFlow.images = images
  if (hasData.value) startGenerate()
  else report.briefFlow.stage = 'data' // 保險：資料被移除了，先回去選資料
}
function briefSkip() {
  const scope = report.briefFlow?.scope
  report.briefFlow = undefined
  if (scope === 'report' && !hasData.value) showWizard.value = true // 保險：還沒有資料時照原本的流程選資料、手動建立
}
function briefClose() {
  const scope = report.briefFlow?.scope
  report.briefFlow = undefined
  // 只有「建立新報表」一開始就關掉才回首頁；已存在的報表關掉就留在原地
  if (scope === 'report' && !hasData.value && report.isNew) void router.push({ name: 'home' })
}
function dataDone() {
  // 選好資料：接著填報告需求（已經填過的話直接產生）
  const f = report.briefFlow
  if (!f) return
  if (f.brief.audience || f.brief.purpose || f.brief.description || f.images?.length) startGenerate()
  else f.stage = 'brief'
}
function dataClose() {
  // 建立報表時取消選資料：精靈自己會回首頁；新增頁面時取消：留下空白頁
  if (report.briefFlow?.scope === 'page' || hasData.value) report.briefFlow = undefined
}
/** 交給 Copilot：先優化需求（對照資料欄位整理成製作指示），接著直接產生，不用再確認 */
function startGenerate() {
  const f = report.briefFlow
  if (!f || !report.spec) return
  const layout = findLayout(f.brief.layoutId)
  if (f.scope === 'page' && f.pageId) report.pageId = f.pageId
  report.pendingGenerate = {
    brief: f.brief,
    label: (f.scope === 'report' ? tr('建立報表') : tr('製作頁面「{0}」', flowPageName.value)) + (layout ? tr('（版面：{0}）', layout.name) : f.images?.length ? tr('（依參考圖片編排）') : tr('（AI 自動編排）')),
    layoutId: f.brief.layoutId,
    targetPageId: f.scope === 'page' ? f.pageId : undefined,
    polish: true,
    images: f.images?.length ? f.images : undefined,
  }
  report.briefFlow = undefined
  report.pane = 'copilot'
}

function tidyLayout() {
  app.notify('success', report.tidyPage() ? tr('已整理版面：每一列排滿、同列等高') : tr('這一頁已經很整齊了'))
}

watch(() => route.params.id as string, id => id && init(id), { immediate: true })
if (!app.catalog) void app.loadCatalog()

// ── 閱讀模式：收起功能區與側邊窗格，只留報表本身（Esc 或右上角按鈕離開） ──
let paneBeforeRead: typeof report.pane = null
function enterRead() {
  paneBeforeRead = report.pane
  report.pane = null
  report.selectedId = undefined
  report.mode = 'read'
}
function exitRead() {
  if (viewOnly.value) return
  report.mode = 'edit'
  report.pane = paneBeforeRead
}
function onReadKey(e: KeyboardEvent) {
  if (e.key === 'Escape' && report.mode === 'read' && !document.querySelector('.overlay, .html-modal')) exitRead()
}
window.addEventListener('keydown', onReadKey)
onBeforeUnmount(() => window.removeEventListener('keydown', onReadKey))

/** 示範報表：大家共用的範例，不能修改（伺服器也會拒絕），只能複製一份再改 */
const isSample = computed(() => app.isSample(report.spec?.id))
/** 目前使用者對這份報表的權限（新報表 = 自己的） */
const myAccess = computed(() => (report.isNew ? 'manage' : report.spec?.myAccess ?? 'manage'))
const viewOnly = computed(() => !isSample.value && myAccess.value === 'view')
const canShare = computed(() => !isSample.value && !report.isNew && myAccess.value === 'manage')
/** 分享只有一層：從別人分享的報表另存的副本不能再分享（系統管理員不受限） */
const noReshare = computed(() => !auth.isAdmin && !!report.spec?.access?.copiedFromOwnerId)
const showShare = ref(false)
const ownerLabel = computed(() => {
  const a = report.spec?.access
  return a?.ownerId ? a.ownerName || tr('（未知）') : tr('系統管理員')
})
if (!app.samples.length) void app.loadSamples()

const confirmLeave = () => !report.dirty || confirm(isSample.value
  ? tr('示範報表的修改不會儲存。想保留的話，請先按「另存副本」複製一份。確定要離開？')
  : tr('報表有未儲存的變更，確定要離開？'))
onBeforeRouteLeave(confirmLeave)
onBeforeRouteUpdate((to, from) => (to.params.id === from.params.id || to.query.draft ? true : confirmLeave()))
const beforeUnload = (e: BeforeUnloadEvent) => { if (report.dirty) e.preventDefault() }
window.addEventListener('beforeunload', beforeUnload)
onBeforeUnmount(() => window.removeEventListener('beforeunload', beforeUnload))

function togglePane(p: RightPane) {
  report.pane = report.pane === p ? null : p
}

async function save() {
  if (!report.spec) return
  if (report.isNew && (report.spec.id === 'new-report' || report.spec.id === 'new')) {
    saveId.value = slug(report.spec.title)
    saveAs.value = true
    return
  }
  if (await report.save()) await router.replace({ name: 'report', params: { id: report.spec.id } })
}

// ── 另存副本：伺服器挑不重複的識別碼，副本含畫面上未儲存的修改 ──
const copyOpen = ref(false)
const copyTitle = ref('')
const copying = ref(false)
function openCopy() {
  if (!report.spec) return
  copyTitle.value = report.spec.title.endsWith('（副本）') ? report.spec.title : report.spec.title + tr('（副本）')
  copyOpen.value = true
}
async function confirmCopy() {
  if (!report.spec || !copyTitle.value.trim() || copying.value) return
  copying.value = true
  try {
    report.fillAxes()
    const copy = await api.duplicateReport(report.spec.id, { title: copyTitle.value.trim(), spec: report.spec })
    copyOpen.value = false
    await app.loadReports()
    // 先載入副本（原本報表未儲存的修改已經在副本裡），再切換網址，避免「未儲存」提示
    report.load(copy, false)
    await router.replace({ name: 'report', params: { id: copy.id } })
    app.notify('success', tr('已建立副本「{0}」，現在編輯的是副本', copy.title))
  } catch (e) {
    app.notify('error', tr('複製失敗：') + errorMessage(e), 8000)
  } finally {
    copying.value = false
  }
}

async function confirmSaveAs() {
  if (!report.spec) return
  // 識別碼已經被別的報表使用：存下去會覆蓋那一份
  if (app.reports.some(r => r.id === saveId.value) && !confirm(tr('識別碼「{0}」已經有另一份報表在使用，儲存會覆蓋那一份。確定要覆蓋嗎？', saveId.value))) return
  report.spec.id = saveId.value
  saveAs.value = false
  if (await report.save()) await router.replace({ name: 'report', params: { id: report.spec.id } })
}

function slug(s: string) {
  const ascii = s.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '')
  return ascii.length >= 3 ? ascii.slice(0, 50) : 'report-' + Date.now().toString(36)
}

function openJson() {
  jsonText.value = JSON.stringify(report.spec, null, 2)
  jsonError.value = undefined
  showJson.value = true
}

function applyJson() {
  try {
    const spec = JSON.parse(jsonText.value) as ReportSpec
    if (!Array.isArray(spec.pages) || !Array.isArray(spec.datasets)) throw new Error(tr('缺少 pages 或 datasets'))
    report.load(spec, report.isNew, true)
    showJson.value = false
  } catch (e) {
    jsonError.value = (e as Error).message
  }
}

</script>

<template>
  <div class="report-view">
    <!-- 功能區（Ribbon） -->
    <!-- 閱讀模式：只留報表 -->
    <div v-if="report.mode === 'read' && report.spec" class="read-bar">
      <Icon name="eye" :size="14" /> <b>{{ tr('閱讀模式') }}</b>
      <span v-if="viewOnly" class="muted small"><b>{{ tr('只能檢視') }}</b>{{ tr('：{0} 分享給你的權限是「只能看」。可以切換頁面、篩選、問 Copilot；想修改請另存副本。', ownerLabel) }}</span>
      <span v-else class="muted small">{{ tr('只顯示報表，可以切換頁面、篩選與點選圖表；按 Esc 或右邊按鈕回到編輯') }}</span>
      <span class="spacer" />
      <button class="btn sm copilot-toggle" :class="{ on: report.pane === 'copilot' }" :title="tr('問 Copilot（Ask 模式，不會修改報表）')"
        @click="report.pane = report.pane === 'copilot' ? null : 'copilot'"><Icon name="sparkle" :size="12" /> Copilot</button>
      <button v-if="viewOnly" class="btn sm primary" @click="openCopy"><Icon name="copy" :size="12" /> {{ tr('另存副本') }}</button>
      <button v-else class="btn sm primary" @click="exitRead"><Icon name="edit" :size="12" /> {{ tr('回到編輯') }}</button>
    </div>
    <div v-else class="ribbon">
      <div class="ribbon-tabs">
        <button :class="{ on: ribbon === 'home' }" @click="ribbon = 'home'">{{ tr('常用') }}</button>
        <button :class="{ on: ribbon === 'insert' }" @click="ribbon = 'insert'">{{ tr('插入') }}</button>
        <button :class="{ on: ribbon === 'view' }" @click="ribbon = 'view'">{{ tr('檢視') }}</button>
      </div>

      <div class="ribbon-body">
        <template v-if="ribbon === 'home'">
          <div class="group">
            <button class="rb big" :disabled="!report.dirty || report.mode === 'read' || isSample" :title="isSample ? tr('示範報表不能修改，請用「另存副本」複製一份再改') : undefined" @click="save"><Icon name="save" :size="22" /><span>{{ tr('儲存') }}</span></button>
            <button class="rb big" :disabled="!report.spec || report.isNew" :title="tr('複製這份報表（含畫面上還沒儲存的修改），原本的報表不變')" @click="openCopy"><Icon name="copy" :size="22" /><span>{{ tr('另存副本') }}</span></button>
            <button v-if="canShare" class="rb big" :class="{ on: !!(report.spec?.access?.users.length || (report.spec?.access?.everyone ?? 'none') !== 'none') }"
              :disabled="noReshare"
              :title="noReshare ? tr('這份是從 {0} 分享給你的報表另存的副本，只能自己使用，不能再分享給別人', report.spec?.access?.copiedFromOwnerName || tr('別人')) : tr('分享給其他人（只能看或可以編輯）')" @click="showShare = true"><Icon name="share" :size="22" /><span>{{ tr('分享') }}</span></button>
          </div>
          <div class="group">
            <button class="rb big" :disabled="report.running" @click="report.run(true)"><Icon name="refresh" :size="22" /><span>{{ tr('重新整理') }}</span></button>
            <span class="group-label">{{ tr('資料') }}</span>
          </div>
          <div class="group">
            <button class="rb big" :disabled="report.mode === 'read'" @click="report.addWidget('bar')"><Icon name="viz" :size="22" /><span>{{ tr('新增視覺效果') }}</span></button>
            <button class="rb big" :disabled="report.mode === 'read'" @click="report.showNewPage = true"><Icon name="page" :size="22" /><span>{{ tr('新增頁面') }}</span></button>
            <button class="rb big" :disabled="report.mode === 'read' || !report.page?.widgets.length" :title="tr('讓這一頁每一列排滿、同一列等高（不改順序）')" @click="tidyLayout"><Icon name="tiles" :size="22" /><span>{{ tr('整理版面') }}</span></button>
            <span class="group-label">{{ tr('插入') }}</span>
          </div>
          <div class="group">
            <button class="rb big" :disabled="report.mode === 'read'" @click="report.showAddData = true"><Icon name="database" :size="22" /><span>{{ tr('加入資料集') }}</span></button>
            <button class="rb big" @click="router.push({ name: 'model' })"><Icon name="model" :size="22" /><span>{{ tr('管理關聯') }}</span></button>
            <span class="group-label">{{ tr('資料 / 模型') }}</span>
          </div>
          <div class="group">
            <button class="rb big" :class="{ on: themeOpen }" :disabled="!report.spec" :title="tr('整份報表的風格、配色、字型與卡片外觀')" @click="themeOpen = !themeOpen"><Icon name="palette" :size="22" /><span>{{ tr('主題') }}</span></button>
            <span class="group-label">{{ tr('樣式') }}</span>
          </div>
          <div class="group">
            <button class="rb big copilot-btn" :class="{ on: report.pane === 'copilot' }" @click="togglePane('copilot')"><Icon name="sparkle" :size="22" /><span>Copilot</span></button>
            <span class="group-label">AI</span>
          </div>
          <div class="group">
            <button class="rb big" :disabled="!report.spec" @click="showPublish = true"><Icon name="focus" :size="22" /><span>{{ tr('發佈 / 常駐') }}</span></button>
            <button class="rb big" :disabled="!report.spec" :title="tr('收起功能區與窗格，只看報表（Esc 回到編輯）')" @click="enterRead"><Icon name="eye" :size="22" /><span>{{ tr('閱讀模式') }}</span></button>
            <span class="group-label">{{ tr('分享') }}</span>
          </div>
          <!-- 不常用：放在「分享」群組的右邊 -->
          <div class="group">
            <button class="rb big" :title="tr('查看或直接編輯這份報表的 JSON 規格')" @click="openJson"><Icon name="sql" :size="22" /><span>{{ tr('報表規格') }}</span></button>
            <span class="group-label">{{ tr('進階') }}</span>
          </div>
        </template>

        <template v-else-if="ribbon === 'insert'">
          <!-- 視覺效果依用途分組，HTML 自由排版放最後 -->
          <div v-for="g in visualTypeGroups" :key="g.name" class="group">
            <button v-for="t in g.types" :key="t.type" class="rb big" :disabled="report.mode === 'read'" :title="t.label" @click="report.addWidget(t.type)">
              <Icon :name="t.type" :size="22" /><span>{{ t.short }}</span>
            </button>
            <span class="group-label">{{ g.name }}</span>
          </div>
          <div class="group">
            <button class="rb big" :disabled="report.mode === 'read'" @click="report.showNewPage = true"><Icon name="page" :size="22" /><span>{{ tr('新頁面') }}</span></button>
          </div>
        </template>

        <template v-else>
          <div class="group">
            <button class="rb big" :class="{ on: report.showFilters }" @click="report.showFilters = !report.showFilters"><Icon name="filter" :size="22" /><span>{{ tr('篩選') }}</span></button>
            <button class="rb big" :class="{ on: report.pane === 'visualizations' }" @click="togglePane('visualizations')"><Icon name="viz" :size="22" /><span>{{ tr('視覺效果') }}</span></button>
            <button class="rb big" :class="{ on: report.pane === 'data' }" @click="togglePane('data')"><Icon name="data" :size="22" /><span>{{ tr('資料') }}</span></button>
            <button class="rb big" :class="{ on: report.pane === 'copilot' }" @click="togglePane('copilot')"><Icon name="sparkle" :size="22" /><span>Copilot</span></button>
            <span class="group-label">{{ tr('顯示窗格') }}</span>
          </div>
        </template>
      </div>
    </div>

    <div v-if="isSample && report.mode !== 'read'" class="sample-bar">
      <Icon name="info" :size="14" />
      <span><b>{{ tr('這是示範報表，不能修改。') }}</b>{{ tr('可以自由瀏覽、切換頁面與篩選；也可以先試著改改看，但不會被儲存。想保留修改，請「複製一份來改」，之後都在自己的副本上編輯。') }}</span>
      <span class="spacer" />
      <button class="btn sm primary" @click="openCopy"><Icon name="copy" :size="12" /> {{ tr('複製一份來改') }}</button>
    </div>

    <div v-if="loadError" class="load-error"><Icon name="warning" /> {{ loadError }}</div>

    <div v-else-if="report.spec" class="workspace">
      <!-- 報表主題：從上方「主題」打開的浮動面板（不佔右側窗格，改了立刻看到效果） -->
      <div v-if="themeOpen && report.spec" class="theme-pop" @keydown.esc="themeOpen = false">
        <ThemePane @close="themeOpen = false" />
      </div>
      <div class="main">
        <FilterBar v-if="report.showFilters" />
        <ReportCanvas />
        <PageTabs />
      </div>


      <!-- Copilot 一直掛著（只隱藏），切到別的窗格再回來，對話跟進行中的工作都還在 -->
      <!-- 閱讀模式：只留 Copilot（只能詢問，不會修改報表） -->
      <aside v-show="report.pane && (report.mode !== 'read' || report.pane === 'copilot')" class="side" :class="{ wide: report.pane === 'copilot' }">
        <VisualizationsPane v-if="report.pane === 'visualizations'" />
        <DataPane v-else-if="report.pane === 'data'" />
        <CopilotPane v-show="report.pane === 'copilot'" />
      </aside>
      <div v-if="report.mode !== 'read'" class="rail-right">
        <button :class="{ on: report.pane === 'visualizations' }" :title="tr('視覺效果')" @click="togglePane('visualizations')"><Icon name="viz" /></button>
        <button :class="{ on: report.pane === 'data' }" :title="tr('資料')" @click="togglePane('data')"><Icon name="data" /></button>
        <button :class="{ on: report.pane === 'copilot' }" title="Copilot" class="ai" @click="togglePane('copilot')"><Icon name="sparkle" /></button>
      </div>
    </div>

    <Modal v-if="showJson" :title="tr('報表規格（JSON）')" width="900px" @close="showJson = false">
      <p class="muted small">{{ tr('這份規格就是報表的全部定義：datasets 從哪些 MCP 來源取資料、widgets 的 SQL 如何融合。存檔後每次執行都照它跑。') }}</p>
      <textarea v-model="jsonText" class="code json" spellcheck="false" :readonly="report.mode === 'read'" />
      <div v-if="jsonError" class="error small">{{ jsonError }}</div>
      <template #footer>
        <button class="btn" @click="showJson = false">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="report.mode === 'read'" @click="applyJson">{{ tr('套用') }}</button>
      </template>
    </Modal>

    <DataSourceWizard v-if="showWizard && report.spec" mode="create" @close="showWizard = false" @done="showWizard = false" />

    <!-- 引導流程 -->
    <BriefDialog v-if="flow?.stage === 'brief' && report.spec" :scope="flow.scope" :initial="flow.brief" :initial-images="flow.images" :page-name="flowPageName" :has-data="hasData"
                 @next="briefNext" @skip="briefSkip" @close="briefClose" />
    <DataSourceWizard v-if="flow?.stage === 'data' && report.spec" :mode="flow.scope === 'report' ? 'create' : 'add'" guided @close="dataClose" @done="dataDone" />
    <DataSourceWizard v-if="report.showAddData && report.spec" mode="add" @close="report.showAddData = false" @done="report.showAddData = false" />

    <PublishDialog v-if="showPublish && report.spec" :id="report.spec.id" :can-publish="!report.dirty && !report.isNew" :can-manage="isSample ? auth.isAdmin : myAccess === 'manage'" @close="showPublish = false" />

    <NewPageDialog v-if="report.showNewPage && report.spec" @close="report.showNewPage = false" />

    <ShareReportDialog v-if="showShare" @close="showShare = false" />
    <Modal v-if="copyOpen" :title="tr('另存副本')" width="440px" @close="copyOpen = false">
      <label class="field"><span>{{ tr('副本名稱') }}</span><input v-model="copyTitle" maxlength="200" @keydown.enter="confirmCopy" /></label>
      <p class="muted small">{{ tr('副本包含目前畫面上的內容{0}，會另外存成一份新報表；原本的報表維持{1}。', report.dirty ? tr('（含還沒儲存的修改）') : '', report.dirty ? tr('上次儲存的版本') : tr('不變')) }}</p>
      <template #footer>
        <button class="btn" @click="copyOpen = false">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="!copyTitle.trim() || copying" @click="confirmCopy">{{ copying ? tr('複製中…') : tr('建立副本並開啟') }}</button>
      </template>
    </Modal>

    <Modal v-if="saveAs" :title="tr('儲存報表')" width="440px" @close="saveAs = false">
      <label class="field"><span>{{ tr('報表名稱') }}</span><input v-model="report.spec!.title" /></label>
      <label class="field"><span>{{ tr('識別碼（網址用，小寫英數與 -）') }}</span><input v-model="saveId" /></label>
      <template #footer>
        <button class="btn" @click="saveAs = false">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="!/^[a-z0-9][a-z0-9_-]{0,63}$/.test(saveId)" @click="confirmSaveAs">{{ tr('儲存') }}</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.report-view { flex: 1; display: flex; flex-direction: column; min-width: 0; min-height: 0; }
.ribbon { background: #fff; border-bottom: 1px solid var(--line); flex-shrink: 0; }
.ribbon-tabs { display: flex; align-items: center; height: 32px; padding: 0 8px; gap: 2px; }
.ribbon-tabs > button { border: none; background: none; padding: 6px 12px; font-size: 13px; cursor: pointer; border-bottom: 2px solid transparent; color: var(--fg-1); }
.ribbon-tabs > button.on { border-bottom-color: var(--brand); font-weight: 600; }
.spacer { flex: 1; }
.read-bar { display: flex; align-items: center; gap: 8px; padding: 6px 12px; background: #fff; border-bottom: 1px solid var(--line); font-size: 13px; flex-shrink: 0; }
.read-bar .spacer { flex: 1; }
.sample-bar { display: flex; align-items: center; gap: 8px; padding: 6px 12px; background: #FFF8E1; border-bottom: 1px solid #F2D58A; font-size: 12px; color: #5C4400; flex-shrink: 0; line-height: 1.5; }
.sample-bar .spacer { flex: 1; }
.sample-bar :deep(svg) { flex: none; }
.sample-bar .btn { flex: none; }
.ribbon-body { display: flex; align-items: stretch; height: 74px; padding: 4px 8px 0; overflow-x: auto; }
.group { display: flex; align-items: flex-start; gap: 2px; padding: 0 8px; border-right: 1px solid #EDEBE9; position: relative; padding-bottom: 16px; }
.group-label { position: absolute; bottom: 2px; left: 0; right: 0; text-align: center; font-size: 11px; color: var(--fg-3); }
.rb { border: 1px solid transparent; background: none; cursor: pointer; display: flex; flex-direction: column; align-items: center; gap: 3px; padding: 4px 6px; font-size: 12px; color: var(--fg-1); min-width: 52px; border-radius: 2px; }
.rb:hover:not(:disabled) { background: #F3F2F1; border-color: #E1DFDD; }
.rb:disabled { color: #A19F9D; cursor: default; }
.rb.on { background: #EDEBE9; }
.rb span { white-space: nowrap; }
.copilot-btn :deep(svg) { color: #744EC2; }
.copilot-toggle :deep(svg) { color: #744EC2; }
.copilot-toggle.on { background: #F1ECFA; border-color: #C9B8EC; color: #5B3BA8; }
.workspace { flex: 1; display: flex; min-height: 0; position: relative; }
.main { flex: 1; display: flex; flex-direction: column; min-width: 0; }
.side { width: 272px; flex-shrink: 0; border-left: 1px solid var(--line); background: var(--pane-bg); display: flex; flex-direction: column; min-height: 0; }
.side.wide { width: 380px; }
.side.filters { width: 232px; }
.collapsed { width: 28px; border-left: 1px solid var(--line); background: var(--pane-bg); display: flex; flex-direction: column; align-items: center; gap: 8px; padding-top: 10px; cursor: pointer; font-size: 12px; }
.collapsed span { writing-mode: vertical-rl; }
.theme-pop { position: absolute; top: 8px; right: 44px; bottom: 8px; width: 340px; z-index: 30; background: #fff; border: 1px solid var(--line); box-shadow: 0 12px 32px rgba(0, 0, 0, 0.18); border-radius: 4px; display: flex; flex-direction: column; overflow: hidden; }
.rail-right { width: 36px; border-left: 1px solid var(--line); background: #fff; display: flex; flex-direction: column; align-items: center; padding-top: 6px; gap: 2px; }
.rail-right button { width: 30px; height: 30px; border: none; background: none; cursor: pointer; color: var(--fg-2); border-radius: 2px; display: flex; align-items: center; justify-content: center; }
.rail-right button:hover { background: #F3F2F1; }
.rail-right button.on { background: #EDEBE9; color: var(--fg-1); box-shadow: inset 2px 0 0 var(--brand); }
.rail-right .ai { color: #744EC2; }
.load-error { padding: 24px; color: var(--danger); display: flex; gap: 8px; }
.json { width: 100%; height: calc(60 * var(--vh, 1vh)); box-sizing: border-box; }
.error { color: var(--danger); }
</style>
