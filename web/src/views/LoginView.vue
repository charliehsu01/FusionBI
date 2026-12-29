<script setup lang="ts">
import LanguageSwitch from '@/components/common/LanguageSwitch.vue'
import { tr } from '@/i18n'
import BrandLogo from '@/components/common/BrandLogo.vue'
import { brand } from '@/utils/brand'
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { errorMessage } from '@/api/client'
import { explain } from '@/utils/explain'
import { withBase } from '@/utils/base'
import { startSpaLogin } from '@/utils/entraSpa'

const auth = useAuthStore()
const route = useRoute()
const router = useRouter()

const username = ref('')
const displayName = ref('')
const password = ref('')
const confirm = ref('')
const busy = ref(false)
const error = ref<string>()

const setupMode = computed(() => auth.needsSetup)

// 單一登入失敗時，後端會帶著 entraError / ssoError 轉回登入頁
if (typeof route.query.entraError === 'string') error.value = route.query.entraError
if (typeof route.query.ssoError === 'string') error.value = route.query.ssoError

/** /login?local=1：系統管理員用帳號密碼登入（自動轉到單一登入時的後門） */
const showLocal = ref(route.query.local === '1')
const sso = computed(() => auth.entra.enabled || auth.companySso.enabled)
/** 系統管理員登入（/admin-login 或按了「系統管理員登入」）：只顯示帳號密碼，不顯示單一登入按鈕 */
const adminMode = computed(() => showLocal.value && sso.value && !setupMode.value)
/** 帳號密碼表單：第一次建立管理員、允許一般員工用帳號密碼、或管理員點了「系統管理員登入」 */
const passwordForm = computed(() => setupMode.value || !sso.value || auth.login.allowMemberPassword || showLocal.value)
const redirectTarget = () => (typeof route.query.redirect === 'string' && route.query.redirect.startsWith('/') ? route.query.redirect : '/')

function companyLogin() {
  error.value = undefined
  busy.value = true
  window.location.href = withBase(`api/auth/sso/login?returnUrl=${encodeURIComponent(redirectTarget())}`)
}
// 註：打開其他頁面時，路由會直接轉到公司內部登入（不經過這一頁）；這裡處理直接打開 /login 的情況

// 自動轉到單一登入：登入失敗、剛登出、或指定 local=1 時不轉（避免無限循環，也讓管理員進得來）
onMounted(async () => {
  await auth.ensureLoaded()
  const skip = setupMode.value || !!error.value || showLocal.value || auth.justLoggedOut || route.query.loggedOut === '1'
  auth.justLoggedOut = false
  if (skip || !auth.login.autoRedirect) return
  if (auth.companySso.enabled) companyLogin()
  else if (auth.entra.enabled) void entraLogin()
})

async function entraLogin() {
  const redirect = typeof route.query.redirect === 'string' && route.query.redirect.startsWith('/') ? route.query.redirect : '/'
  error.value = undefined
  if (auth.entra.mode === 'web') {
    window.location.href = withBase(`api/auth/entra/login?returnUrl=${encodeURIComponent(redirect)}`)
    return
  }
  try {
    busy.value = true
    await startSpaLogin(redirect) // SPA 模式：瀏覽器自己帶 PKCE 去 Microsoft 登入
  } catch (e) {
    busy.value = false
    error.value = errorMessage(e)
  }
}

