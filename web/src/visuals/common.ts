// 內建組件的共用工具。這個資料夾的程式不依賴 Vue，也不 import echarts：
// 報表畫面直接使用，匯出「獨立 HTML」時也會打包成 vendor/fusion-visuals.js 內嵌使用，兩邊畫出來一模一樣。

export type Cell = string | number | boolean | null
export type DataRow = Record<string, Cell>

export interface ComponentWidget {
  type: string
  roles?: Record<string, string> | null
  options?: Record<string, unknown> | null
  format?: string | null
  height?: number
}

export interface ComponentResult {
  columns: { name: string; type: string }[]
  rows: DataRow[]
}

export interface ComponentColors {
  palette: string[]
  text: string
  label: string
  axis: string
  split: string
  accent: string
  card: string
}

export interface ComponentContext {
  widget: ComponentWidget
  result: ComponentResult
  colors: ComponentColors
  /** 數值格式化（short = 精簡，例如 1.2萬） */
  format: (v: Cell, short?: boolean) => string
  /** 交叉篩選中被選取的值：其他項目變淡 */
  highlight?: Cell
  /** 繪圖區高度（px），決定甘特圖一次顯示幾列 */
  height: number
  /** 繪圖區寬度（px），決定熱力圖格子裡放不放得下數字；不知道時省略 */
  width?: number
}

/** option = ECharts 設定；names = 圖上項目名稱 → 原始值（點選篩選時用原始型別） */
export type BuildResult =
  | { option: Record<string, unknown>; names: Map<string, Cell>; error?: undefined }
  | { error: string; option?: undefined; names?: undefined }

export const esc = (v: unknown) =>
  String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]!)

const HEX = /^#(?:[0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/i
export const isHex = (v: unknown): v is string => typeof v === 'string' && HEX.test(v)

/** 讀取組件設定：型別不符就用預設值 */
export function opt(w: ComponentWidget, name: string, fallback: string): string
export function opt(w: ComponentWidget, name: string, fallback: boolean): boolean
export function opt(w: ComponentWidget, name: string, fallback: string | boolean): string | boolean {
  const v = w.options?.[name]
  return typeof v === typeof fallback ? (v as string | boolean) : fallback
}
export function optColor(w: ComponentWidget, name: string): string | undefined {
  const v = w.options?.[name]
  return isHex(v) ? v : undefined
}
export function optNumber(w: ComponentWidget, name: string): number | undefined {
  const v = w.options?.[name]
  return typeof v === 'number' && Number.isFinite(v) ? v : undefined
}

export function rgb(hex: string): [number, number, number] {
  let h = hex.slice(1)
  if (h.length === 3 || h.length === 4) h = h.split('').map(c => c + c).join('')
  return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)]
}
export const rgbaOf = (hex: string, a: number) => { const [r, g, b] = rgb(hex); return `rgba(${r}, ${g}, ${b}, ${a})` }

/** 依多個色票做線性內插（t = 0–1） */
export function mix(stops: string[], t: number): [number, number, number] {
  const x = Math.min(1, Math.max(0, t)) * (stops.length - 1)
  const i = Math.min(stops.length - 2, Math.floor(x))
  const a = rgb(stops[i]), b = rgb(stops[i + 1]), f = x - i
  return [0, 1, 2].map(k => Math.round(a[k] + (b[k] - a[k]) * f)) as [number, number, number]
}

/** 深色背景用白字、淺色背景用深字 */
export const readableOn = ([r, g, b]: [number, number, number]) =>
  (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.6 ? '#252423' : '#FFFFFF'

/** 依名稱猜欄位：roles 沒指定時自動挑選，讓剛新增的組件就能畫出東西 */
export function guess(columns: ComponentResult['columns'], used: Set<string>, test: (name: string, type: string) => boolean): string | undefined {
  const c = columns.find(c => !used.has(c.name) && test(c.name, c.type))
  if (c) used.add(c.name)
  return c?.name
}

export const missingRoles = (label: string, roles: Record<string, string | undefined>, columns: ComponentResult['columns']) => {
  const names = new Set(columns.map(c => c.name))
  const bad = Object.entries(roles).filter(([, v]) => v && !names.has(v)).map(([k, v]) => `${k} → ${v}`)
  return bad.length ? `${label}的欄位對應找不到：${bad.join('、')}（查詢結果欄位：${[...names].join('、')}）` : undefined
}

/** 估計 11px 字的寬度：中日韓文字約 11px，英數約 6.5px */
export const textWidth = (t: string) => [...t].reduce((w, ch) => w + (/[\u2E80-\uFFFF]/.test(ch) ? 11 : 6.5), 0)
