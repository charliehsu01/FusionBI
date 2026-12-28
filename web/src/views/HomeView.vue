<script setup lang="ts">
import { brand } from '@/utils/brand'
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import Modal from '@/components/common/Modal.vue'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import { sourceKindIcon, sourceKindLabel } from '@/utils/catalog'
import { timeAgo } from '@/utils/format'
import type { SampleReportInfo } from '@/api/types'

const app = useAppStore()
const router = useRouter()
const auth = useAuthStore()

onMounted(() => { if (!auth.user?.mustChangePassword) { void app.loadReports(); void app.loadStatus(); void loadSamples() } })

// ── 示範報表：內建的範例（本機模擬資料），讓大家了解能做出什麼 ──
/** 一般員工看不到被管理員移除的示範報表（只有管理員能還原） */
const samples = computed(() => app.samples.filter(s => s.exists || auth.isAdmin))
/** 「報表」清單不重複列出示範報表 */
const myReports = computed(() => app.reports.filter(r => !app.isSample(r.id)))
/** 自己建立的（清單 API 只回傳擁有者資訊給能管理的人） */
const isMine = (r: { access?: { ownerId?: string | null } | null; ownerName?: string }) => !!auth.user && r.access?.ownerId === auth.user.id
const restoring = ref<string>()
const COLLAPSE_KEY = 'fusionbi.home.samples.collapsed'
const samplesCollapsed = ref(readCollapsed())
function readCollapsed() {
  try { return localStorage.getItem(COLLAPSE_KEY) === '1' } catch { return false }
}
function toggleSamples() {
  samplesCollapsed.value = !samplesCollapsed.value
  try { localStorage.setItem(COLLAPSE_KEY, samplesCollapsed.value ? '1' : '0') } catch { /* 瀏覽器不允許儲存 */ }
}
const loadSamples = () => app.loadSamples()
async function restore(s: SampleReportInfo) {
  if (s.exists && !confirm(`「${s.title}」已經被修改過。還原會把它換回內建的版本，修改的內容會不見。\n\n想保留修改的話，請先用「複製一份來改」另存。確定還原？`)) return
  restoring.value = s.id
  try {
    await api.restoreSample(s.id)
    await Promise.all([loadSamples(), app.loadReports()])
    app.notify('success', `已還原「${s.title}」`)
  } catch (e) {
    app.notify('error', '還原失敗：' + errorMessage(e), 8000)
  } finally {
    restoring.value = undefined
  }
}

// ── 複製報表：伺服器挑不重複的識別碼，複製後直接打開副本 ──
const copyFrom = ref<{ id: string; title: string }>()
const copyTitle = ref('')
const copying = ref(false)
function openCopy(id: string, title: string) {
  copyFrom.value = { id, title }
  copyTitle.value = title.endsWith('（副本）') ? title : title + '（副本）'
}
async function confirmCopy() {
  if (!copyFrom.value || !copyTitle.value.trim() || copying.value) return
  copying.value = true
  try {
    const copy = await api.duplicateReport(copyFrom.value.id, { title: copyTitle.value.trim() })
    copyFrom.value = undefined
    await app.loadReports()
    app.notify('success', `已建立副本「${copy.title}」`)
    await router.push({ name: 'report', params: { id: copy.id } })
  } catch (e) {
    app.notify('error', '複製失敗：' + errorMessage(e), 8000)
  } finally {
    copying.value = false
  }
}

async function remove(id: string, title: string) {
  if (!confirm(`確定刪除報表「${title}」？此動作無法復原。`)) return
  await api.deleteReport(id)
  await Promise.all([app.loadReports(), loadSamples()])
  app.notify('success', '已刪除')
}
</script>

