import { tr } from '@/i18n'
// 表格的版面模型（TableVisual.vue 使用）。
// 支援 tableStyle：分組合併、轉置、欄位內長條、正負長條（增減）、目標燈號、欄標題分組。
import type { Row, Scalar, TableColumnStyle, TableStyle, VisualResult, WidgetSpec } from '@/api/types'

export type StatusLevel = 'bad' | 'good' | 'warn' | 'none'

/** 燈號與增減的顏色（企業看板慣用：紅 = 超標 / 增加、綠 = 正常、藍 = 減少） */
export const STATUS_COLORS: Record<StatusLevel, string> = { bad: '#D9534F', good: '#5CB85C', warn: '#F0AD4E', none: '#BFBFBF' }
export const DIVERGE_COLORS = { up: '#C0504D', down: '#4F81BD' }

export interface TableCell {
  text: string
  /** 數字靠右 */
  num?: boolean
  /** 置中（長條、增減、燈號欄的標題） */
  center?: boolean
  rowspan?: number
  colspan?: number
  /** 分組欄（合併的儲存格） */
  group?: boolean
  /** 列標題（轉置時的第一欄） */
  rowHead?: boolean
  /** bar：0–100 */
  bar?: number
  /** diverging：0–100 與方向 */
  diverge?: { pct: number; up: boolean; color: string }
  /** status：燈號顏色 */
  dot?: string
  title?: string
}

export interface TableRowModel {
  cells: TableCell[]
  /** 原始資料列（點選、右鍵用；轉置時沒有） */
  row?: Row
  /** 分組交錯底色 */
  band?: boolean
}

export interface TableModel {
  head: TableCell[][]
  /** 每個表頭欄位對應的資料欄（排序用；分組標題列沒有） */
  sortKeys: (string | undefined)[]
  body: TableRowModel[]
  foot?: TableCell[]
  legend: { color: string; label: string }[]
  sortable: boolean
  styled: boolean
  /** 轉置的小矩陣：內容置中 */
  transposed?: boolean
}

export type CellFormatter = (column: string, value: Scalar) => string

const GOOD_WORDS = /^(good|ok|green|pass|normal|綠|正常|達標|良好|通過)$/i
const BAD_WORDS = /^(bad|red|fail|alert|over|紅|異常|超標|不良|未達標|警示)$/i
const WARN_WORDS = /^(warn|warning|yellow|amber|黃|注意|警告)$/i

/** 燈號：有目標時比較目標；沒有目標時看值本身（正數 = 超標，或 good / bad 這類文字） */
export function statusOf(value: Scalar, target: Scalar | undefined, invert: boolean, hasTarget: boolean): StatusLevel {
  if (hasTarget) {
    if (typeof value !== 'number' || typeof target !== 'number') return 'none'
    if (value === target) return 'good'
    return (value > target) !== invert ? 'bad' : 'good'
  }
  if (typeof value === 'number') return value === 0 ? 'good' : (value > 0) !== invert ? 'bad' : 'good'
  if (typeof value === 'boolean') return value !== invert ? 'good' : 'bad'
  if (typeof value === 'string') {
    const s = value.trim()
    if (GOOD_WORDS.test(s)) return 'good'
    if (BAD_WORDS.test(s)) return 'bad'
    if (WARN_WORDS.test(s)) return 'warn'
  }
  return 'none'
}

const num = (v: Scalar | undefined): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : null)

/** 沒有設定樣式時的總計規則（沿用原本表格的判斷：比率、編號不加總） */
const SKIP_TOTAL = /率|rate|ratio|id$|_id|編號/i

/**
 * 依查詢結果與 tableStyle 算出表格要怎麼畫。
 * sort：使用者點欄標題的排序（合併與轉置時不排序）。
 */
