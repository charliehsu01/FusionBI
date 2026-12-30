import { defineStore } from 'pinia'
import { applyBrand } from '@/utils/brand'
import { applySnapshotMark } from '@/utils/watermark'
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { LoginMethod, UserInfo } from '@/api/types'
import { withBase } from '@/utils/base'

/** 登入狀態。管理員才能管理資料來源連線、AI 模型與使用者。 */
export const useAuthStore = defineStore('auth', () => {
  const user = ref<UserInfo | null>(null)
  const needsSetup = ref(false)
  /** 開放登入：新帳號第一次登入自動建立 */
  const openLogin = ref(false)
  /** Demo 模式：登入頁顯示的預設管理員帳號（預設密碼改過就不會有） */
  const demoAccount = ref<{ username: string; password: string } | null>(null)
  /** Entra ID 單一登入（啟用時登入頁顯示「使用 Microsoft 帳號登入」） */
  const entra = ref<{ enabled: boolean; buttonText: string; mode?: 'spa' | 'web' }>({ enabled: false, buttonText: '' })
  /** 公司內部登入（啟用時登入頁顯示「使用公司帳號登入」） */
  const companySso = ref<{ enabled: boolean; buttonText: string }>({ enabled: false, buttonText: '' })
  /** 登入方式：一般員工能不能用帳號密碼、要不要自動轉到單一登入 */
  const login = ref<{ method: LoginMethod; allowMemberPassword: boolean; autoRedirect: boolean }>({ method: 'local', allowMemberPassword: true, autoRedirect: false })
  /** 剛按了登出：登入頁不要自動轉到單一登入（否則又會直接登入） */
  const justLoggedOut = ref(false)
  /** 正在轉到公司內部登入（畫面只顯示「正在登入…」，不閃過登入頁） */
  const ssoRedirecting = ref(false)

  /** 打開網頁時要不要直接轉到公司內部登入：管理員開了「直接轉到單一登入」、剛登出時不轉 */
  const autoCompanySso = computed(() => login.value.autoRedirect && companySso.value.enabled && !needsSetup.value && !justLoggedOut.value)

  /** 轉到公司內部登入（cookie 還在就直接登入），登入後回到 returnUrl */
  function startCompanySso(returnUrl = '/') {
    ssoRedirecting.value = true
    window.location.href = withBase(`api/auth/sso/login?returnUrl=${encodeURIComponent(returnUrl.startsWith('/') ? returnUrl : '/')}`)
  }
  const loaded = ref(false)
  /** 後端問題：down = 連不上；outdated = 舊版後端（沒有登入 API） */
  const backendIssue = ref<'down' | 'outdated'>()
  let loading: Promise<void> | undefined

  const isAdmin = computed(() => user.value?.role === 'admin')
  /** 可以管理角色與工具權限：系統管理員或工具管理員 */
  const canManageAccess = computed(() => user.value?.role === 'admin' || user.value?.role === 'toolAdmin')

  /** 只在第一次呼叫時向後端確認；之後直接用快取 */
  /** 重新向後端確認（登入頁的「重新檢查」按鈕） */
  function reload() {
    loaded.value = false
    return ensureLoaded()
  }

  function ensureLoaded(): Promise<void> {
    if (loaded.value) return Promise.resolve()
    loading ??= api.me()
      .then(r => {
        // 舊版後端會把 /api/auth/me 當成前端頁面回傳 HTML，拿不到 needsSetup
        if (typeof r?.needsSetup !== 'boolean') { backendIssue.value = 'outdated'; user.value = null; return }
        backendIssue.value = undefined
        user.value = r.user ?? null
        needsSetup.value = r.needsSetup
        openLogin.value = !!r.openLogin
        demoAccount.value = r.demoAccount ?? null
        entra.value = r.entra ?? { enabled: false, buttonText: '' }
        companySso.value = r.companySso ?? { enabled: false, buttonText: '' }
        login.value = r.login ?? { method: 'local', allowMemberPassword: true, autoRedirect: false }
        applyBrand(r.branding)
        applySnapshotMark(r.snapshot)
      })
      .catch(() => {
        // 後端沒啟動：當作未登入，登入頁會顯示連線問題
        backendIssue.value = 'down'
        user.value = null
      })
      .finally(() => {
        loaded.value = true
        loading = undefined
      })
    return loading
  }

  async function signIn(username: string, password: string) {
    user.value = await api.login(username, password)
    needsSetup.value = false
  }

  async function setup(username: string, displayName: string, password: string) {
    user.value = await api.setup(username, displayName, password)
    needsSetup.value = false
  }

  async function logout() {
    const r = await api.logout().catch(() => undefined)
    user.value = null
    loaded.value = false // 回到登入頁時重新讀取（開放登入 / Demo 帳號可能已被管理員調整）
    justLoggedOut.value = true
    // 用公司帳號登入的人：一併登出公司登入中心
    if (r?.redirect) window.location.assign(r.redirect)
  }

  /** 後端回 401（登入過期、帳號被停用） */
  function expire() {
    user.value = null
  }

  return { user, needsSetup, openLogin, demoAccount, entra, companySso, login, justLoggedOut, ssoRedirecting, autoCompanySso, startCompanySso, loaded, backendIssue, isAdmin, canManageAccess, ensureLoaded, reload, signIn, setup, logout, expire }
})
