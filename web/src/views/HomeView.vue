<script setup lang="ts">
import { dateLocale, tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import Modal from '@/components/common/Modal.vue'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import { isBuiltInSource } from '@/utils/catalog'
import { timeAgo } from '@/utils/format'
import type { SampleReportInfo } from '@/api/types'

const app = useAppStore()
const router = useRouter()
const auth = useAuthStore()

onMounted(() => {
  if (auth.user?.mustChangePassword) return
  void app.loadReports(); void app.loadStatus(); void loadSamples()
  if (!app.catalog) void app.loadCatalog()
})

// ── 你可以用的資料：四種來源（目錄已依角色權限過濾） ──
const builtInIds = computed(() => new Set((app.status?.sources ?? []).filter(s => s.builtIn || isBuiltInSource(s.id)).map(s => s.id)))
/** 開始使用的三個步驟：依目前狀態打勾 */
const data = computed(() => {
  const sources = app.catalog?.sources ?? []
  const uploads = sources.find(s => s.sourceId === 'uploads')?.datasets ?? []
  const company = sources.filter(s => s.sourceId !== 'uploads' && !builtInIds.value.has(s.sourceId) && !isBuiltInSource(s.sourceId))
  const samplesSrc = sources.filter(s => builtInIds.value.has(s.sourceId) || isBuiltInSource(s.sourceId))
  return {
    companyTools: company.reduce((n, s) => n + s.datasets.length, 0),
    companySources: company.length,
    public: uploads.filter(d => d.group === '公開資料集').length,
    mine: uploads.filter(d => d.group === '我的資料').length,
    sharedToMe: uploads.filter(d => d.group === '分享給我').length,
    samples: samplesSrc.reduce((n, s) => n + s.datasets.length, 0),
  }
})

// ── 示範報表：內建的範例（本機模擬資料），讓大家了解能做出什麼 ──
/** 一般員工看不到被管理員移除的示範報表（只有管理員能還原） */
const samples = computed(() => app.samples.filter(s => s.exists || auth.isAdmin))
/** 「報表」清單不重複列出示範報表；分成我的、分享給我的、（系統管理員）其他人的 */
const allReports = computed(() => app.reports.filter(r => !app.isSample(r.id)))
const mineList = computed(() => allReports.value.filter(r => r.mine))
const sharedList = computed(() => allReports.value.filter(r => !r.mine && r.sharedVia))
/** 系統管理員的「全部報表」：系統裡所有人的報表（可以搜尋名稱或擁有者） */
const allSearch = ref('')
const allList = computed(() => {
  const q = allSearch.value.trim().toLowerCase()
  return q ? allReports.value.filter(r => (r.title + ' ' + (r.ownerName ?? '')).toLowerCase().includes(q)) : allReports.value
})
type ReportTab = 'mine' | 'shared' | 'all'
const readTab = (): ReportTab | null => { try { const v = localStorage.getItem('fb.homeTab'); return v === 'mine' || v === 'shared' || v === 'all' ? v : null } catch { return null } }
const pickedTab = ref<ReportTab | null>(readTab())
/** 沒選過頁籤：有自己的報表就先看自己的，否則看分享給我的 */
const tab = computed<ReportTab>({
  get: () => {
    const t = pickedTab.value
    if (t === 'all' && !auth.isAdmin) return 'mine'
    return t ?? (mineList.value.length || !sharedList.value.length ? 'mine' : 'shared')
  },
  set: v => { pickedTab.value = v; try { localStorage.setItem('fb.homeTab', v) } catch { /* 無痕模式：不記住 */ } },
})
const now = Date.now()
const snapState = (r: { snapshotPublishedAt?: string | null; snapshotExpiresAt?: string | null }) =>
  !r.snapshotPublishedAt ? null : r.snapshotExpiresAt && new Date(r.snapshotExpiresAt).getTime() <= now ? 'expired' : 'live'
const restoring = ref<string>()
const showSamples = ref(false)
const loadSamples = () => app.loadSamples()
async function restore(s: SampleReportInfo) {
  if (s.exists && !confirm(tr('「{0}」已經被修改過。還原會把它換回內建的版本，修改的內容會不見。\n\n想保留修改的話，請先用「複製一份來改」另存。確定還原？', s.title))) return
  restoring.value = s.id
  try {
    await api.restoreSample(s.id)
    await Promise.all([loadSamples(), app.loadReports()])
    app.notify('success', tr('已還原「{0}」', s.title))
  } catch (e) {
    app.notify('error', tr('還原失敗：') + errorMessage(e), 8000)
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
  copyTitle.value = title.endsWith('（副本）') ? title : title + tr('（副本）')
}
async function confirmCopy() {
  if (!copyFrom.value || !copyTitle.value.trim() || copying.value) return
  copying.value = true
  try {
    const copy = await api.duplicateReport(copyFrom.value.id, { title: copyTitle.value.trim() })
    copyFrom.value = undefined
    await app.loadReports()
    app.notify('success', tr('已建立副本「{0}」', copy.title))
    await router.push({ name: 'report', params: { id: copy.id } })
  } catch (e) {
    app.notify('error', tr('複製失敗：') + errorMessage(e), 8000)
  } finally {
    copying.value = false
  }
}

async function remove(id: string, title: string) {
  if (!confirm(tr('確定刪除報表「{0}」？此動作無法復原。', title))) return
  await api.deleteReport(id)
  await Promise.all([app.loadReports(), loadSamples()])
  app.notify('success', tr('已刪除'))
}
</script>

<template>
  <div class="home">
    <header class="hero">
      <div class="hero-text">
        <h1><span class="line">{{ tr('把散在各處的資料，變成一份') }}</span><br><span class="line">{{ tr('看得懂的報表') }}</span></h1>
        <p>{{ tr('公司系統、大家共用的檔案、你自己的 Excel，都能放在同一份報表裡。說出想看什麼，Copilot 幫你挑圖、排版。') }}</p>
        <div class="cta">
          <button class="btn primary lg" @click="router.push({ name: 'report', params: { id: 'new' } })"><Icon name="sparkle" :size="14" /> {{ tr('建立報表') }}</button>
          <button class="btn lg" @click="router.push({ name: 'mydata' })"><Icon name="upload" :size="14" /> {{ tr('上傳 Excel') }}</button>
        </div>
      </div>

      <ol class="steps" :aria-label="tr('開始使用')">
        <li>
          <span class="dot">1</span>
          <div>
            <b>{{ tr('準備資料') }}</b>
            <p>{{ tr('用公司資料來源、公開資料集，或上傳自己的 CSV / Excel。') }}</p>
            <a href="#" @click.prevent="router.push({ name: 'data' })">{{ tr('看看有哪些資料') }}</a>
          </div>
        </li>
        <li>
          <span class="dot">2</span>
          <div>
            <b>{{ tr('說出想看什麼') }}</b>
            <p>{{ tr('例如「各區每月營收和目標達成率」，Copilot 會挑圖、排好版面，你再微調。') }}</p>
            <a href="#" @click.prevent="router.push({ name: 'report', params: { id: 'new' } })">{{ tr('建立新報表') }}</a>
          </div>
        </li>
        <li>
          <span class="dot">3</span>
          <div>
            <b>{{ tr('分享給同事') }}</b>
            <p>{{ tr('在報表按「分享」給指定的人，或發佈成常駐畫面、嵌入其他系統。') }}</p>
            <span class="muted small">{{ tr('做好報表後在「常用 → 分享」') }}</span>
          </div>
        </li>
      </ol>
    </header>

    <section class="datasets">
      <div class="sec-head">
        <h2>{{ tr('平台資源') }}</h2>
        <span v-if="app.catalogLoading" class="muted small"><span class="spinner sm" /> {{ tr('讀取中…') }}</span>
      </div>
      <div class="data-grid">
        <button class="data-card" @click="router.push({ name: 'data' })">
          <span class="dc-icon company"><Icon name="plug" :size="18" /></span>
          <span class="dc-body">
            <b>{{ tr('公司資料來源') }}</b>
            <template v-if="data.companyTools">
              <span class="dc-num">{{ data.companyTools }}<small> {{ tr('個工具') }}</small></span>
              <span class="dc-desc">{{ tr('來自 {0} 個資料來源，{1}', data.companySources, auth.canManageAccess ? tr('你看得到全部工具') : tr('依你的角色開放')) }}</span>
            </template>
            <template v-else>
              <span class="dc-num muted">—</span>
              <span class="dc-desc">{{ auth.isAdmin ? tr('還沒有連接公司的資料來源') : tr('還沒有開放給你。請工具管理員把你加進角色') }}</span>
            </template>
          </span>
        </button>
        <button class="data-card" @click="router.push({ name: 'mydata' })">
          <span class="dc-icon mine"><Icon name="folder" :size="18" /></span>
          <span class="dc-body">
            <b>{{ tr('我的資料') }}</b>
            <span class="dc-num">{{ data.mine }}<small> {{ tr('份') }}</small></span>
            <span class="dc-desc">{{ data.sharedToMe ? tr('另外有 {0} 份是別人分享給你的', data.sharedToMe) : tr('你上傳的檔案，可以分享給指定的人') }}</span>
          </span>
        </button>
        <button class="data-card" @click="router.push({ name: 'data' })">
          <span class="dc-icon public"><Icon name="table" :size="18" /></span>
          <span class="dc-body">
            <b>{{ tr('公開資料集') }}</b>
            <span class="dc-num">{{ data.public }}<small> {{ tr('份') }}</small></span>
            <span class="dc-desc">{{ tr('管理員上傳、所有人都能用的 CSV / Excel') }}</span>
          </span>
        </button>
        <button class="data-card" @click="showSamples = true">
          <span class="dc-icon sample"><Icon name="report" :size="18" /></span>
          <span class="dc-body">
            <b>{{ tr('範例教學報表') }}</b>
            <span class="dc-num">{{ samples.filter(x => x.exists).length }}<small> {{ tr('份') }}</small></span>
            <span class="dc-desc">{{ tr('入門上手：打開看看怎麼做，複製一份就能自己改') }}</span>
          </span>
        </button>
      </div>
      <p v-if="auth.isAdmin" class="admin-links small">
        <Icon name="settings" :size="12" /> {{ tr('管理：') }}
        <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'sources' } })">{{ tr('公司資料來源') }}</a>
        <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'public' } })">{{ tr('公開資料集') }}</a>
        <a href="#" @click.prevent="router.push({ name: 'access' })">{{ tr('角色與權限') }}</a>
      </p>
      <p v-else-if="auth.canManageAccess" class="admin-links small">
        <Icon name="shield" :size="12" /> <a href="#" @click.prevent="router.push({ name: 'access' })">{{ tr('管理角色與工具權限') }}</a>
      </p>
    </section>


    <div class="reports">
      <section class="panel">
        <div class="r-head">
          <h2>{{ tr('報表') }}</h2>
          <div class="r-tabs" role="tablist" :aria-label="tr('報表')">
            <button role="tab" :aria-selected="tab === 'mine'" :class="{ on: tab === 'mine' }" @click="tab = 'mine'">{{ tr('我的報表') }}<span class="n">{{ mineList.length }}</span></button>
            <button role="tab" :aria-selected="tab === 'shared'" :class="{ on: tab === 'shared' }" @click="tab = 'shared'">{{ tr('分享給我的') }}<span class="n">{{ sharedList.length }}</span></button>
            <button v-if="auth.isAdmin" role="tab" :aria-selected="tab === 'all'" :class="{ on: tab === 'all' }" :title="tr('系統裡所有人的報表，只有系統管理員看得到')" @click="tab = 'all'"><Icon name="shield" :size="12" /> {{ tr('全部報表') }}<span class="n">{{ allReports.length }}</span></button>
          </div>
        </div>

        <!-- 我的報表：顯示分享與發佈狀態 -->
        <template v-if="tab === 'mine'">
          <table v-if="mineList.length" class="list">
            <thead><tr><th>{{ tr('名稱') }}</th><th class="c-state">{{ tr('分享 / 發佈') }}</th><th class="c-num">{{ tr('頁面') }}</th><th class="c-num">{{ tr('視覺效果') }}</th><th class="c-time">{{ tr('更新') }}</th><th /></tr></thead>
            <tbody>
              <tr v-for="r in mineList" :key="r.id" @click="router.push({ name: 'report', params: { id: r.id } })">
                <td><div class="name"><Icon name="report" class="ic" /><div><b>{{ r.title }}</b>
                  <span v-if="r.access?.copiedFromOwnerId" class="perm view" :title="tr('從別人分享的報表另存的副本，只能自己使用，不能再分享')">{{ tr('{0} 的副本', r.access.copiedFromOwnerName || tr('別人')) }}</span>
                  <div class="muted small desc">{{ r.description }}</div></div></div></td>
                <td class="c-state">
                  <span v-if="r.sharedEveryone" class="perm shared" :title="tr('分享給所有人')"><Icon name="share" :size="10" /> {{ tr('所有人') }}</span>
                  <span v-if="r.shareCount" class="perm shared" :title="tr('指定分享的人數')"><Icon name="share" :size="10" /> {{ tr('{0} 人', r.shareCount) }}</span>
                  <span v-if="snapState(r) === 'live'" class="perm pub" :title="tr('{0} 到期', new Date(r.snapshotExpiresAt!).toLocaleString(dateLocale))"><Icon name="image" :size="10" /> {{ tr('已發佈快照') }}</span>
                  <span v-else-if="snapState(r) === 'expired'" class="perm expired" :title="tr('{0} 已過期，要重新發佈', new Date(r.snapshotExpiresAt!).toLocaleString(dateLocale))">{{ tr('快照已過期') }}</span>
                  <span v-if="!r.shared && !snapState(r)" class="muted small">—</span>
                </td>
                <td class="c-num">{{ r.pageCount }}</td>
                <td class="c-num">{{ r.visualCount }}</td>
                <td class="muted c-time nowrap">{{ timeAgo(r.updatedAt) }}</td>
                <td class="acts">
                  <button class="btn-icon sm" :title="tr('複製報表')" @click.stop="openCopy(r.id, r.title)"><Icon name="copy" :size="14" /></button>
                  <button class="btn-icon sm" :title="tr('刪除')" @click.stop="remove(r.id, r.title)"><Icon name="trash" :size="14" /></button>
                </td>
              </tr>
            </tbody>
          </table>
          <p v-else class="muted">{{ tr('還沒有自己的報表。按上方的「建立報表」開始，或打開') }}<a href="#" @click.prevent="showSamples = true">{{ tr('範例教學報表') }}</a>{{ tr('複製一份來改。') }}</p>
        </template>

        <!-- 分享給我的：顯示是誰分享的、給我的權限 -->
        <template v-else-if="tab === 'shared'">
          <table v-if="sharedList.length" class="list">
            <thead><tr><th>{{ tr('名稱') }}</th><th class="c-owner">{{ tr('分享者') }}</th><th class="c-perm">{{ tr('我的權限') }}</th><th class="c-time">{{ tr('更新') }}</th><th /></tr></thead>
            <tbody>
              <tr v-for="r in sharedList" :key="r.id" @click="router.push({ name: 'report', params: { id: r.id } })">
                <td><div class="name"><Icon name="report" class="ic" /><div><b>{{ r.title }}</b>
                  <div class="muted small desc">{{ r.description }}</div></div></div></td>
                <td class="c-owner"><b class="who">{{ r.ownerName }}</b><div class="muted small">{{ r.sharedVia === 'everyone' ? tr('分享給所有人') : tr('分享給你') }}</div></td>
                <td class="c-perm">
                  <span v-if="r.myAccess === 'view'" class="perm view" :title="tr('只能看；可以另存副本，但副本不能再分享')">{{ tr('只能看') }}</span>
                  <span v-else class="perm edit" :title="tr('可以編輯內容；不能刪除、不能再分享')">{{ tr('可以編輯') }}</span>
                </td>
                <td class="muted c-time nowrap">{{ timeAgo(r.updatedAt) }}</td>
                <td class="acts">
                  <button class="btn-icon sm" :title="tr('另存副本（只能自己用，不能再分享）')" @click.stop="openCopy(r.id, r.title)"><Icon name="copy" :size="14" /></button>
                </td>
              </tr>
            </tbody>
          </table>
          <p v-else class="muted">{{ tr('還沒有人分享報表給你。別人分享後，會出現在這裡。') }}</p>
        </template>

        <!-- 系統管理員：系統裡所有人的報表 -->
        <template v-else>
          <div class="all-bar">
            <span class="muted small"><Icon name="shield" :size="12" /> {{ tr('系統管理員才看得到這個頁籤：列出所有人的報表，可以打開、複製或刪除。') }}</span>
            <input v-model="allSearch" class="all-search" :placeholder="tr('搜尋報表名稱或擁有者')" :aria-label="tr('搜尋報表名稱或擁有者')" />
          </div>
          <table v-if="allList.length" class="list">
            <thead><tr><th>{{ tr('名稱') }}</th><th class="c-owner">{{ tr('擁有者') }}</th><th class="c-state">{{ tr('分享 / 發佈') }}</th><th class="c-time">{{ tr('更新') }}</th><th /></tr></thead>
            <tbody>
              <tr v-for="r in allList" :key="r.id" @click="router.push({ name: 'report', params: { id: r.id } })">
                <td><div class="name"><Icon name="report" class="ic" /><div><b>{{ r.title }}</b>
                  <div class="muted small desc">{{ r.description }}</div></div></div></td>
                <td class="c-owner">{{ r.mine ? tr('我') : r.ownerName }}</td>
                <td class="c-state">
                  <span v-if="r.sharedEveryone" class="perm shared"><Icon name="share" :size="10" /> {{ tr('所有人') }}</span>
                  <span v-if="r.shareCount" class="perm shared"><Icon name="share" :size="10" /> {{ tr('{0} 人', r.shareCount) }}</span>
                  <span v-if="snapState(r) === 'live'" class="perm pub"><Icon name="image" :size="10" /> {{ tr('已發佈快照') }}</span>
                  <span v-else-if="snapState(r) === 'expired'" class="perm expired">{{ tr('快照已過期') }}</span>
                  <span v-if="!r.shared && !snapState(r)" class="muted small">—</span>
                </td>
                <td class="muted c-time nowrap">{{ timeAgo(r.updatedAt) }}</td>
                <td class="acts">
                  <button class="btn-icon sm" :title="tr('複製報表')" @click.stop="openCopy(r.id, r.title)"><Icon name="copy" :size="14" /></button>
                  <button class="btn-icon sm" :title="tr('刪除')" @click.stop="remove(r.id, r.title)"><Icon name="trash" :size="14" /></button>
                </td>
              </tr>
            </tbody>
          </table>
          <p v-else class="muted">{{ allSearch ? tr('找不到符合的報表。') : tr('系統裡還沒有報表。') }}</p>
        </template>
      </section>

    </div>

    <Modal v-if="showSamples" :title="tr('範例教學報表')" width="760px" @close="showSamples = false">
      <p class="muted modal-intro">{{ tr('用範例資料做好的報表，示範不同的版面和圖表。先打開看看，喜歡哪一份就「複製一份來改」，換成自己的資料或調整版面；範例本身不會被改到。') }}</p>
      <div class="tutorials">
        <article v-for="t in samples" :key="t.id" class="tutorial" :class="{ gone: !t.exists }">
          <span class="t-icon"><Icon name="report" :size="18" /></span>
          <div class="t-body">
            <b>{{ t.title }}</b>
            <span class="muted small">{{ tr('{0} 頁，{1} 個視覺效果', t.pageCount, t.visualCount) }}
              <span v-if="!t.exists" class="pill off">{{ tr('已刪除') }}</span>
              <span v-else-if="t.edited" class="pill warn" :title="tr('和內建的版本不同')">{{ tr('已修改') }}</span>
            </span>
            <p>{{ t.description }}</p>
          </div>
          <div class="t-acts">
            <template v-if="t.exists">
              <button class="btn sm primary" @click="showSamples = false; router.push({ name: 'report', params: { id: t.id } })">{{ tr('打開看看') }}</button>
              <button class="btn sm" @click="showSamples = false; openCopy(t.id, t.title)"><Icon name="copy" :size="12" /> {{ tr('複製一份來改') }}</button>
              <button v-if="t.edited && auth.isAdmin" class="btn sm" :disabled="restoring === t.id" :title="tr('換回內建的版本')" @click="restore(t)">{{ tr('還原') }}</button>
            </template>
            <button v-else-if="auth.isAdmin" class="btn sm" :disabled="restoring === t.id" @click="restore(t)">{{ tr('還原') }}</button>
          </div>
        </article>
        <p v-if="!samples.length" class="muted">{{ tr('目前沒有範例教學報表。') }}</p>
      </div>
    </Modal>

    <Modal v-if="copyFrom" :title="tr('複製報表')" width="440px" @close="copyFrom = undefined">
      <label class="field"><span>{{ tr('副本名稱') }}</span><input v-model="copyTitle" maxlength="200" @keydown.enter="confirmCopy" /></label>
      <p class="muted small">{{ tr('會複製「{0}」上次儲存的版本（所有頁面、資料集、主題與設定），另外存成一份新報表；原本的報表不變。', copyFrom.title) }}</p>
      <template #footer>
        <button class="btn" @click="copyFrom = undefined">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="!copyTitle.trim() || copying" @click="confirmCopy">{{ copying ? tr('複製中…') : tr('建立副本並開啟') }}</button>
      </template>
    </Modal>
  </div>
