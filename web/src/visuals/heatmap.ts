import { tr } from '@/i18n'
import type { BuildResult, Cell, ComponentContext } from './common'
import { esc, guess, missingRoles, mix, opt, optColor, optNumber, readableOn, textWidth } from './common'

type Order = 'data' | 'label' | 'total_desc' | 'total_asc'

function ordered(labels: string[], totals: Map<string, number>, order: Order): string[] {
  const list = [...labels]
  const collator = new Intl.Collator('zh-Hant', { numeric: true })
  if (order === 'label') list.sort(collator.compare)
  else if (order === 'total_desc') list.sort((a, b) => (totals.get(b) ?? 0) - (totals.get(a) ?? 0))
  else if (order === 'total_asc') list.sort((a, b) => (totals.get(a) ?? 0) - (totals.get(b) ?? 0))
  return list
}

/** 熱力圖：列 × 欄的格子，顏色代表數值。 */
export function heatmap(ctx: ComponentContext): BuildResult {
  const { widget: w, result, colors: c } = ctx
  const used = new Set<string>()
  const roles = w.roles ?? {}
  const row = roles.row || guess(result.columns, used, (_, t) => t !== 'number')
  if (roles.row) used.add(roles.row)
  const col = roles.column || guess(result.columns, used, (_, t) => t !== 'number')
  const val = roles.value || guess(result.columns, new Set([row ?? '', col ?? '']), (n, t) => t === 'number' && !/(^|_)id$/i.test(n))
  if (!row || !col || !val) return { error: tr('熱力圖需要「列」與「欄」兩個類別欄位，加上一個數值欄位。') }
  const missing = missingRoles(tr('熱力圖'), { row, column: col, value: val }, result.columns)
  if (missing) return { error: missing }

  // 彙總成格子（同一格有多列時加總）
  const rowLabels: string[] = [], colLabels: string[] = []
  const rowSeen = new Set<string>(), colSeen = new Set<string>()
  const rowTotals = new Map<string, number>(), colTotals = new Map<string, number>()
  const cells = new Map<string, number>()
  const names = new Map<string, Cell>()
  for (const r of result.rows) {
    const rk = String(r[row] ?? tr('(空白)')), ck = String(r[col] ?? tr('(空白)'))
    if (!rowSeen.has(rk)) { rowSeen.add(rk); rowLabels.push(rk); names.set(rk, r[row]) }
    if (!colSeen.has(ck)) { colSeen.add(ck); colLabels.push(ck); names.set(ck, r[col]) }
    const v = r[val]
    if (v === null || v === undefined || v === '' || !Number.isFinite(Number(v))) continue
    const n = Number(v)
    const key = rk + '\u0000' + ck
    cells.set(key, (cells.get(key) ?? 0) + n)
    rowTotals.set(rk, (rowTotals.get(rk) ?? 0) + n)
    colTotals.set(ck, (colTotals.get(ck) ?? 0) + n)
  }
  if (!cells.size) return { error: tr('沒有可以上色的數值。') }

  const rows = ordered(rowLabels, rowTotals, opt(w, 'rowOrder', 'data') as Order)
  const cols = ordered(colLabels, colTotals, opt(w, 'columnOrder', 'data') as Order)

  // 色階範圍
  const values = [...cells.values()]
  let min = optNumber(w, 'min') ?? Math.min(...values)
  let max = optNumber(w, 'max') ?? Math.max(...values)
  const diverging = opt(w, 'scale', 'sequential') === 'diverging'
  let stops: string[]
  if (diverging) {
    const mid = optNumber(w, 'midpoint') ?? 0
    const span = Math.max(Math.abs(max - mid), Math.abs(mid - min)) || 1
    if (optNumber(w, 'min') === undefined) min = mid - span
    if (optNumber(w, 'max') === undefined) max = mid + span
    stops = [optColor(w, 'lowColor') ?? '#D64550', optColor(w, 'midColor') ?? '#FFFFFF', optColor(w, 'highColor') ?? '#1AAB40']
  } else {
    stops = [optColor(w, 'lowColor') ?? '#F3F2F1', optColor(w, 'highColor') ?? c.accent]
  }
  if (max === min) max = min + 1
  const filterBy = opt(w, 'filterBy', 'row')
  const hl = ctx.highlight === undefined ? undefined : String(ctx.highlight)
  // 格子太窄放不下數字時：先縮小字，再放不下就不顯示（滑鼠移上去仍看得到）
  let labelSize = 11
  let showValues = opt(w, 'showValues', true) && cells.size <= 400
  if (showValues && ctx.width) {
    const yLabel = Math.min(120, Math.max(...rows.map(r => textWidth(r)))) + 16
    const cellW = (ctx.width - yLabel - 12) / cols.length
    const longest = Math.max(...values.map(v => textWidth(ctx.format(v as Cell, true))))
    if (longest + 6 > cellW) labelSize = 10
    if (longest * 10 / 11 + 4 > cellW) showValues = false
  }
  const showLegend = opt(w, 'showLegend', true)
  const gap = Math.min(8, Math.max(0, optNumber(w, 'cellGap') ?? 2))

  const data: unknown[] = []
  rows.forEach((rk, ri) => cols.forEach((ck, ci) => {
    const v = cells.get(rk + '\u0000' + ck)
    if (v === undefined) return
    const name = filterBy === 'column' ? ck : rk
    const fill = mix(stops, (v - min) / (max - min))
    data.push({
      name,
      value: [ci, ri, v],
      label: showValues ? { color: readableOn(fill) } : undefined,
      itemStyle: hl !== undefined && hl !== name ? { opacity: 0.25 } : undefined,
    })
  }))

  const fmt = (v: unknown) => ctx.format(v as Cell, true)
  return {
    names,
    option: {
      textStyle: { fontFamily: 'Segoe UI, "Microsoft JhengHei", "PingFang TC", sans-serif', color: c.text },
      animationDuration: 300,
      grid: { left: 4, right: 8, top: 8, bottom: showLegend ? 34 : 4, containLabel: true },
      tooltip: {
        trigger: 'item',
        formatter: (p: { value: [number, number, number] }) =>
          `${esc(rows[p.value[1]])} · ${esc(cols[p.value[0]])}<br/><b>${esc(ctx.format(p.value[2] as Cell))}</b>`,
      },
      xAxis: {
        type: 'category', data: cols, splitArea: { show: false },
        axisLabel: { color: c.label, fontSize: 11, hideOverlap: true }, axisTick: { show: false }, axisLine: { show: false },
      },
      yAxis: {
        type: 'category', data: rows, inverse: true,
        axisLabel: { color: c.label, fontSize: 11 }, axisTick: { show: false }, axisLine: { show: false },
      },
      visualMap: {
        type: 'continuous', min, max, calculable: false, show: showLegend,
        orient: 'horizontal', left: 'center', bottom: 0, itemWidth: 10, itemHeight: 140,
        inRange: { color: stops }, text: [fmt(max), fmt(min)], textGap: 6,
        textStyle: { color: c.label, fontSize: 10 }, formatter: fmt,
      },
      series: [{
        type: 'heatmap',
        data,
        label: { show: showValues, fontSize: labelSize, formatter: (p: { value: [number, number, number] }) => fmt(p.value[2]) },
        itemStyle: { borderColor: c.card, borderWidth: gap, borderRadius: gap ? 2 : 0 },
        emphasis: { itemStyle: { shadowBlur: 6, shadowColor: 'rgba(0, 0, 0, 0.25)' } },
      }],
    },
  }
}
