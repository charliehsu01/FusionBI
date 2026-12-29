import { ref } from 'vue'

/**
 * 依資料來源（連線）折疊清單：記住使用者收起了哪些來源（存在這個瀏覽器），
 * 工具頁、角色的工具權限、建立報表的選資料都用同一套。
 * 搜尋或篩選時一律展開，才不會把符合的結果藏起來。
 */
export function useCollapsed(storageKey: string) {
  const key = `fusionbi.collapsed.${storageKey}`
  const load = (): Set<string> => {
    try { return new Set(JSON.parse(localStorage.getItem(key) ?? '[]') as string[]) } catch { return new Set() }
  }
  const closed = ref<Set<string>>(load())
  const save = () => {
    try { localStorage.setItem(key, JSON.stringify([...closed.value])) } catch { /* 無痕模式：只留在記憶體 */ }
  }

  /** forceOpen：搜尋 / 篩選中，或這個來源裡有目前選取的項目 */
  const isOpen = (id: string, forceOpen = false) => forceOpen || !closed.value.has(id)
  function toggle(id: string) {
    const next = new Set(closed.value)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    closed.value = next
    save()
  }
  function setAll(ids: string[], open: boolean) {
    const next = new Set(closed.value)
    for (const id of ids) {
      if (open) next.delete(id)
      else next.add(id)
    }
    closed.value = next
    save()
  }
  const allClosed = (ids: string[]) => ids.length > 0 && ids.every(id => closed.value.has(id))
  return { isOpen, toggle, setAll, allClosed }
}
