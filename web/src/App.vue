<script setup lang="ts">
import { PLATFORM_REPORT_ID } from '@/utils/platform'
import { UI_SCALES, uiScale, setUiScale } from '@/utils/uiScale'
import { tr } from '@/i18n'
import BrandLogo from '@/components/common/BrandLogo.vue'
import { brand } from '@/utils/brand'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'
import { useAuthStore } from '@/stores/auth'
import ChangePasswordDialog from '@/components/common/ChangePasswordDialog.vue'
import LanguageSwitch from '@/components/common/LanguageSwitch.vue'

const app = useAppStore()
const report = useReportStore()
const route = useRoute()
const router = useRouter()

const auth = useAuthStore()
const menuOpen = ref(false)
const showPassword = ref(false)

// 登入後才載入系統狀態與報表清單
watch(() => [auth.user?.id, auth.user?.mustChangePassword] as const, ([id, must]) => {
  if (!id || must) return
  void app.loadStatus()
  void app.loadReports()
}, { immediate: true })

function onUnauthorized() {
  if (!auth.user) return
  auth.expire()
  app.notify('info', tr('登入已過期或帳號權限已變更，請重新登入。'))
  void router.push({ name: 'login', query: { redirect: route.fullPath } })
}
onMounted(() => window.addEventListener('fusionbi:unauthorized', onUnauthorized))
// 使用者選單：點外面或按 Esc 才關（裡面有「介面大小」可以點，不能滑鼠一移開就消失）
const userBox = ref<HTMLElement>()
const closeMenu = (e: Event) => {
  if (!menuOpen.value) return
  if (e instanceof KeyboardEvent ? e.key === 'Escape' : !userBox.value?.contains(e.target as Node)) menuOpen.value = false
}
onMounted(() => { document.addEventListener('mousedown', closeMenu); document.addEventListener('keydown', closeMenu) })
onBeforeUnmount(() => { document.removeEventListener('mousedown', closeMenu); document.removeEventListener('keydown', closeMenu) })
onBeforeUnmount(() => window.removeEventListener('fusionbi:unauthorized', onUnauthorized))

async function logout() {
  menuOpen.value = false
  if (report.spec && report.dirty && !confirm(tr('報表還有尚未儲存的變更，確定要登出嗎？'))) return
  await auth.logout()
  report.close()
  await router.push({ name: 'login' })
}

/** 只有管理員能進設定頁 */
function toSettings(tab: string) {
  if (auth.isAdmin) void router.push({ name: 'settings', query: { tab } })
}

const inReport = computed(() => route.name === 'report' && !!report.spec)

const nav = computed(() => [
  { name: 'home', icon: 'home', label: tr('首頁') },
  { name: 'report', icon: 'report', label: tr('報表') },
  { name: 'mydata', icon: 'folder', label: tr('個人資料') },
  { name: 'data', icon: 'tool', label: tr('工具') },
  { name: 'model', icon: 'model', label: tr('治理') },
  // 轉移報表（Tableau → FusionBI）：目前只開放系統管理員
  ...(auth.isAdmin ? [{ name: 'migrations', icon: 'migrate', label: tr('轉移報表') }] : []),
  // 平台總覽：整個平台的使用狀況（只有系統管理員）
  ...(auth.isAdmin ? [{ name: 'platform', icon: 'pulse', label: tr('平台總覽') }] : []),
])

// 「平台總覽」其實是一份報表：打開它時亮的是「平台總覽」，不是「報表」
const onPlatform = computed(() => route.name === 'platform' || (route.name === 'report' && route.params.id === PLATFORM_REPORT_ID))
const isOn = (name: string) => (name === 'platform' ? onPlatform.value : name === 'report' ? route.name === 'report' && !onPlatform.value : route.name === name)

function go(name: string) {
  if (name === 'report') {
    const id = report.spec && !report.isNew && report.spec.id !== PLATFORM_REPORT_ID ? report.spec.id : app.reports[0]?.id
    void router.push(id ? { name: 'report', params: { id } } : { name: 'report', params: { id: 'new' } })
  } else {
    void router.push({ name })
  }
}
</script>

