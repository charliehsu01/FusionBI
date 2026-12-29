import { tr } from '@/i18n'
import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { api, ApiError, errorMessage } from '@/api/client'
import type { Catalog, ReportSummary, SampleReportInfo, SystemStatus } from '@/api/types'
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
      notify('error', tr('無法連線到後端：') + errorMessage(e))
    }
  }

  let catalogPoll: ReturnType<typeof setTimeout> | undefined
  let catalogPolls = 0

  /** 有來源還在背景讀取時，每隔幾秒安靜地再取一次（不顯示整體 loading），最多約 5 分鐘 */
  function scheduleCatalogPoll() {
    clearTimeout(catalogPoll)
    if (!catalog.value?.sources.some(s => s.loading) || catalogPolls >= 75) return
    catalogPolls++
    catalogPoll = setTimeout(async () => {
      try {
        catalog.value = await api.catalog(false)
      } catch {
        // 下一輪再試
      }
      scheduleCatalogPoll()
    }, 4000)
  }

  async function loadCatalog(refresh = false) {
    if (catalogLoading.value) return
    catalogLoading.value = true
    catalogError.value = undefined
    catalogPolls = 0
    try {
      catalog.value = await api.catalog(refresh)
      scheduleCatalogPoll()
    } catch (e) {
      catalogError.value = errorMessage(e)
    } finally {
      catalogLoading.value = false
    }
  }

  /** 內建的示範報表（不能修改，只能複製一份再改） */
  const samples = ref<SampleReportInfo[]>([])
  const sampleIds = computed(() => new Set(samples.value.map(s => s.id)))
  const isSample = (id?: string | null) => !!id && sampleIds.value.has(id)
  async function loadSamples() {
    try { samples.value = await api.sampleReports() } catch { /* 沒有示範報表也沒關係 */ }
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
    // 「還需要填參數」這類提醒不算錯誤：改用一般提示的樣式，也不加「…失敗」前綴
    if (explained?.tone === 'info') return pushToast(id, 'info', text, explained, undefined, Math.max(ms, 10000))
    // 錯誤訊息停留久一點（至少 15 秒），也可以手動關閉
    pushToast(id, kind, text, explained, prefix, kind === 'error' ? Math.max(ms, 15000) : ms)
  }

  function pushToast(id: number, kind: Toast['kind'], text: string, explained: Explained | undefined, prefix: string | undefined, ms: number) {
    toasts.value = [...toasts.value.slice(-3), { id, kind, text, explained, prefix }]
    setTimeout(() => dismiss(id), ms)
  }

  function dismiss(id: number) {
    toasts.value = toasts.value.filter(t => t.id !== id)
  }

  function sourceName(id: string) {
    return status.value?.sources.find(s => s.id === id)?.name ?? id
  }

  return { status, backendDown, catalog, catalogLoading, catalogError, reports, samples, sampleIds, isSample, loadSamples, toasts, loadStatus, loadCatalog, loadReports, notify, dismiss, sourceName }
})