<template>
  <div class="home">
    <div class="hero">
      <div>
        <h1>歡迎使用 {{ brand.name }}</h1>
        <p>連接 Google MCP Toolbox、Tableau 等 MCP 資料來源，跨來源融合成報表；用自然語言提問或讓 AI 組合報表，存檔後每次固定產生。</p>
      </div>
    </div>

    <section class="create">
      <button class="tile" @click="router.push({ name: 'report', params: { id: 'new' } })">
        <Icon name="report" :size="28" />
        <b>建立報表</b>
        <span>回答報告對象、目的與說明，挑一種版面風格，AI 會整理需求並產生報表；也可以跳過，直接選資料手動建立</span>
      </button>
      <button v-if="auth.isAdmin" class="tile" @click="router.push({ name: 'settings', query: { tab: 'sources' } })">
        <Icon name="plug" :size="28" />
        <b>連接資料來源</b>
        <span>新增 Google Toolbox、Tableau 或其他 MCP server（管理員）</span>
      </button>
      <button v-else class="tile" @click="router.push({ name: 'data' })">
        <Icon name="data" :size="28" />
        <b>工具</b>
        <span>瀏覽系統管理員已設定好的 MCP 資料集，先預覽內容再做報表</span>
      </button>
    </section>

    <section v-if="samples.length" class="samples">
      <div class="samples-head">
        <h2>示範報表</h2>
        <span class="muted small">使用內建的本機模擬資料，不需要連線就能打開。示範報表不能修改，想動手實驗請「複製一份來改」，在自己的副本上改。</span>
        <button class="btn-icon sm" :title="samplesCollapsed ? '展開' : '收合'" @click="toggleSamples"><Icon :name="samplesCollapsed ? 'chevronRight' : 'chevronDown'" :size="14" /></button>
      </div>
      <div v-if="!samplesCollapsed" class="sample-grid">
        <article v-for="s in samples" :key="s.id" class="sample" :class="{ gone: !s.exists }">
          <div class="sample-top" @click="s.exists && router.push({ name: 'report', params: { id: s.id } })">
            <div class="sample-title">
              <Icon name="report" class="ic" />
              <b>{{ s.title }}</b>
            </div>
            <div class="sample-meta">
              <span class="muted small">{{ s.pageCount }} 頁 · {{ s.visualCount }} 個視覺效果</span>
              <span v-if="!s.exists" class="pill off">已刪除</span>
              <span v-else-if="s.edited" class="pill warn" title="和內建的版本不同">已修改</span>
            </div>
            <p>{{ s.description }}</p>
          </div>
          <div class="sample-foot">
            <template v-if="s.exists">
              <button v-if="s.edited && auth.isAdmin" class="btn sm" :disabled="restoring === s.id" title="換回內建的版本" @click="restore(s)">還原</button>
              <button class="btn sm" @click="openCopy(s.id, s.title)"><Icon name="copy" :size="12" /> 複製一份來改</button>
              <button class="btn sm primary" @click="router.push({ name: 'report', params: { id: s.id } })">開啟</button>
            </template>
            <button v-else-if="auth.isAdmin" class="btn sm" :disabled="restoring === s.id" @click="restore(s)">還原示範報表</button>
          </div>
        </article>
      </div>
    </section>

    <div class="cols">
      <section class="panel">
        <h2>報表</h2>
        <table v-if="myReports.length" class="list">
          <thead><tr><th>名稱</th><th>擁有者</th><th>頁面</th><th>視覺效果</th><th>更新</th><th /></tr></thead>
          <tbody>
            <tr v-for="r in myReports" :key="r.id" @click="router.push({ name: 'report', params: { id: r.id } })">
              <td><div class="name"><Icon name="report" class="ic" /><div><b>{{ r.title }}</b>
                <span v-if="r.myAccess === 'view'" class="perm view" title="分享給你的權限：只能看（可以另存副本來改）">只能看</span>
                <span v-else-if="r.myAccess === 'edit'" class="perm edit" title="分享給你的權限：可以編輯（不能刪除、不能改分享）">可以編輯</span>
                <span v-if="r.shared && r.myAccess === 'manage'" class="perm shared" title="已分享給其他人"><Icon name="share" :size="10" /> 已分享</span>
                <div class="muted small">{{ r.description }}</div></div></div></td>
              <td class="muted small">{{ isMine(r) ? '我' : r.ownerName }}</td>
              <td>{{ r.pageCount }}</td>
              <td>{{ r.visualCount }}</td>
              <td class="muted">{{ timeAgo(r.updatedAt) }}</td>
              <td class="acts">
                <button class="btn-icon sm" title="複製報表" @click.stop="openCopy(r.id, r.title)"><Icon name="copy" :size="14" /></button>
                <button v-if="r.myAccess === 'manage'" class="btn-icon sm" title="刪除" @click.stop="remove(r.id, r.title)"><Icon name="trash" :size="14" /></button>
              </td>
            </tr>
          </tbody>
        </table>
        <p v-else class="muted">還沒有報表。{{ samples.length ? '可以從上方的示範報表「複製一份來改」，或按「建立報表」開始。' : '' }}</p>
      </section>

      <section class="panel side">
        <h2>資料來源</h2>
        <div v-for="s in app.status?.sources ?? []" :key="s.id" class="source">
          <Icon :name="sourceKindIcon(s.kind, s.id)" :size="18" />
          <div class="grow">
            <b>{{ s.name }}</b>
            <div class="muted small">{{ sourceKindLabel(s.kind, s.id) }}</div>
          </div>
          <span class="pill" :class="s.enabled ? 'ok' : 'off'">{{ s.enabled ? '啟用' : '停用' }}</span>
        </div>
        <button v-if="auth.isAdmin" class="btn sm" @click="router.push({ name: 'settings', query: { tab: 'sources' } })"><Icon name="plus" :size="12" /> 新增資料來源</button>
        <p v-else class="muted small">資料來源連線由系統管理員設定。需要新的資料請聯絡管理員。</p>

        <h2 class="mt">AI 模型</h2>
        <div class="source">
          <Icon name="sparkle" :size="18" />
          <div class="grow"><b>{{ app.status?.llm.model ?? '尚未設定' }}</b></div>
          <span class="pill" :class="app.status?.llm.configured ? 'ok' : 'off'">{{ app.status?.llm.configured ? '可用' : '未設定' }}</span>
        </div>
      </section>
    </div>

    <Modal v-if="copyFrom" title="複製報表" width="440px" @close="copyFrom = undefined">
      <label class="field"><span>副本名稱</span><input v-model="copyTitle" maxlength="200" @keydown.enter="confirmCopy" /></label>
      <p class="muted small">會複製「{{ copyFrom.title }}」上次儲存的版本（所有頁面、資料集、主題與設定），另外存成一份新報表；原本的報表不變。</p>
      <template #footer>
        <button class="btn" @click="copyFrom = undefined">取消</button>
        <button class="btn primary" :disabled="!copyTitle.trim() || copying" @click="confirmCopy">{{ copying ? '複製中…' : '建立副本並開啟' }}</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.perm { font-size: 10.5px; font-weight: 600; border-radius: 8px; padding: 0 6px; margin-left: 6px; white-space: nowrap; display: inline-flex; align-items: center; gap: 3px; vertical-align: 1px; }
