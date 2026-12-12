import { defineStore } from 'pinia'
import { ref } from 'vue'
import { api, ApiError, errorMessage } from '@/api/client'
import type { Catalog, ReportSummary, SystemStatus } from '@/api/types'
import { explain, type Explained } from '@/utils/explain'

export interface Toast {
  id: number
  kind: 'info' | 'success' | 'error'
  text: string
  /** 錯誤的白話說明與修正步驟 */
  explained?: Explained
  /** 例如「儲存失敗」 */
  prefix?: string
}

/** 全域狀態：系統狀態、資料目錄、報表清單、通知。 */
export const useAppStore = defineStore('app', () => {
  const status = ref<SystemStatus>()
  const backendDown = ref(false)
  const catalog = ref<Catalog>()
  const catalogLoading = ref(false)
  const catalogError = ref<string>()
  const reports = ref<ReportSummary[]>([])
  const toasts = ref<Toast[]>([])
  let toastId = 0

  async function loadStatus() {
    try {
      status.value = await api.status()
      backendDown.value = false
    } catch (e) {
      // 401 / 403（未登入、還沒改預設密碼）不是後端掛掉，交給登入流程處理
      if (e instanceof ApiError && (e.status === 401 || e.status === 403)) return
      backendDown.value = true
      notify('error', '無法連線到後端：' + errorMessage(e))
    }
  }

  async function loadCatalog(refresh = false) {
    if (catalogLoading.value) return
    catalogLoading.value = true
    catalogError.value = undefined
    try {
      catalog.value = await api.catalog(refresh)
    } catch (e) {
      catalogError.value = errorMessage(e)
    } finally {
      catalogLoading.value = false
    }
  }

  async function loadReports() {
    try {
      reports.value = await api.reports()
    } catch (e) {
      if (e instanceof ApiError && (e.status === 401 || e.status === 403)) return
      throw e
    }
  }

  function notify(kind: Toast['kind'], text: string, ms = 4000, custom?: Omit<Explained, 'raw'>) {
    const id = ++toastId
    const prefix = kind === 'error' ? text.match(/^([^：:\n]{0,12}失敗)[：:]/)?.[1] : undefined
    const explained = custom ? { ...custom, raw: '' } : kind === 'error' ? explain(prefix ? text.slice(prefix.length + 1).trim() : text) : undefined
    // 錯誤訊息停留久一點（至少 15 秒），也可以手動關閉
    toasts.value = [...toasts.value.slice(-3), { id, kind, text, explained, prefix }]
    setTimeout(() => dismiss(id), kind === 'error' ? Math.max(ms, 15000) : ms)
  }

  function dismiss(id: number) {
    toasts.value = toasts.value.filter(t => t.id !== id)
  }

  function sourceName(id: string) {
    return status.value?.sources.find(s => s.id === id)?.name ?? id
  }

  return { status, backendDown, catalog, catalogLoading, catalogError, reports, toasts, loadStatus, loadCatalog, loadReports, notify, dismiss, sourceName }
})