export function buildTableModel(widget: WidgetSpec, result: VisualResult, fmt: CellFormatter, sort?: { column: string; desc: boolean }): TableModel {
  const style: TableStyle = widget.tableStyle ?? {}
  const styled = !!widget.tableStyle
  const byName = new Map<string, TableColumnStyle>()
  for (const c of style.columns ?? []) if (c?.name) byName.set(c.name, c)
  const all = result.columns.map(c => c.name)
  const numeric = new Set(result.columns.filter(c => c.type === 'number').map(c => c.name))
  const visible = all.filter(c => !byName.get(c)?.hidden)
  const label = (c: string) => byName.get(c)?.label || c
  const merge = (style.merge ?? []).filter(c => visible.includes(c))
  const transpose = !!style.transpose && visible.length > 1

  // 圖例：用到燈號或增減長條時，自動放在右上角
  const legend: TableModel['legend'] = []
  const addLegend = (color: string, text: string) => { if (!legend.some(l => l.label === text && l.color === color)) legend.push({ color, label: text }) }
  for (const c of visible) {
    const s = byName.get(c)
    if (s?.display === 'status') {
      const [bad, good, none] = s.legend ?? []
      const hasTarget = !!s.target
      addLegend(STATUS_COLORS.bad, bad || (hasTarget ? (s.invert ? tr('< 目標') : tr('> 目標')) : tr('異常')))
      addLegend(STATUS_COLORS.good, good || (hasTarget ? (s.invert ? tr('≧ 目標') : tr('≦ 目標')) : tr('正常')))
      addLegend(STATUS_COLORS.none, none || tr('無資料'))
    } else if (s?.display === 'diverging') {
      const [down, up] = s.legend ?? []
      const downColor = s.invert ? DIVERGE_COLORS.up : DIVERGE_COLORS.down
      const upColor = s.invert ? DIVERGE_COLORS.down : DIVERGE_COLORS.up
      addLegend(downColor, down || tr('減少'))
      addLegend(upColor, up || tr('增加'))
    }
  }

  let rows: Row[] = result.rows
  const sortable = !merge.length && !transpose
  if (sortable && sort && all.includes(sort.column)) {
    const dir = sort.desc ? -1 : 1
    rows = [...rows].sort((a, b) => {
      const va = a[sort.column], vb = b[sort.column]
      if (va === vb) return 0
      if (va === null || va === undefined) return 1
      if (vb === null || vb === undefined) return -1
      return (va > vb ? 1 : -1) * dir
    })
  }

  /** 一個值依欄位樣式畫成儲存格；scale = 這個欄位（或轉置後這一列）的最大絕對值 */
  const cellFor = (c: string, v: Scalar, row: Row | undefined, scale: number): TableCell => {
    const s = byName.get(c)
    const isNum = typeof v === 'number'
    const text = v === null || v === undefined ? '' : fmt(c, v)
    switch (s?.display) {
      case 'bar': {
        const n = num(v)
        return { text, num: true, bar: n === null || !scale ? 0 : Math.min(100, Math.abs(n) / scale * 100) }
      }
      case 'diverging': {
        const n = num(v)
        if (n === null) return { text, num: true }
        const up = n > 0
        const good = up === !!s.invert
        return { text: n > 0 ? `+${text}` : text, num: true, diverge: { pct: scale ? Math.min(100, Math.abs(n) / scale * 100) : 0, up, color: good ? DIVERGE_COLORS.down : DIVERGE_COLORS.up } }
      }
      case 'status': {
        const t = s.target ? row?.[s.target] : undefined
        const level = statusOf(v, t, !!s.invert, !!s.target)
        const tip = s.target ? `${label(c)}：${text || '—'}　${label(s.target)}：${t === null || t === undefined ? '—' : fmt(s.target, t)}` : text
        return { text: '', dot: STATUS_COLORS[level], title: tip }
      }
      default:
        return { text, num: isNum }
    }
  }
  const scaleOf = (values: Scalar[]) => values.reduce<number>((m, v) => { const n = num(v); return n === null ? m : Math.max(m, Math.abs(n)) }, 0)

  // ── 轉置：第一欄的值當欄標題，其餘每個欄位變成一列 ──
  if (transpose) {
    const key = visible[0]!
    const others = visible.slice(1)
    const head: TableCell[][] = [[{ text: '' }, ...rows.map(r => ({ text: r[key] === null || r[key] === undefined ? '' : fmt(key, r[key]!), num: false }))]]
    const body: TableRowModel[] = others.map(c => {
      const scale = scaleOf(rows.map(r => r[c] ?? null))
      return { cells: [{ text: label(c), rowHead: true }, ...rows.map(r => cellFor(c, r[c] ?? null, r, scale))] }
    })
    return { head, sortKeys: [], body, legend, sortable: false, styled, transposed: true }
  }

  // ── 表頭：有分組標題時兩列，沒有分組的欄位跨兩列 ──
  const groups = visible.map(c => byName.get(c)?.group || '')
  const hasGroups = groups.some(g => g)
  const head: TableCell[][] = []
  const sortKeys: (string | undefined)[] = []
  const isNumCol = (c: string) => numeric.has(c) && !byName.get(c)?.display?.match(/^(status|bar|diverging)$/)
  const isCenter = (c: string) => !!byName.get(c)?.display?.match(/^(status|bar|diverging)$/)
  if (hasGroups) {
    const top: TableCell[] = []
    const second: TableCell[] = []
    for (let i = 0; i < visible.length; i++) {
      const c = visible[i]!, g = groups[i]!
      if (!g) { top.push({ text: label(c), rowspan: 2, num: isNumCol(c), center: isCenter(c) }); continue }
      if (i > 0 && groups[i - 1] === g) top[top.length - 1]!.colspan = (top[top.length - 1]!.colspan ?? 1) + 1
      else top.push({ text: g, colspan: 1, group: true })
      second.push({ text: label(c), num: isNumCol(c), center: isCenter(c) })
    }
    head.push(top, second)
  } else {
    head.push(visible.map(c => ({ text: label(c), num: isNumCol(c), center: isCenter(c) })))
  }
  // 排序鍵：沒有分組時就是每一欄；有分組時只有最後一列的欄位（跨兩列的欄位也算）
  for (const c of visible) sortKeys.push(c)

  // ── 內容：合併分組欄（上層換組時下層也重新開始），分組交錯底色 ──
  const scales = new Map(visible.map(c => [c, scaleOf(rows.map(r => r[c] ?? null))]))
  const body: TableRowModel[] = []
  let band = false
  for (let i = 0; i < rows.length; i++) {
    const r = rows[i]!
    const cells: TableCell[] = []
    let brokeAbove = i === 0
    for (const c of visible) {
      const mi = merge.indexOf(c)
      if (mi >= 0) {
        const same = !brokeAbove && rows[i - 1]![c] === r[c]
        if (same) continue // 合併到上面那格
        brokeAbove = true
        if (mi === 0 && i > 0) band = !band
        // 往下數連續相同（而且上層分組也沒換）的列數
        let span = 1
        for (let j = i + 1; j < rows.length; j++) {
          if (rows[j]![c] !== r[c]) break
          if (merge.slice(0, mi).some(p => rows[j]![p] !== rows[j - 1]![p])) break
          span++
        }
        cells.push({ text: r[c] === null || r[c] === undefined ? '' : fmt(c, r[c]!), rowspan: span > 1 ? span : undefined, group: true })
        continue
      }
      cells.push(cellFor(c, r[c] ?? null, r, scales.get(c) ?? 0))
    }
    body.push({ cells, row: r, band: merge.length ? band : undefined })
  }

  // ── 總計列 ──
  let foot: TableCell[] | undefined
  const wantTotals = style.totals ?? !styled
  if (wantTotals && rows.length > 1) {
    const totals = visible.map((c, i) => {
      if (i === 0) return { text: tr('總計') }
      const s = byName.get(c)
      if (!numeric.has(c) || s?.display === 'status' || merge.includes(c) || (!styled && SKIP_TOTAL.test(c))) return { text: '' }
      const sum = rows.reduce((t, r) => t + (num(r[c]) ?? 0), 0)
      return { text: fmt(c, sum), num: true }
    })
    if (totals.some((t, i) => i > 0 && t.text)) foot = totals
  }

  return { head, sortKeys, body, foot, legend, sortable, styled }
}