</template>

<style scoped>
.perm { font-size: 11px; font-weight: 600; border-radius: 8px; padding: 0 6px; margin-left: 6px; white-space: nowrap; display: inline-flex; align-items: center; gap: 3px; vertical-align: 1px; }
.perm.view { background: #F2F4F7; color: #475467; }
.perm.edit { background: #EFF8FF; color: #175CD3; }
.perm.shared { background: #ECFDF3; color: #027A48; }
.perm.pub { background: #F4F3FF; color: #5925DC; }
.perm.expired { background: #FEF0C7; color: #93370D; }
.c-state .perm:first-child { margin-left: 0; }
.c-state { white-space: nowrap; }
.who { font-weight: 600; font-size: 13px; }
/* 報表頁籤：我的 / 分享給我的 / 其他人的 */
.r-head { display: flex; align-items: center; gap: 18px; flex-wrap: wrap; margin-bottom: 12px; border-bottom: 1px solid var(--line); }
.r-head h2 { margin: 0 0 8px !important; }
.r-tabs { display: flex; gap: 4px; }
.r-tabs button { border: none; background: none; font: inherit; font-size: 13.5px; padding: 8px 10px; cursor: pointer; color: var(--fg-2); border-bottom: 2px solid transparent; margin-bottom: -1px; display: inline-flex; align-items: center; gap: 6px; }
.r-tabs button:hover { color: var(--fg); }
.r-tabs button.on { color: var(--fg); font-weight: 600; border-bottom-color: #F2C811; }
.r-tabs button:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.all-bar { display: flex; align-items: center; gap: 12px; margin-bottom: 10px; flex-wrap: wrap; }
.all-bar .muted { display: inline-flex; align-items: center; gap: 4px; }
.all-search { margin-left: auto; width: 240px; max-width: 100%; padding: 5px 8px; border: 1px solid var(--line); font-size: 13px; }
.r-tabs .n { font-size: 11.5px; font-weight: 600; background: #F3F2F1; color: var(--fg-2); border-radius: 9px; padding: 0 7px; line-height: 18px; }
.r-tabs button.on .n { background: #252423; color: #fff; }
.home { flex: 1; overflow: auto; padding: 28px 36px; background: #FAF9F8; }
.home > section, .home > .hero { max-width: 1600px; margin-left: auto; margin-right: auto; }
/* 寬螢幕：內容置中，不會全部擠在左邊 */
.hero { display: grid; grid-template-columns: minmax(0, 1.15fr) minmax(0, 1fr); gap: 40px; align-items: center; background: #fff; border: 1px solid var(--line); border-radius: 12px; padding: 36px 40px; margin-bottom: 28px; }
.hero h1 { margin: 0; font-size: 30px; line-height: 1.35; font-weight: 700; letter-spacing: -0.01em; }
/* 標題固定在「一份」後面換行，每一行內不再斷開 */
.hero h1 .line { white-space: nowrap; }
.hero-text p { margin: 14px 0 0; color: var(--fg-2); line-height: 1.7; font-size: 15px; max-width: 34em; }
.cta { display: flex; gap: 10px; margin-top: 24px; flex-wrap: wrap; }
.btn.lg { padding: 9px 18px; font-size: 14px; display: inline-flex; gap: 8px; align-items: center; }

/* 開始使用：真的有先後，所以用編號；做過的步驟打勾 */
.steps { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 0; position: relative; }
.steps li { display: flex; gap: 14px; padding: 12px 0; position: relative; }
.steps li:not(:last-child)::after { content: ''; position: absolute; left: 13px; top: 42px; bottom: -6px; width: 2px; background: #A7D7A5; }
.dot { width: 28px; height: 28px; border-radius: 50%; border: 2px solid #107C10; color: #fff; display: grid; place-items: center; font-weight: 700; font-size: 13px; flex: none; background: #107C10; position: relative; z-index: 1; }
.steps b { font-size: 15px; }
.steps p { margin: 3px 0 4px; color: var(--fg-2); font-size: 13px; line-height: 1.6; }
.steps a { font-size: 13px; color: var(--accent); }

/* 你可以用的資料：四種資料，各一張 */
.datasets { margin-bottom: 28px; }
.sec-head { display: flex; align-items: baseline; gap: 12px; margin-bottom: 10px; }
.sec-head h2, .samples-head h2, .panel h2 { margin: 0; font-size: 16px; font-weight: 600; }
.data-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; }
.data-card { display: flex; gap: 12px; align-items: flex-start; text-align: left; padding: 14px 16px; background: #fff; border: 1px solid var(--line); border-radius: 8px; cursor: pointer; font: inherit; color: var(--fg-1); }
.data-card:hover { border-color: #8A8886; }
.data-card:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.dc-icon { width: 34px; height: 34px; border-radius: 8px; display: grid; place-items: center; flex: none; }
.dc-icon.company { background: #EBF3FC; color: #0F6CBD; }
.dc-icon.public { background: #E8F6EC; color: #107C10; }
.dc-icon.mine { background: #F1ECFA; color: #5B3BA8; }
.dc-icon.sample { background: #FFF4E0; color: #B35C00; }
.dc-body { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
.dc-body b { font-size: 13px; font-weight: 600; }
.dc-num { font-size: 24px; font-weight: 600; line-height: 1.2; margin-top: 2px; }
.dc-num small { font-size: 12px; font-weight: 400; color: var(--fg-2); }
.dc-desc { font-size: 12px; color: var(--fg-2); line-height: 1.5; }
.admin-links { margin: 10px 0 0; color: var(--fg-2); display: flex; gap: 14px; align-items: center; }

.reports { margin-bottom: 24px; max-width: 1600px; margin-left: auto; margin-right: auto; }
.modal-intro { margin: 0 0 14px; line-height: 1.6; }
.tutorials { display: flex; flex-direction: column; gap: 10px; max-height: calc(60 * var(--vh, 1vh)); overflow: auto; }
.tutorial { display: flex; gap: 12px; align-items: flex-start; border: 1px solid var(--line); border-radius: 8px; padding: 12px 14px; }
.tutorial.gone { opacity: .6; }
.t-icon { width: 34px; height: 34px; border-radius: 8px; background: #FFF4E0; color: #B35C00; display: grid; place-items: center; flex: none; }
.t-body { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
.t-body p { margin: 4px 0 0; font-size: 13px; color: var(--fg-2); line-height: 1.55; }
.t-acts { display: flex; flex-direction: column; gap: 6px; flex: none; }
.nowrap { white-space: nowrap; }
/* 報表說明最多兩行，清單才不會被長說明撐得很高 */
.list .desc { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; margin-top: 2px; }
.list .c-owner { white-space: nowrap; }
/* 平板：資源卡兩欄；手機：一欄、縮小留白，報表清單只留名稱與更新時間 */
@media (max-width: 1100px) {
  .data-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
@media (max-width: 1000px) {
  .hero { grid-template-columns: 1fr; padding: 28px 24px; gap: 24px; }
  .hero h1 { font-size: 24px; }
}
@media (max-width: 700px) {
  .list .c-num, .list .c-state { display: none; }
}
@media (max-width: 600px) {
  .home { padding: 16px 12px; }
  .hero { padding: 20px 16px; border-radius: 10px; margin-bottom: 20px; }
  .hero h1 { font-size: 21px; }
  .hero h1 .line { white-space: normal; }
  .hero-text p { font-size: 14px; }
  .cta .btn.lg { flex: 1 1 100%; justify-content: center; }
  .data-grid { grid-template-columns: 1fr; }
  .admin-links { flex-wrap: wrap; gap: 6px 14px; }
  .panel { padding: 14px 12px; }
  .list .c-owner { display: none; }
  .list td { padding: 10px 6px; }
  .list .desc { -webkit-line-clamp: 1; }
}
.panel { background: #fff; border: 1px solid var(--line); padding: 16px 20px; }
.panel h2 { margin-bottom: 12px; }
.mt { margin-top: 20px !important; }
.list { width: 100%; border-collapse: collapse; font-size: 13px; }
.list th { white-space: nowrap; text-align: left; font-weight: 600; font-size: 12px; color: var(--fg-2); padding: 6px 8px; border-bottom: 1px solid var(--line); }
.list td { padding: 10px 8px; border-bottom: 1px solid #F3F2F1; }
.list tbody tr { cursor: pointer; }
.list tbody tr:hover { background: #F3F2F1; }
.name { display: flex; gap: 10px; align-items: flex-start; }
.ic { color: #E8A317; margin-top: 2px; }
.source { display: flex; align-items: center; gap: 10px; padding: 8px 0; border-bottom: 1px solid #F3F2F1; font-size: 13px; }
.grow { flex: 1; min-width: 0; }
.pill { font-size: 12px; padding: 2px 8px; border-radius: 10px; }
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