<template>
  <div v-if="auth.ssoRedirecting" class="sso-wait">
    <span class="spinner" />
    <span>{{ tr('正在登入…') }}</span>
  </div>
  <router-view v-else-if="route.meta.bare" />
  <div v-else class="shell">
    <header class="titlebar">
      <div class="brand" @click="router.push('/')">
        <BrandLogo :size="18" />
        <span>{{ brand.name }}</span>
      </div>
      <div class="doc">
        <template v-if="inReport">
          <input v-model="report.spec!.title" class="title-input" :disabled="report.mode === 'read'" :title="tr('報表名稱')" />
          <span v-if="report.dirty" class="dirty">{{ report.isNew ? tr('草稿 · 尚未儲存') : tr('已修改') }}</span>
        </template>
        <span v-else class="crumb">{{ route.meta.title }}</span>
      </div>
      <div class="status">
        <!-- AI 模型名稱不必一直顯示；只有還沒設定時提醒系統管理員（模型在「設定 → AI 模型」看得到） -->
        <span v-if="auth.isAdmin && app.status && !app.status.llm.configured" class="chip warn" :title="tr('尚未設定 AI 模型')" @click="toSettings('ai')">
          <Icon name="sparkle" :size="12" /> {{ tr('未設定 AI') }}
        </span>
        <span class="chip" :class="{ static: !auth.isAdmin }" :title="auth.isAdmin ? tr('管理資料來源') : tr('資料來源由系統管理員設定')" @click="toSettings('sources')">
          <Icon name="plug" :size="12" /> {{ tr('{0} 個資料來源', app.status?.sources.filter(s => s.enabled).length ?? 0) }}
        </span>
        <LanguageSwitch dark />
        <div v-if="auth.user" ref="userBox" class="user">
          <button class="user-btn" @click="menuOpen = !menuOpen">
            <span class="avatar">{{ (auth.user.displayName || auth.user.username).slice(0, 1).toUpperCase() }}</span>
            <span class="uname">{{ auth.user.displayName || auth.user.username }}</span>
            <span class="role" :class="auth.user.role">{{ auth.isAdmin ? tr('管理員') : auth.user.role === 'toolAdmin' ? tr('工具管理員') : auth.user.role === 'reportAdmin' ? tr('報表管理員') : tr('員工') }}</span>
          </button>
          <div v-if="menuOpen" class="menu">
            <div class="menu-head">
              <b>{{ auth.user.displayName || auth.user.username }}</b>
              <span class="muted small">{{ auth.user.username }} · {{ auth.isAdmin ? tr('系統管理員') : auth.user.role === 'toolAdmin' ? tr('工具管理員') : auth.user.role === 'reportAdmin' ? tr('報表管理員') : tr('一般員工') }}</span>
            </div>
            <button v-if="auth.isAdmin" @click="menuOpen = false; toSettings('users')"><Icon name="settings" :size="14" /> {{ tr('管理使用者') }}</button>
            <!-- 只有有本機密碼的帳號才需要改密碼；只用單一登入的，密碼在 Microsoft / 公司的帳號系統 -->
            <button v-if="auth.user.hasPassword !== false" @click="menuOpen = false; showPassword = true"><Icon name="key" :size="14" /> {{ tr('修改密碼') }}</button>
            <div v-else class="menu-note">{{ auth.user.externalProvider === 'entra' ? tr('使用 Microsoft 帳號登入，密碼請在 Microsoft 帳戶管理') : tr('使用公司帳號登入，密碼請在公司的帳號系統管理') }}</div>
            <div class="menu-scale">
              <span class="small muted">{{ tr('介面大小') }}</span>
              <div class="seg" role="radiogroup" :aria-label="tr('介面大小')">
                <button v-for="s in UI_SCALES" :key="s.id" role="radio" :aria-checked="uiScale === s.id" :class="{ on: uiScale === s.id }" @click="setUiScale(s.id)">{{ tr(s.label) }}</button>
              </div>
            </div>
            <button @click="logout"><Icon name="left" :size="14" /> {{ tr('登出') }}</button>
          </div>
        </div>
      </div>
    </header>

    <div v-if="app.backendDown" class="down">
      {{ tr('無法連線到後端 API（http://localhost:5080）。資料來源、報表都需要後端才能使用。 請確認終端機中') }} <code>dotnet run</code> {{ tr('沒有錯誤（需要 .NET 10 SDK：') }}<code>dotnet --list-sdks</code>{{ tr('），然後重新整理此頁。') }}
    </div>
    <div class="body">
      <nav class="rail">
        <button v-for="n in nav" :key="n.name" :class="{ on: isOn(n.name) }" :title="n.label" @click="go(n.name)">
          <Icon :name="n.icon" :size="20" /><span>{{ n.label }}</span>
        </button>
        <div class="grow" />
        <button v-if="auth.canManageAccess" :class="{ on: route.name === 'access' }" :title="tr('角色與權限：定義每個角色能用哪些工具')" @click="go('access')">
          <Icon name="shield" :size="20" /><span>{{ tr('工具權限') }}</span>
        </button>
        <button v-if="auth.isAdmin" :class="{ on: route.name === 'settings' }" :title="tr('設定（管理員）')" @click="go('settings')">
          <Icon name="settings" :size="20" /><span>{{ tr('設定') }}</span>
        </button>
      </nav>
      <router-view />
    </div>

  </div>
  <ChangePasswordDialog v-if="auth.user?.mustChangePassword && !route.meta.bare" forced />
  <ChangePasswordDialog v-else-if="showPassword" @close="showPassword = false" />
  <div class="toasts">
    <div v-for="t in app.toasts" :key="t.id" class="toast" :class="t.kind">
      <template v-if="t.explained">
        <div class="t-title">{{ t.prefix ? t.prefix + '：' : '' }}{{ t.explained.title }}</div>
        <div class="t-sub">{{ tr('怎麼修：') }}</div>
        <ol class="t-fix"><li v-for="(f, i) in t.explained.fix" :key="i">{{ f }}</li></ol>
        <div class="t-foot">
          <button v-if="t.explained.action && (auth.isAdmin || t.explained.action.to.name !== 'settings')" class="t-btn" @click="router.push(t.explained.action.to); app.dismiss(t.id)">{{ t.explained.action.label }}</button>
          <span v-else-if="t.explained.action" class="t-sub">{{ tr('這需要系統管理員處理，請把這則訊息轉給管理員。') }}</span>
          <details v-if="t.explained.raw && t.explained.raw !== t.explained.title"><summary>{{ tr('詳細訊息') }}</summary><pre>{{ t.explained.raw }}</pre></details>
        </div>
      </template>
      <template v-else>{{ t.text }}</template>
      <button class="t-close" :title="tr('關閉')" @click="app.dismiss(t.id)">×</button>
    </div>
  </div>
