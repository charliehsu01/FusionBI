import { tr } from '@/i18n'
import type { BuildResult, Cell, ComponentContext } from './common'
import { esc, guess, isHex, missingRoles, opt, optNumber, rgbaOf } from './common'

/**
 * 排行條：每列「名稱 … 數值」加一條細長進度條（像預算分配、排行榜）。
 * 用 ECharts 的橫條圖畫：名稱放在條上方左側、數值放右側，背景是淡色軌道。
 */
export function barlist(ctx: ComponentContext): BuildResult {
  const { widget: w, result, colors: c, format, highlight } = ctx
  const roles = w.roles ?? {}
  const used = new Set<string>()
  const label = roles.label || guess(result.columns, used, (_, t) => t !== 'number')
  if (roles.label) used.add(roles.label)
  const value = roles.value || guess(result.columns, used, (n, t) => t === 'number' && !/(^|_)id$/i.test(n))
  const note = roles.note
  if (!label || !value) return { error: tr('排行條需要一個名稱欄位與一個數值欄位。') }
  const missing = missingRoles(tr('排行條'), { label, value, note }, result.columns)
  if (missing) return { error: missing }

  const num = (v: Cell | undefined) => (v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? 0 : Number(v))
  let items = result.rows.map(r => ({ name: String(r[label] ?? tr('(空白)')), raw: r[label], value: num(r[value]), note: note ? r[note] : undefined }))
  const sort = opt(w, 'sort', 'desc')
  if (sort === 'desc') items.sort((a, b) => b.value - a.value)
  else if (sort === 'asc') items.sort((a, b) => a.value - b.value)
  const total = items.reduce((s, i) => s + Math.max(0, i.value), 0)
  items = items.slice(0, Math.max(1, Math.round(optNumber(w, 'limit') ?? 8)))
  if (!items.length) return { error: tr('沒有資料。') }

  const max = Math.max(...items.map(i => Math.abs(i.value)), 1)
  const showRank = opt(w, 'showRank', false)
  const showShare = opt(w, 'showShare', false)
  const single = opt(w, 'colorMode', 'palette') === 'single'
  const base = isHex(c.accent) ? c.accent : '#4F6BED'
  const colorOf = (i: number) => {
    if (single) return rgbaOf(base, Math.max(0.35, 1 - i * 0.09))
    const p = c.palette[i % c.palette.length]
    return isHex(p) ? p : base
  }
  const dimmed = (raw: Cell) => highlight !== undefined && highlight !== null && String(raw) !== String(highlight)

  const names = new Map<string, Cell>(items.map(i => [i.name, i.raw]))
  const valueText = (i: { value: number }) => format(i.value) + (showShare && total ? `  ${((Math.max(0, i.value) / total) * 100).toFixed(1)}%` : '')

  // 每列最多 46px：項目少時不會拉得很開，靠上排列
  const rowH = Math.min(46, Math.max(30, (ctx.height - 8) / items.length))
  const option = {
    animationDuration: 800,
    grid: { left: 2, right: 2, top: 20, height: Math.max(20, rowH * items.length - 20), containLabel: false },
    xAxis: { type: 'value', max, show: false },
    yAxis: { type: 'category', inverse: true, show: false, data: items.map(i => i.name) },
    tooltip: { trigger: 'item', formatter: (p: { dataIndex: number }) => {
      const it = items[p.dataIndex]
      return `${esc(it.name)}<br/><b>${esc(valueText(it))}</b>${it.note !== undefined ? '<br/>' + esc(it.note) : ''}`
    } },
    series: [{
      type: 'bar',
      barWidth: 7,
      showBackground: true,
      backgroundStyle: { color: rgbaOf(isHex(c.text) ? c.text : '#101828', 0.07), borderRadius: 4 },
      itemStyle: { borderRadius: 4 },
      data: items.map((it, i) => ({
        value: Math.abs(it.value),
        itemStyle: { color: colorOf(i), opacity: dimmed(it.raw) ? 0.25 : 1 },
        // 名稱在條的上方左邊、數值在上方右邊
        label: {
          show: true, position: [0, -5], align: 'left', verticalAlign: 'bottom', color: c.text, fontSize: 12,
          formatter: () => `${showRank ? `{rank|${i + 1}} ` : ''}${it.name}${it.note !== undefined && it.note !== null ? `  {note|${String(it.note)}}` : ''}`,
          rich: { rank: { color: c.label, fontWeight: 700, fontSize: 11 }, note: { color: c.label, fontSize: 11 } },
        },
      })),
      // 數值：用第二個透明系列放在最右側
    }, {
      type: 'bar', barWidth: 7, barGap: '-100%', silent: true,
      itemStyle: { color: 'transparent' },
      data: items.map((it, i) => ({
        value: max,
        label: { show: true, position: ['100%', -5], align: 'right', verticalAlign: 'bottom', color: c.text, fontSize: 12, fontWeight: 600, formatter: () => valueText(it) },
      })),
    }],
  }
  return { option, names }
}
