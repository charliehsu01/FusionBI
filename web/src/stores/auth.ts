import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { api } from '@/api/client'
import type { UserInfo } from '@/api/types'

/** 登入狀態。管理員才能管理資料來源連線、AI 模型與使用者。 */
export const useAuthStore = defineStore('auth', () => {
  const user = ref<UserInfo | null>(null)
  const needsSetup = ref(false)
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
  }

  /** 後端回 401（登入過期、帳號被停用） */
  function expire() {
    user.value = null
  }

  return { user, needsSetup, loaded, backendIssue, isAdmin, ensureLoaded, reload, login, setup, logout, expire }
})