.perm.view { background: #F2F4F7; color: #475467; }
.perm.edit { background: #EFF8FF; color: #175CD3; }
.perm.shared { background: #ECFDF3; color: #027A48; }
.home { flex: 1; overflow: auto; padding: 28px 36px; background: #FAF9F8; }
.hero h1 { margin: 0; font-size: 26px; font-weight: 600; }
.hero p { margin: 8px 0 0; color: var(--fg-2); max-width: 760px; line-height: 1.6; }
.create { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; margin: 24px 0; }
.tile { background: #fff; border: 1px solid var(--line); padding: 16px; display: flex; flex-direction: column; align-items: flex-start; gap: 8px; cursor: pointer; text-align: left; font: inherit; }
.tile:hover { border-color: #8A8886; box-shadow: 0 2px 8px rgba(0, 0, 0, 0.08); }
.tile span { font-size: 12px; color: var(--fg-2); line-height: 1.5; }
.tile :deep(svg) { color: var(--accent); }
.cols { display: grid; grid-template-columns: 2fr 1fr; gap: 16px; }
.panel { background: #fff; border: 1px solid var(--line); padding: 16px 20px; }
.panel h2 { margin: 0 0 12px; font-size: 16px; font-weight: 600; }
.mt { margin-top: 20px !important; }
.list { width: 100%; border-collapse: collapse; font-size: 13px; }
.list th { text-align: left; font-weight: 600; font-size: 12px; color: var(--fg-2); padding: 6px 8px; border-bottom: 1px solid var(--line); }
.list td { padding: 10px 8px; border-bottom: 1px solid #F3F2F1; }
.list tbody tr { cursor: pointer; }
.list tbody tr:hover { background: #F3F2F1; }
.name { display: flex; gap: 10px; align-items: flex-start; }
.ic { color: #E8A317; margin-top: 2px; }
.source { display: flex; align-items: center; gap: 10px; padding: 8px 0; border-bottom: 1px solid #F3F2F1; font-size: 13px; }
.grow { flex: 1; min-width: 0; }
.pill { font-size: 11px; padding: 2px 8px; border-radius: 10px; }
.pill.ok { background: #DFF6DD; color: #107C10; }
.pill.off { background: #F3F2F1; color: var(--fg-2); }
.error { color: var(--danger); white-space: pre-wrap; }
.acts { white-space: nowrap; }
.samples { margin: 0 0 24px; }
.samples-head { display: flex; align-items: baseline; gap: 12px; margin-bottom: 10px; }
.samples-head h2 { margin: 0; font-size: 16px; font-weight: 600; white-space: nowrap; }
.samples-head .small { flex: 1; }
.sample-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); gap: 12px; }
.sample { background: #fff; border: 1px solid var(--line); display: flex; flex-direction: column; border-top: 3px solid #E8A317; }
.sample:hover { box-shadow: 0 2px 8px rgba(0, 0, 0, 0.08); border-color: #C8C6C4; border-top-color: #E8A317; }
.sample.gone { opacity: 0.7; border-top-color: #C8C6C4; }
.sample-top { padding: 12px 14px 8px; flex: 1; cursor: pointer; }
.sample.gone .sample-top { cursor: default; }
.sample-title { display: flex; gap: 8px; align-items: flex-start; font-size: 14px; }
.sample-title .ic { flex: none; }
.sample-top p { margin: 6px 0 0; font-size: 12px; color: var(--fg-2); line-height: 1.6; display: -webkit-box; -webkit-line-clamp: 3; -webkit-box-orient: vertical; overflow: hidden; }
.sample-meta { display: flex; align-items: center; gap: 6px; margin: 4px 0 0 24px; }
.sample-foot { display: flex; align-items: center; justify-content: flex-end; gap: 6px; padding: 8px 14px; border-top: 1px solid #F3F2F1; flex-wrap: wrap; }
.pill.warn { background: #FFF4CE; color: #8A6100; }
@media (max-width: 1000px) { .create, .cols { grid-template-columns: 1fr; } }
</style>
