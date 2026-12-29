<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, inject } from 'vue'
import type { Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { formatValue } from '@/utils/format'
import { chartColors, isModern, THEME_KEY } from '@/utils/theme'
import { useReportStore } from '@/stores/report'

/**
 * KPI 卡片。
 * - 有 x（時間欄位）且回傳多列：最後一列 = 目前的值，倒數第二列 = 比較基準，全部畫成趨勢小圖。
 * - 有 kpiStyle 且 y 兩個欄位：第二個欄位當比較基準（例如去年同期）。
 * - 其他：和以前一樣，y 有幾個欄位就並排幾個數字。
 */
const props = defineProps<{ widget: WidgetSpec; result: VisualResult }>()
const theme = inject(THEME_KEY, undefined)
const report = useReportStore()
const modern = computed(() => isModern(theme?.value))
const colors = computed(() => chartColors(theme?.value))

const num = (v: Scalar | undefined) => (v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? null : Number(v))
const yCols = computed(() => props.widget.y?.length
  ? props.widget.y
  : props.result.columns.filter(c => c.type === 'number' && c.name !== props.widget.x).map(c => c.name).slice(0, 1))

/** 趨勢模式：x + 多列 */
const trend = computed(() => {
  const x = props.widget.x
  const y = yCols.value[0]
  if (!x || !y || props.result.rows.length < 2) return undefined
  const points = props.result.rows.map(r => num(r[y]))
  return { points, current: points[points.length - 1], previous: points[points.length - 2], last: props.result.rows[props.result.rows.length - 1][x] }
})

/** 比較模式：kpiStyle + y 兩個欄位 */
const compareCols = computed(() => !trend.value && props.widget.kpiStyle && yCols.value.length === 2)

const main = computed(() => {
  if (trend.value) return { value: trend.value.current, previous: trend.value.previous }
  const row = props.result.rows[0]
  if (!row) return undefined
  const y = yCols.value[0]
  if (!y) return undefined
  return { value: num(row[y]) ?? row[y], previous: compareCols.value ? num(row[yCols.value[1]]) : null }
})

/** 舊版的並排多個數字 */
const multi = computed(() => {
  if (trend.value || compareCols.value || yCols.value.length < 2) return []
  const row = props.result.rows[0]
  return row ? yCols.value.map(c => ({ label: c, value: formatValue(row[c], props.widget.format) })) : []
})

const delta = computed(() => {
  const cur = num(main.value?.value as Scalar)
  const prev = main.value?.previous
  if (cur === null || prev === null || prev === undefined || prev === 0) return undefined
  const pct = (cur - prev) / Math.abs(prev) * 100
  const up = pct >= 0
  const good = props.widget.kpiStyle?.invert ? !up : up
  return { text: `${Math.abs(pct) >= 100 ? Math.abs(pct).toFixed(0) : Math.abs(pct).toFixed(1)}%`, up, good }
})
const compareLabel = computed(() => props.widget.kpiStyle?.compareLabel || (trend.value ? tr('較前期') : tr('較基準')))

/** 這張 KPI 在頁面上是第幾張：輪流用主題配色，讓卡片有各自的顏色 */
const color = computed(() => {
  const kpis = report.page?.widgets.filter(w => w.type === 'kpi') ?? []
  const i = Math.max(0, kpis.findIndex(w => w.id === props.widget.id))
  return colors.value.palette[i % colors.value.palette.length] ?? colors.value.accent
})

// 趨勢小圖（SVG，不用 ECharts：卡片很多時比較輕）
const sparkKind = computed(() => props.widget.kpiStyle?.sparkline ?? 'line')
const spark = computed(() => {
  const pts = trend.value?.points
  if (!pts || sparkKind.value === 'none') return undefined
  const vals = pts.slice(-24)
  const nums = vals.filter((v): v is number => v !== null)
  if (nums.length < 2) return undefined
  const min = Math.min(...nums), max = Math.max(...nums)
  const span = max - min || 1
  const W = 100, H = 32
  const xs = (i: number) => (vals.length === 1 ? W / 2 : (i / (vals.length - 1)) * W)
  const ys = (v: number) => H - 2 - ((v - min) / span) * (H - 4)
  const coords = vals.map((v, i) => (v === null ? null : [xs(i), ys(v)] as const)).filter((p): p is readonly [number, number] => p !== null)
  // 平滑曲線（Catmull-Rom → Bézier）
  let d = `M${coords[0][0]},${coords[0][1]}`
  for (let i = 0; i < coords.length - 1; i++) {
    const p0 = coords[i - 1] ?? coords[i], p1 = coords[i], p2 = coords[i + 1], p3 = coords[i + 2] ?? p2
    d += ` C${p1[0] + (p2[0] - p0[0]) / 6},${p1[1] + (p2[1] - p0[1]) / 6} ${p2[0] - (p3[0] - p1[0]) / 6},${p2[1] - (p3[1] - p1[1]) / 6} ${p2[0]},${p2[1]}`
  }
  const bars = vals.map((v, i) => ({ x: (i / vals.length) * W + 1, w: Math.max(1.5, W / vals.length - 2), y: v === null ? H : ys(v), last: i === vals.length - 1 }))
  return { line: d, area: `${d} L${W},${H} L0,${H} Z`, bars, end: coords[coords.length - 1] }
})

const icons: Record<string, string> = {
  money: 'M8 1.5v13M11 4.5H6.5a2 2 0 0 0 0 4h3a2 2 0 0 1 0 4H5',
  cart: 'M1.5 2h2l1.6 8h7.4l1.5-5.5H4.3M6 13.5h.01M12 13.5h.01',
  users: 'M5.5 7a2.25 2.25 0 1 0 0-4.5 2.25 2.25 0 0 0 0 4.5zM1.5 13.5c0-2.2 1.8-4 4-4s4 1.8 4 4M11 7a2 2 0 1 0 0-4M12 9.6c1.5.5 2.5 2 2.5 3.9',
  user: 'M8 7.5a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM2.5 14.5c0-3 2.5-5 5.5-5s5.5 2 5.5 5',
  chart: 'M2 14h12M4 11V7M7 11V4M10 11V8M13 11V5',
  trend: 'M1.5 11.5l4-4 3 3 6-6M10.5 4.5h4v4',
  target: 'M8 14.5a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13zM8 11a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM8 8h.01',
  box: 'M8 1.5l6 3v7l-6 3-6-3v-7l6-3zM2 4.5l6 3 6-3M8 7.5v7',
  clock: 'M8 14.5a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13zM8 4.5V8l2.5 1.5',
  star: 'M8 1.5l2 4.2 4.5.6-3.3 3.1.8 4.6L8 11.8 4 14l.8-4.6L1.5 6.3 6 5.7z',
  globe: 'M8 14.5a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13zM1.5 8h13M8 1.5c1.8 1.8 2.6 4 2.6 6.5S9.8 12.7 8 14.5C6.2 12.7 5.4 10.5 5.4 8S6.2 3.3 8 1.5z',
  percent: 'M12.5 3.5l-9 9M4.5 6a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zM11.5 13a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3z',
  check: 'M8 14.5a6.5 6.5 0 1 0 0-13 6.5 6.5 0 0 0 0 13zM5 8l2 2 4-4',
  alert: 'M8 1.5l6.5 12H1.5zM8 6v3.5M8 11.5h.01',
  file: 'M9.5 1.5H4a1 1 0 0 0-1 1v11a1 1 0 0 0 1 1h8a1 1 0 0 0 1-1V5zM9.5 1.5V5H13M5.5 8.5h5M5.5 11h3',
  spark: 'M8 1.5l1.6 4.9 4.9 1.6-4.9 1.6L8 14.5l-1.6-4.9L1.5 8l4.9-1.6z',
}
const icon = computed(() => (props.widget.kpiStyle?.icon ? icons[props.widget.kpiStyle.icon] : undefined))
/** 數字太長（放不下卡片）時改用精簡格式，例如 $356.3萬；滑過可以看完整數字 */
const fullText = computed(() => (main.value ? formatValue(main.value.value as Scalar, props.widget.format) : '—'))
const valueText = computed(() => (fullText.value.length > 9 && main.value ? formatValue(main.value.value as Scalar, props.widget.format, true) : fullText.value))
</script>

<template>
  <!-- 精緻風格 -->
  <div v-if="modern && !multi.length" class="kpi-card" :style="{ '--kc': color }">
    <div class="stripe" />
    <div class="head">
      <span v-if="icon" class="chip"><svg viewBox="0 0 16 16" width="15" height="15"><path :d="icon" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" /></svg></span>
      <span v-if="!widget.style?.hideTitle" class="label" :title="widget.title">{{ widget.title }}</span>
    </div>
    <div class="body">
      <div class="left">
        <div class="value" :title="fullText">{{ valueText }}</div>
        <div v-if="delta || widget.subtitle" class="foot">
          <span v-if="delta" class="delta" :class="delta.good ? 'good' : 'bad'">{{ delta.up ? '▲' : '▼' }} {{ delta.text }}</span>
          <span class="cmp">{{ delta ? compareLabel : '' }}{{ widget.subtitle ? (delta ? ' · ' : '') + widget.subtitle : '' }}</span>
        </div>
      </div>
      <svg v-if="spark" class="spark" viewBox="0 0 100 32" preserveAspectRatio="none">
        <defs>
          <linearGradient :id="`kg-${widget.id}`" x1="0" y1="0" x2="0" y2="1">
            <stop offset="0" :stop-color="color" stop-opacity="0.28" />
            <stop offset="1" :stop-color="color" stop-opacity="0" />
          </linearGradient>
        </defs>
        <template v-if="sparkKind === 'bar'">
          <rect v-for="(b, i) in spark.bars" :key="i" :x="b.x" :y="b.y" :width="b.w" :height="32 - b.y" rx="1" :fill="color" :opacity="b.last ? 1 : 0.45" />
        </template>
        <template v-else>
          <path :d="spark.area" :fill="`url(#kg-${widget.id})`" />
          <path :d="spark.line" fill="none" :stroke="color" stroke-width="2" vector-effect="non-scaling-stroke" stroke-linecap="round" />
        </template>
      </svg>
    </div>
  </div>

  <!-- 經典風格 / 多個數字並排 -->
  <div v-else class="kpi">
    <template v-if="multi.length">
      <div v-if="!widget.style?.hideTitle" class="multi-title">{{ widget.title }}</div>
      <div v-for="(it, i) in multi" :key="it.label" class="item">
        <div class="value-c" :class="{ secondary: i > 0 }">{{ it.value }}</div>
        <div class="label-c">{{ it.label }}</div>
      </div>
    </template>
    <div v-else class="item">
      <div v-if="!widget.style?.hideTitle" class="title-c">{{ widget.title }}</div>
      <div class="value-c">{{ valueText }}</div>
      <div v-if="delta" class="delta-c" :class="delta.good ? 'good' : 'bad'">{{ delta.up ? '▲' : '▼' }} {{ delta.text }} <span>{{ compareLabel }}</span></div>
    </div>
  </div>
</template>

<style scoped>
/* 精緻風格 */
.kpi-card { flex: 1; display: flex; flex-direction: column; min-height: 0; position: relative; padding-top: 4px; }
.stripe { position: absolute; top: -12px; left: -14px; right: -14px; height: 3px; background: var(--kc); border-radius: var(--rt-radius, 12px) var(--rt-radius, 12px) 0 0; opacity: 0.9; }
.head { display: flex; align-items: center; gap: 8px; min-width: 0; }
.chip { width: 28px; height: 28px; border-radius: 8px; flex: none; display: flex; align-items: center; justify-content: center; color: var(--kc); background: color-mix(in srgb, var(--kc) 13%, transparent); }
.label { font-size: 12.5px; font-weight: 600; color: var(--rt-text-2, #667085); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; letter-spacing: 0.2px; }
.body { flex: 1; display: flex; align-items: flex-end; gap: 10px; min-height: 0; }
.left { flex: 1; min-width: 0; display: flex; flex-direction: column; justify-content: flex-end; }
.value { font-size: clamp(22px, 2.3vw, 32px); font-weight: 700; color: var(--rt-text, #101828); font-variant-numeric: tabular-nums; letter-spacing: -0.6px; line-height: 1.15; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.foot { display: flex; align-items: center; gap: 6px; margin-top: 4px; min-width: 0; }
.delta { font-size: 11.5px; font-weight: 600; padding: 1px 7px; border-radius: 10px; white-space: nowrap; }
.delta.good { color: #067647; background: #DCFAE6; }
.delta.bad { color: #B42318; background: #FEE4E2; }
.cmp { font-size: 11.5px; color: var(--rt-text-2, #667085); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.spark { width: 42%; max-width: 140px; height: 38px; flex: none; margin-bottom: 2px; }

/* 經典風格 */
.kpi { flex: 1; display: flex; align-items: center; justify-content: center; gap: 24px; position: relative; flex-wrap: wrap; }
.multi-title { position: absolute; top: 0; left: 0; font-size: 12px; color: var(--rt-text-2, #605E5C); }
.item { text-align: center; }
.title-c { font-size: 12px; color: var(--rt-text-2, #605E5C); margin-bottom: 2px; }
.value-c { font-size: 34px; font-weight: 600; color: var(--rt-accent, #252423); font-variant-numeric: tabular-nums; letter-spacing: -0.5px; line-height: 1.1; }
.value-c.secondary { font-size: 22px; }
.label-c { font-size: 12px; color: var(--rt-text-2, var(--fg-2)); margin-top: 2px; }
.delta-c { font-size: 12px; margin-top: 4px; }
.delta-c span { color: var(--rt-text-2, #605E5C); }
.delta-c.good { color: #107C10; }
.delta-c.bad { color: #A4262C; }
</style>
