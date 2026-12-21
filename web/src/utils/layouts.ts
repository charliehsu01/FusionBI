import { ref } from 'vue'
import { api } from '@/api/client'
import type { ReportLayout } from '@/api/types'

/** 版面風格清單（只讀一次） */
const layouts = ref<ReportLayout[]>()
let loading: Promise<void> | undefined

export function useLayouts() {
  if (!layouts.value && !loading) {
    loading = api.layouts().then(l => { layouts.value = l }).finally(() => { loading = undefined })
  }
  return layouts
}

export const findLayout = (id?: string | null) => (id ? layouts.value?.find(l => l.id === id) : undefined)