</template>

<style scoped>
/* 轉到公司內部登入時的等待畫面 */
.sso-wait { position: fixed; inset: 0; display: flex; align-items: center; justify-content: center; gap: 10px; background: #F3F2F1; color: var(--fg-2); font-size: 14px; }
.shell { height: calc(100 * var(--vh, 1vh)); display: flex; flex-direction: column; }
.titlebar { height: 40px; background: #252423; color: #fff; display: flex; align-items: center; gap: 16px; padding: 0 12px; flex-shrink: 0; }
.brand { display: flex; align-items: center; gap: 8px; font-weight: 600; font-size: 15px; cursor: pointer; width: 160px; }
.doc { flex: 1; display: flex; align-items: center; justify-content: center; gap: 10px; min-width: 0; }
.title-input { background: transparent; border: 1px solid transparent; color: #fff; font-size: 13px; text-align: center; width: min(420px, 100%); padding: 3px 8px; }
.title-input:hover:not(:disabled), .title-input:focus { border-color: #605E5C; background: #3B3A39; outline: none; }
.dirty { font-size: 12px; color: #F2C811; white-space: nowrap; }
.crumb { font-size: 13px; color: #C8C6C4; }
.status { display: flex; gap: 8px; }
.chip { display: flex; align-items: center; gap: 5px; font-size: 12px; padding: 3px 10px; border-radius: 12px; background: #3B3A39; cursor: pointer; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
.chip.ok :deep(svg) { color: #92C353; }
.chip.static { cursor: default; }
.user { position: relative; }
.user-btn { display: flex; align-items: center; gap: 6px; background: none; border: none; color: #fff; font: inherit; font-size: 12px; cursor: pointer; padding: 2px 4px; }
.avatar { width: 22px; height: 22px; border-radius: 50%; background: #F2C811; color: #252423; display: flex; align-items: center; justify-content: center; font-weight: 700; font-size: 12px; }
.role { font-size: 11px; padding: 1px 6px; border-radius: 8px; background: #3B3A39; color: #C8C6C4; }
.role.admin { background: #F2C811; color: #252423; }
.role.toolAdmin { background: #C9B8EC; color: #252423; }
.role.reportAdmin { background: #A9D8C5; color: #252423; }
.menu { position: absolute; right: 0; top: 30px; z-index: 100; width: 260px; background: #fff; color: var(--fg-1); border: 1px solid var(--line); box-shadow: 0 8px 24px rgba(0, 0, 0, 0.2); padding: 4px 0; }
.menu-head { padding: 8px 12px; border-bottom: 1px solid #F3F2F1; display: flex; flex-direction: column; gap: 2px; }
.menu button { width: 100%; display: flex; align-items: center; gap: 8px; padding: 8px 12px; border: none; background: none; font: inherit; font-size: 13px; cursor: pointer; text-align: left; }
.menu button:hover { background: #F3F2F1; }
.menu-scale { padding: 8px 12px; border-top: 1px solid #F3F2F1; border-bottom: 1px solid #F3F2F1; display: flex; flex-direction: column; gap: 6px; }
.seg { display: flex; border: 1px solid var(--line); border-radius: 4px; overflow: hidden; }
.menu .seg button { flex: 1; justify-content: center; padding: 5px 0; font-size: 12px; border-right: 1px solid var(--line); }
.menu .seg button:last-child { border-right: none; }
.menu .seg button.on { background: #252423; color: #fff; font-weight: 600; }
.menu-note { padding: 8px 12px; font-size: 12px; color: var(--fg-3); line-height: 1.5; }
.chip.warn :deep(svg) { color: #F2C811; }
.down { background: #FDE7E9; color: #A4262C; padding: 8px 16px; font-size: 13px; border-bottom: 1px solid #F1BBBC; }
.body { flex: 1; display: flex; min-height: 0; }
.rail { width: 64px; background: #fff; border-right: 1px solid var(--line); display: flex; flex-direction: column; align-items: stretch; padding: 6px 0; flex-shrink: 0; }
.rail button { border: none; background: none; display: flex; flex-direction: column; align-items: center; gap: 3px; padding: 8px 0; font-size: 11px; color: var(--fg-2); cursor: pointer; position: relative; }
.rail button:hover { background: #F3F2F1; color: var(--fg-1); }
.rail button.on { color: var(--fg-1); font-weight: 600; }
/* 窄螢幕：上方只留必要的東西（狀態晶片在設定頁也看得到） */
@media (max-width: 760px) {
  .status .chip { display: none; }
  .brand { width: auto; }
}
@media (max-width: 600px) {
  .titlebar { gap: 10px; padding: 0 8px; }
  .brand span { max-width: 96px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .crumb { display: none; }
  .uname, .role { display: none; }
  .rail { width: 56px; }
  .rail button { font-size: 11px; }
}
.rail button.on::before { content: ''; position: absolute; left: 0; top: 8px; bottom: 8px; width: 3px; background: var(--brand); }
.grow { flex: 1; }
.toasts { position: fixed; bottom: 48px; left: 50%; transform: translateX(-50%); display: flex; flex-direction: column; gap: 8px; z-index: 200; }
.toast { position: relative; background: #252423; color: #fff; padding: 10px 34px 10px 16px; font-size: 13px; box-shadow: 0 6px 20px rgba(0, 0, 0, 0.25); white-space: pre-wrap; max-width: 600px; line-height: 1.55; }
.t-title { font-weight: 600; white-space: normal; }
.t-sub { margin-top: 6px; font-size: 12px; color: #C8C6C4; }
.t-fix { margin: 2px 0 0; padding-left: 20px; font-size: 12px; white-space: normal; }
.t-foot { display: flex; gap: 10px; align-items: flex-start; margin-top: 6px; }
.t-btn { background: #fff; color: #252423; border: none; padding: 3px 10px; font-size: 12px; cursor: pointer; }
.t-foot summary { cursor: pointer; font-size: 12px; color: #C8C6C4; }
.t-foot pre { margin: 4px 0 0; font-size: 12px; max-height: 120px; overflow: auto; white-space: pre-wrap; color: #EDEBE9; }
.t-close { position: absolute; top: 4px; right: 6px; background: none; border: none; color: #C8C6C4; font-size: 18px; cursor: pointer; line-height: 1; }
.toast.success { border-left: 4px solid #92C353; }
.toast.error { border-left: 4px solid #E81123; }
.toast.info { border-left: 4px solid #118DFF; }
</style>
