import { tr } from '@/i18n'
import type { BuildResult, Cell, ComponentContext } from './common'
import { guess, isHex, missingRoles, opt, optColor, optNumber, rgbaOf } from './common'

/** 儀表：半圓形刻度，指出一個數值在範圍中的位置（可加目標線）。 */
export function gauge(ctx: ComponentContext): BuildResult {
  const { widget: w, result, colors: c, format } = ctx
  const roles = w.roles ?? {}
  const used = new Set<string>()
  const val = roles.value || guess(result.columns, used, (n, t) => t === 'number' && !/(^|_)id$/i.test(n))
  if (roles.value) used.add(roles.value)
  const target = roles.target
  if (!val) return { error: tr('儀表需要一個數值欄位。') }
  const missing = missingRoles(tr('儀表'), { value: val, target }, result.columns)
  if (missing) return { error: missing }

  const row = result.rows[0]
  const num = (v: Cell | undefined) => (v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? undefined : Number(v))
  const value = num(row?.[val])
  if (value === undefined) return { error: tr('沒有可以顯示的數值。') }
  const goal = target ? num(row?.[target]) : undefined

  const min = optNumber(w, 'min') ?? 0
  let max = optNumber(w, 'max') ?? 100
  if (max <= min) max = min + 1
  const span = max - min
  const at = (v: number) => Math.min(1, Math.max(0, (v - min) / span))

  // 色帶
  const mode = opt(w, 'bands', 'traffic')
  const red = '#F04438', amber = '#F79009', green = '#12B76A'
  const accent = optColor(w, 'color') ?? (isHex(c.accent) ? c.accent : '#4F6BED')
  const low = at(optNumber(w, 'low') ?? min + span / 3)
  const high = at(optNumber(w, 'high') ?? min + (span * 2) / 3)
  const bands: [number, string][] = mode === 'single'
    ? [[at(value), accent], [1, rgbaOf(accent, 0.14)]]
    : mode === 'reverse'
      ? [[low, green], [high, amber], [1, red]]
      : [[low, red], [high, amber], [1, green]]
  const pointer = mode === 'single' ? accent : at(value) <= low ? bands[0][1] : at(value) <= high ? bands[1][1] : bands[2][1]

  const label = opt(w, 'label', 'none')
  const sub = label === 'target' && goal !== undefined ? tr('目標 {0}', format(goal))
    : label === 'range' ? `${format(min, true)} – ${format(max, true)}` : ''

  const series: Record<string, unknown>[] = [{
    type: 'gauge',
    startAngle: 200, endAngle: -20, min, max,
    radius: '96%', center: ['50%', '62%'],
    splitNumber: 4,
    axisLine: { roundCap: mode === 'single', lineStyle: { width: 14, color: bands } },
    progress: { show: false },
    pointer: { show: mode !== 'single', length: '58%', width: 5, itemStyle: { color: pointer }, icon: 'roundRect' },
    anchor: { show: mode !== 'single', size: 12, itemStyle: { color: c.card, borderColor: pointer, borderWidth: 3 } },
    axisTick: { distance: -20, length: 4, lineStyle: { color: c.axis, width: 1 } },
    splitLine: { distance: -22, length: 8, lineStyle: { color: c.axis, width: 1.5 } },
    axisLabel: { distance: 6, color: c.label, fontSize: 10, formatter: (v: number) => (v === min || v === max ? format(v, true) : '') },
    title: { show: !!sub, offsetCenter: [0, '30%'], fontSize: 11, color: c.label },
    detail: {
      valueAnimation: true, offsetCenter: [0, mode === 'single' ? '-4%' : '12%'],
      fontSize: 26, fontWeight: 700, color: c.text, formatter: () => format(value),
    },
    data: [{ value, name: sub }],
  }]
  // 目標線：在刻度上畫一小段
  if (goal !== undefined) {
    series.push({
      type: 'gauge', startAngle: 200, endAngle: -20, min, max, radius: '96%', center: ['50%', '62%'],
      axisLine: { show: false }, axisTick: { show: false }, splitLine: { show: false }, axisLabel: { show: false },
      pointer: { icon: 'rect', length: 18, width: 3, offsetCenter: [0, '-82%'], itemStyle: { color: c.text } },
      detail: { show: false }, title: { show: false }, data: [{ value: goal }], silent: true,
    })
  }
  return { option: { series, animationDuration: 900 }, names: new Map() }
}
