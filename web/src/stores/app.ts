import { defineStore } from 'pinia'
import { ref } from 'vue'
import { api, errorMessage } from '@/api/client'
import type { Catalog, ReportSummary, SystemStatus } from '@/api/types'

export interface Toast {
  id: number
  kind: 'info' | 'success' | 'error'
  text: string
}

/** 全域狀態：系統狀態、資料目錄、報表清單、通知。 */
export const useAppStore = defineStore('app', () => {
  const status = ref<SystemStatus>()
  const catalog = ref<Catalog>()
  const catalogLoading = ref(false)
  const catalogError = ref<string>()
  const reports = ref<ReportSummary[]>([])
  const toasts = ref<Toast[]>([])
  let toastId = 0

  async function loadStatus() {
    try {
      status.value = await api.status()
    } catch (e) {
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
    reports.value = await api.reports()
  }

  function notify(kind: Toast['kind'], text: string, ms = 4000) {
    const id = ++toastId
    toasts.value.push({ id, kind, text })
    setTimeout(() => (toasts.value = toasts.value.filter(t => t.id !== id)), ms)
  }

  function sourceName(id: string) {
    return status.value?.sources.find(s => s.id === id)?.name ?? id
  }

  return { status, catalog, catalogLoading, catalogError, reports, toasts, loadStatus, loadCatalog, loadReports, notify, sourceName }
})
