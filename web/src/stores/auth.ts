import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { UserInfo } from '@/api/types'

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
  const loaded = ref(false)
  /** 後端問題：down = 連不上；outdated = 舊版後端（沒有登入 API） */
  const backendIssue = ref<'down' | 'outdated'>()
  let loading: Promise<void> | undefined

  const isAdmin = computed(() => user.value?.role === 'admin')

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

  async function login(username: string, password: string) {
    user.value = await api.login(username, password)
    needsSetup.value = false
  }

  async function setup(username: string, displayName: string, password: string) {
    user.value = await api.setup(username, displayName, password)
    needsSetup.value = false
  }

  async function logout() {
    await api.logout().catch(() => undefined)
    user.value = null
    loaded.value = false // 回到登入頁時重新讀取（開放登入 / Demo 帳號可能已被管理員調整）
  }

  /** 後端回 401（登入過期、帳號被停用） */
  function expire() {
    user.value = null
  }

  return { user, needsSetup, openLogin, demoAccount, entra, loaded, backendIssue, isAdmin, ensureLoaded, reload, login, setup, logout, expire }
})