const esc = (s: string) => s.replace(/[&<>"']/g, ch => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch]!)

/** 儲存格內容的 HTML（報表畫面與匯出共用） */
export function cellInnerHtml(c: TableCell): string {
  if (c.dot) return `<span class="fbt-dot" style="background:${c.dot}"></span>`
  if (c.bar !== undefined) return `<span class="fbt-barcell"><span class="fbt-v">${esc(c.text)}</span><span class="fbt-track"><span class="fbt-fill" style="width:${c.bar.toFixed(1)}%"></span></span></span>`
  if (c.diverge) {
    const bar = `<span class="fbt-dbar" style="width:${c.diverge.pct.toFixed(1)}%;background:${c.diverge.color}"></span><span class="fbt-dv">${esc(c.text)}</span>`
    return `<span class="fbt-div"><span class="fbt-half fbt-neg">${c.diverge.up ? '' : bar}</span><span class="fbt-axis"></span><span class="fbt-half fbt-pos">${c.diverge.up ? bar : ''}</span></span>`
  }
  return esc(c.text)
}

/** 儲存格的 class */
export function cellClass(c: TableCell): string {
  return [c.num && 'n', c.center && 'c', c.group && 'g', c.rowHead && 'rh', c.dot && 'st', (c.bar !== undefined || c.diverge) && 'viz', c.diverge && 'dv'].filter(Boolean).join(' ')
}

/** 匯出用：整個表格的 HTML（含圖例） */
export function tableHtml(model: TableModel): string {
  const attrs = (c: TableCell) => `${c.rowspan ? ` rowspan="${c.rowspan}"` : ''}${c.colspan && c.colspan > 1 ? ` colspan="${c.colspan}"` : ''}${c.title ? ` title="${esc(c.title)}"` : ''} class="${cellClass(c)}"`
  const legend = model.legend.length
    ? `<div class="fbt-legend">${model.legend.map(l => `<span><i style="background:${l.color}"></i>${esc(l.label)}</span>`).join('')}</div>` : ''
  const head = model.head.map(r => `<tr>${r.map(c => `<th${attrs(c)}>${esc(c.text)}</th>`).join('')}</tr>`).join('')
  const body = model.body.map(r => `<tr${r.band ? ' class="band"' : ''}>${r.cells.map(c => `<td${attrs(c)}>${cellInnerHtml(c)}</td>`).join('')}</tr>`).join('')
  const foot = model.foot ? `<tfoot><tr>${model.foot.map(c => `<td class="${cellClass(c)}">${esc(c.text)}</td>`).join('')}</tr></tfoot>` : ''
  return `${legend}<table class="fbt${model.styled ? ' styled' : ''}${model.transposed ? ' tr' : ''}"><thead>${head}</thead><tbody>${body}</tbody>${foot}</table>`
}

/** 表格樣式（畫面與匯出共用；顏色跟著報表主題的 CSS 變數） */
export const TABLE_CSS = `
.fbt { width: 100%; border-collapse: collapse; font-size: 12px; }
.fbt th { position: sticky; top: 0; background: var(--rt-card, #fff); text-align: left; font-weight: 600; padding: 6px 8px; border-bottom: 1px solid var(--rt-line, #C8C6C4); white-space: nowrap; user-select: none; z-index: 1; }
.fbt thead tr + tr th { top: 27px; }
.fbt th.g { text-align: center; border-bottom: 1px solid var(--rt-line, #C8C6C4); }
.fbt th.n { text-align: right; }
.fbt th.c { text-align: center; }
.fbt td { padding: 5px 8px; border-bottom: 1px solid var(--rt-line-2, #F3F2F1); white-space: nowrap; }
.fbt td.n { text-align: right; font-variant-numeric: tabular-nums; }
.fbt:not(.styled) tbody tr:nth-child(even) { background: var(--rt-line-2, #FAF9F8); }
.fbt.styled tbody tr.band td:not(.g) { background: var(--rt-band, var(--rt-line-2, #F2F2F2)); }
.fbt td.g { font-weight: 600; vertical-align: middle; background: var(--rt-group, var(--rt-line-2, #F3F3F3)); border-right: 1px solid var(--rt-line, #D9D9D9); }
.fbt td.rh { font-weight: 600; }
.fbt.tr th, .fbt.tr td:not(.rh) { text-align: center; }
.fbt.tr td { padding-top: 11px; padding-bottom: 11px; }
.fbt.tr td.rh { width: 1%; padding-right: 18px; }
.fbt td.st { text-align: center; }
.fbt-dot { display: inline-block; width: 12px; height: 12px; border-radius: 50%; vertical-align: middle; box-shadow: inset 0 0 0 1px rgba(0,0,0,.12); }
.fbt td.viz { padding-top: 3px; padding-bottom: 3px; }
.fbt-barcell { display: flex; align-items: center; gap: 6px; min-width: 110px; }
.fbt-barcell .fbt-v { flex: 0 0 auto; min-width: 46px; text-align: right; }
.fbt-track { flex: 1; height: 12px; min-width: 50px; }
.fbt-fill { display: block; height: 100%; background: var(--rt-bar, color-mix(in srgb, var(--rt-accent, #4F6BED) 40%, transparent)); border-radius: var(--rt-bar-radius, 2px); }
.fbt td.dv { min-width: 200px; }
.fbt-div { display: flex; align-items: center; width: 100%; height: 16px; }
.fbt-half { flex: 1; display: flex; align-items: center; height: 100%; gap: 4px; min-width: 0; }
.fbt-neg { flex-direction: row-reverse; }
.fbt-axis { width: 1px; align-self: stretch; background: var(--rt-line, #BFBFBF); flex: none; }
.fbt-dbar { display: block; height: 11px; max-width: calc(100% - 44px); min-width: 1px; }
.fbt-dv { font-size: 11px; color: var(--rt-text-2, #605E5C); white-space: nowrap; }
.fbt-legend { display: flex; justify-content: flex-end; gap: 14px; flex-wrap: wrap; font-size: 11px; color: var(--rt-text-2, #605E5C); padding: 0 2px 4px; }
.fbt-legend span { display: inline-flex; align-items: center; gap: 5px; }
.fbt-legend i { display: inline-block; width: 10px; height: 10px; border-radius: 2px; }
.fbt tfoot td { position: sticky; bottom: 0; background: var(--rt-card, #fff); font-weight: 600; border-top: 1px solid var(--rt-line, #C8C6C4); }
`
