import { defineStore } from 'pinia'
import { reactive, watch } from 'vue'
import type { AgentStep, AskVisual, GenerationStep } from '@/api/types'

/** Copilot 的一則訊息 */
export interface CopilotMessage {
  role: 'user' | 'assistant'
  text: string
  visual?: AskVisual | null
  steps?: AgentStep[]
  meta?: string
  error?: boolean
  pinned?: boolean
  /** 提問時聚焦的內容（顯示在問題上方） */
  focus?: string
  /** 使用者附的圖片（縮圖顯示） */
  images?: string[]
  /** 收起來的完整內容（例如優化後的製作指示） */
  detail?: string
  /** 產生報表的任務清單（完成的打勾） */
  tasks?: GenerationStep[]
}

const STORAGE_KEY = 'fb.copilot.v1'
const MAX_MESSAGES = 60
const MAX_BYTES = 1_500_000

/** 從 sessionStorage 讀回（重新整理頁面後對話還在；關掉分頁就清掉） */
function load(): Record<string, CopilotMessage[]> {
  try {
    const raw = sessionStorage.getItem(STORAGE_KEY)
    const data = raw ? JSON.parse(raw) as Record<string, CopilotMessage[]> : {}
    // 重新整理時中斷的任務：還在跑的標成中斷
    for (const list of Object.values(data))
      for (const m of list)
        for (const t of m.tasks ?? []) if (t.state === 'running' || t.state === 'pending') t.state = 'skipped'
    return data
  } catch {
    return {}
  }
}

/**
 * Copilot 對話：每份報表各自一段，切換窗格、到別的頁面再回來都還在。
 * 只存在瀏覽器分頁裡（sessionStorage），不會送到伺服器。
 */
export const useCopilotStore = defineStore('copilot', () => {
  const sessions = reactive<Record<string, CopilotMessage[]>>(load())

  /** 這份報表的對話（沒有就建立） */
  function messages(reportId: string): CopilotMessage[] {
    if (!sessions[reportId]) sessions[reportId] = []
    return sessions[reportId]
  }

  /** 新報表第一次產生後換了 id：對話跟著搬過去 */
  function rekey(from: string, to: string) {
    if (from === to || !sessions[from]) return
    sessions[to] = [...(sessions[to] ?? []), ...sessions[from]]
    delete sessions[from]
  }

  function clear(reportId: string) {
    sessions[reportId] = []
  }

  let timer: number | undefined
  watch(sessions, () => {
    window.clearTimeout(timer)
    timer = window.setTimeout(() => {
      try {
        // 圖片（data URL）太大不存；每份報表只留最近的訊息
        const slim: Record<string, CopilotMessage[]> = {}
        for (const [id, list] of Object.entries(sessions))
          slim[id] = list.slice(-MAX_MESSAGES).map(m => (m.images?.length ? { ...m, images: undefined } : m))
        let json = JSON.stringify(slim)
        if (json.length > MAX_BYTES) {
          // 太大：拿掉問答結果裡的資料表，只留文字
          for (const list of Object.values(slim)) for (let i = 0; i < list.length; i++) if (list[i].visual) list[i] = { ...list[i], visual: undefined }
          json = JSON.stringify(slim)
        }
        if (json.length <= MAX_BYTES) sessionStorage.setItem(STORAGE_KEY, json)
      } catch { /* 無痕模式或空間不足：只留在記憶體 */ }
    }, 400)
  }, { deep: true })

  return { sessions, messages, rekey, clear }
})