async function submit() {
  error.value = undefined
  if (setupMode.value) {
    if (password.value.length < 8) { error.value = tr('密碼至少需要 8 個字元。'); return }
    if (password.value !== confirm.value) { error.value = tr('兩次輸入的密碼不一樣。'); return }
  }
  busy.value = true
  try {
    if (setupMode.value) await auth.setup(username.value, displayName.value, password.value)
    else await auth.signIn(username.value, password.value)
    const redirect = typeof route.query.redirect === 'string' && route.query.redirect.startsWith('/') ? route.query.redirect : '/'
    await router.replace(redirect)
  } catch (e) {
    const msg = errorMessage(e)
    // 連不上後端等技術錯誤換成白話；帳密錯誤直接顯示後端訊息
    error.value = /fetch|network|ECONNREFUSED|Load failed/i.test(msg) ? explain(msg).title + tr('：請在專案資料夾執行 bash restart.sh') : msg
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="login">
    <!-- 登入前也能切換語言（系統管理員登入頁一樣） -->
    <div class="lang-corner"><LanguageSwitch /></div>
    <form class="card" @submit.prevent="submit">
      <div class="brand">
        <BrandLogo :size="26" />
        <b>{{ brand.name }}</b>
      </div>

      <div v-if="auth.backendIssue" class="issue">
        <b>{{ auth.backendIssue === 'outdated' ? tr('後端還是舊版本（沒有登入功能）') : tr('連不上後端服務') }}</b>
        <ol>
          <li>{{ tr('在專案資料夾執行') }} <code>bash restart.sh</code></li>
          <li>{{ tr('確認終端機沒有') }} <code>error CS…</code> {{ tr('編譯錯誤，並出現') }} <code>Now listening on: http://localhost:5080</code></li>
          <li>{{ tr('按下方「重新檢查」') }}</li>
        </ol>
        <button type="button" class="btn sm" @click="auth.reload()">{{ tr('重新檢查') }}</button>
      </div>

      <template v-if="setupMode">
        <h1>{{ tr('建立系統管理員') }}</h1>
        <p class="muted">{{ tr('這是第一次使用。請建立管理員帳號：管理員負責設定 MCP 資料來源連線、AI 模型，以及新增員工帳號。') }}</p>
      </template>
      <template v-else>
        <template v-if="adminMode">
          <h1>{{ tr('系統管理員登入') }}</h1>
          <p class="muted">{{ tr('用系統管理員的帳號密碼登入。單一登入設定有問題時，也可以從這裡進來修改設定。') }}</p>
        </template>
        <template v-else>
          <h1>{{ tr('登入') }}</h1>
          <p v-if="!passwordForm" class="muted">{{ tr('請用公司提供的帳號登入。') }}</p>
          <p v-else-if="auth.openLogin && (!sso || auth.login.allowMemberPassword)" class="muted">
            {{ tr('輸入帳號和密碼就能登入。') }}<b>{{ tr('第一次使用') }}</b>{{ tr('的帳號會自動建立（之後請用同一組密碼）。 系統管理員請用管理員帳號登入。') }}
          </p>
          <p v-else class="muted">{{ tr('使用系統管理員給你的帳號登入。') }}</p>
        </template>
      </template>

      <template v-if="!setupMode && !adminMode && auth.entra.enabled">
        <button type="button" class="ms" :disabled="busy" @click="entraLogin">
          <span class="ms-logo" aria-hidden="true"><i /><i /><i /><i /></span>
          {{ auth.entra.buttonText || tr('使用 Microsoft 帳號登入') }}
        </button>
        <div v-if="passwordForm" class="or"><span>{{ tr('或使用帳號密碼') }}</span></div>
      </template>
      <template v-if="!setupMode && !adminMode && auth.companySso.enabled">
        <button type="button" class="ms" :disabled="busy" @click="companyLogin">
          <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true"><path d="M2 14.5V3l6-1.5v13M8 5.5h6v9M4 5h2M4 7.5h2M4 10h2M10 8h2M10 10.5h2M1 14.5h14" fill="none" stroke="currentColor" stroke-width="1.2" /></svg>
          {{ auth.companySso.buttonText || tr('使用公司帳號登入') }}
        </button>
        <div v-if="passwordForm" class="or"><span>{{ tr('或使用帳號密碼') }}</span></div>
      </template>

      <div v-if="!setupMode && auth.demoAccount && passwordForm" class="demo">
        <div class="demo-head"><span class="tag">DEMO</span> {{ tr('系統管理員帳號') }}</div>
        <div class="cred">
          <span>{{ tr('帳號') }} <code>{{ auth.demoAccount.username }}</code></span>
          <span>{{ tr('密碼') }} <code>{{ auth.demoAccount.password }}</code></span>
          <button type="button" class="btn sm" @click="username = auth.demoAccount!.username; password = auth.demoAccount!.password">{{ tr('帶入') }}</button>
        </div>
      </div>

      <template v-if="passwordForm">
      <label class="field"><span>{{ tr('帳號') }}</span>
        <input v-model="username" autocomplete="username" :autofocus="!sso || showLocal" required :placeholder="tr('例如 admin 或 amy.chen')" />
      </label>
      <label v-if="setupMode" class="field"><span>{{ tr('顯示名稱（選填）') }}</span>
        <input v-model="displayName" :placeholder="tr('例如 系統管理員')" />
      </label>
      <label class="field"><span>{{ tr('密碼') }}</span>
        <input v-model="password" type="password" :autocomplete="setupMode ? 'new-password' : 'current-password'" required />
      </label>
      <label v-if="setupMode" class="field"><span>{{ tr('再輸入一次密碼') }}</span>
        <input v-model="confirm" type="password" autocomplete="new-password" required />
      </label>
      <div v-if="setupMode" class="muted small">{{ tr('密碼至少 8 個字元。') }}</div>

      </template>

      <div v-if="error" class="error">{{ error }}</div>

      <template v-if="passwordForm">
        <button class="btn primary" type="submit" :disabled="busy || !username || !password">
          <span v-if="busy" class="spinner sm light" /> {{ setupMode ? tr('建立管理員並登入') : tr('登入') }}
        </button>
        <p v-if="!setupMode" class="muted small foot">
          {{ tr('{0}忘記密碼？請聯絡系統管理員重設。', auth.openLogin && (!sso || auth.login.allowMemberPassword) ? tr('帳號：英文、數字或 . _ @ -，密碼至少 8 個字元。') : '') }}
        </p>
      </template>
      <button v-else type="button" class="link small foot" @click="showLocal = true">{{ tr('系統管理員登入') }}</button>
      <button v-if="adminMode" type="button" class="link small foot" @click="showLocal = false">{{ tr('← 回到{0}登入', auth.companySso.enabled ? tr('公司帳號') : tr('Microsoft 帳號')) }}</button>
    </form>
  </div>
</template>

<style scoped>
.login { min-height: calc(100 * var(--vh, 1vh)); display: flex; align-items: center; justify-content: center; background: #F3F2F1; position: relative; }
.lang-corner { position: absolute; top: 14px; right: 18px; color: var(--fg-2); }
.card { width: 380px; background: #fff; border: 1px solid var(--line); border-top: 3px solid #F2C811; padding: 28px 30px; display: flex; flex-direction: column; gap: 10px; box-shadow: 0 8px 30px rgba(0, 0, 0, 0.08); }
.brand { display: flex; align-items: center; gap: 8px; font-size: 18px; }
h1 { margin: 10px 0 0; font-size: 20px; font-weight: 600; }
p { margin: 0 0 6px; font-size: 13px; line-height: 1.6; }
.field input { width: 100%; box-sizing: border-box; }
.ms { display: flex; align-items: center; justify-content: center; gap: 10px; height: 38px; border: 1px solid #8C8C8C; background: #fff; color: #5E5E5E; font: inherit; font-size: 14px; font-weight: 600; cursor: pointer; }
.ms:hover { background: #F3F2F1; }
.ms-logo { display: grid; grid-template-columns: 9px 9px; gap: 2px; }
.ms-logo i { width: 9px; height: 9px; display: block; }
.ms-logo i:nth-child(1) { background: #F25022; }
.ms-logo i:nth-child(2) { background: #7FBA00; }
.ms-logo i:nth-child(3) { background: #00A4EF; }
.ms-logo i:nth-child(4) { background: #FFB900; }
.or { display: flex; align-items: center; gap: 8px; color: var(--fg-3); font-size: 12px; margin: 2px 0; }
.or::before, .or::after { content: ''; flex: 1; height: 1px; background: var(--line); }
.demo { border: 1px dashed #C8A600; background: #FFFBEA; padding: 8px 12px; font-size: 13px; }
.demo-head { display: flex; align-items: center; gap: 6px; font-weight: 600; margin-bottom: 4px; }
.tag { font-size: 11px; background: #F2C811; color: #252423; padding: 1px 6px; border-radius: 3px; letter-spacing: 0.5px; }
.cred { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
.cred code { background: #fff; border: 1px solid #EDEBE9; padding: 1px 6px; font-size: 12px; }
.cred .btn { margin: 0 0 0 auto; height: auto; }
.issue { background: #FFF4CE; color: #5C4A00; padding: 10px 12px; font-size: 13px; line-height: 1.6; }
.issue ol { margin: 4px 0 8px; padding-left: 18px; }
.issue code { background: rgba(0, 0, 0, 0.06); padding: 0 4px; }
.error { background: #FDE7E9; color: #A4262C; padding: 8px 10px; font-size: 13px; }
.btn { justify-content: center; margin-top: 6px; height: 34px; }
.foot { text-align: center; margin-top: 4px; }
.link { border: none; background: none; color: var(--fg-3); cursor: pointer; padding: 0; align-self: center; }
.link:hover { color: var(--accent); text-decoration: underline; }
</style>
