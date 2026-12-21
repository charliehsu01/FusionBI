import type { WidgetSpec } from '@/api/types'

/**
 * 版面整理（和後端 LayoutTidy 一樣的規則）：
 * 模擬 CSS grid 的自動排列，有空洞才整理——依序分列、每列排滿 12 欄、同列等高。不改順序。
 */
export const COLUMNS = 12

type Box = { width: number; height: number }

/** 照畫面的排法放好後，佔用範圍內的空格數（0 = 整齊） */
export function holes(items: Box[]): number {
  return place(items).holes
}

/** 照畫面的排法放好後共佔幾列 */
export function gridRows(items: Box[]): number {
  return place(items).rows
}

function place(items: Box[]): { rows: number; holes: number } {
  const used: boolean[][] = []
  const free = (r: number, c: number, w: number, h: number) => {
    for (let y = r; y < r + h; y++) {
      if (y >= used.length) return true
      for (let x = c; x < c + w; x++) if (used[y]![x]) return false
    }
    return true
  }
  let row = 0
  let col = 0
  for (const it of items) {
    const w = clamp(it.width, 1, COLUMNS)
    const h = clamp(it.height, 1, 12)
    for (;;) {
      if (col + w > COLUMNS) { row++; col = 0; continue }
      if (free(row, col, w, h)) break
      col++
    }
    while (used.length < row + h) used.push(new Array<boolean>(COLUMNS).fill(false))
    for (let y = row; y < row + h; y++) for (let x = col; x < col + w; x++) used[y]![x] = true
    col += w
  }
  return { rows: used.length, holes: used.reduce((n, r) => n + r.filter(x => !x).length, 0) }
}

/** 整理一頁的視覺效果（直接修改寬高）；回傳是否有變動 */
export function tidy(widgets: WidgetSpec[]): boolean {
  const before = widgets.map(w => `${w.width}x${w.height}`).join()
  for (const w of widgets) { w.width = clamp(w.width, 1, COLUMNS); w.height = clamp(w.height, 1, 12) }
  if (holes(widgets) === 0) return before !== widgets.map(w => `${w.width}x${w.height}`).join()
  const rows: WidgetSpec[][] = []
  let cur: WidgetSpec[] = []
  let sum = 0
  for (const w of widgets) {
    if (sum + w.width > COLUMNS && cur.length) { rows.push(cur); cur = []; sum = 0 }
    cur.push(w)
    sum += w.width
  }
  if (cur.length) rows.push(cur)
  for (const r of rows) {
    const total = r.reduce((n, w) => n + w.width, 0)
    if (total < COLUMNS) {
      let acc = 0
      r.forEach((w, i) => {
        w.width = i === r.length - 1 ? COLUMNS - acc : Math.max(1, Math.round(w.width * COLUMNS / total))
        acc += w.width
      })
      while (r[r.length - 1]!.width < 1) {
        const widest = r.slice(0, -1).reduce((a, b) => (b.width > a.width ? b : a))
        widest.width--
        r[r.length - 1]!.width++
      }
    }
    const h = Math.max(...r.map(w => w.height))
    for (const w of r) w.height = h
  }
  return before !== widgets.map(w => `${w.width}x${w.height}`).join()
}

const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, Math.round(v || lo)))
