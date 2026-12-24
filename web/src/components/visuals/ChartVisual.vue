<script setup lang="ts">
import { computed, inject } from 'vue'
import type { EChartsOption } from 'echarts'
import EChart from './EChart.vue'
import type { Scalar, VisualResult, WidgetSpec, PointEvent } from '@/api/types'
import { formatValue } from '@/utils/format'
import { chartColors, isModern, rgba, THEME_KEY } from '@/utils/theme'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar } }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()

// 報表主題（Copilot 裡的預覽圖沒有主題，用預設配色）
const theme = inject(THEME_KEY, undefined)
const colors = computed(() => chartColors(theme?.value))
const modern = computed(() => isModern(theme?.value))

/** 由上往下的漸層（ECharts 的 linear gradient 設定，不需要 import echarts） */
const vGradient = (hex: string, top: number, bottom: number) => ({
  type: 'linear', x: 0, y: 0, x2: 0, y2: 1,
  colorStops: [{ offset: 0, color: rgba(hex, top) }, { offset: 1, color: rgba(hex, bottom) }],
})
const hGradient = (hex: string, left: number, right: number) => ({
  type: 'linear', x: 0, y: 0, x2: 1, y2: 0,
  colorStops: [{ offset: 0, color: rgba(hex, left) }, { offset: 1, color: rgba(hex, right) }],
})
const isHex = (v: string) => /^#[0-9a-f]{3,8}$/i.test(v)

const rows = computed(() => props.result.rows)
const columns = computed(() => props.result.columns.map(c => c.name))
// 未設定 x / y 時自動挑選：x 取第一個非數值欄位，y 取第一個數值欄位
const numericCols = computed(() => props.result.columns.filter(c => c.type === 'number').map(c => c.name))
const x = computed(() => props.widget.x ?? props.result.columns.find(c => c.type !== 'number')?.name ?? columns.value[0])
const yCols = computed(() => props.widget.y?.length
  ? props.widget.y
  : (numericCols.value.filter(c => c !== x.value && !/(^|_)id$/i.test(c)).slice(0, 1).concat(numericCols.value.filter(c => c !== x.value)).slice(0, 1)))

/** 類別值（保留原始型別，點選時用於篩選） */
const rawCategories = computed(() => {
  const seen = new Map<string, Scalar>()
  for (const r of rows.value) {
    const v = r[x.value] ?? null
    if (!seen.has(String(v))) seen.set(String(v), v)
  }
  return seen
})

const dim = (name: string) => !!props.highlight && String(props.highlight.value) !== name

const option = computed<EChartsOption>(() => {
  const w = props.widget
  const fmt = (v: unknown) => formatValue(v as Scalar, w.format, true)
  const fmtFull = (v: unknown) => formatValue(v as Scalar, w.format)
  // 這張圖自己的配色（options.colors）：例如兩張單線趨勢圖各用一個顏色
  const own = Array.isArray(w.options?.colors) ? (w.options!.colors as unknown[]).filter((v): v is string => typeof v === 'string' && isHex(v)) : []
  const c = own.length ? { ...colors.value, palette: own } : colors.value
  const m = modern.value
  const base = {
    color: c.palette,
    textStyle: { fontFamily: 'Segoe UI, "Microsoft JhengHei", "PingFang TC", sans-serif', color: c.text },
    animationDuration: m ? 700 : 300,
    animationEasing: 'cubicOut' as const,
  }
  // 精緻風格：白底圓角的提示框、圓點圖例
  const tooltipStyle = m
    ? { backgroundColor: c.card, borderWidth: 0, padding: [8, 12], extraCssText: 'border-radius:10px;box-shadow:0 6px 24px rgba(16,24,40,.14);', textStyle: { color: c.text, fontSize: 12 } }
    : {}
  const legendStyle = m
    ? { icon: 'circle', itemWidth: 8, itemHeight: 8, itemGap: 14, textStyle: { fontSize: 11.5, color: c.label } }
    : { icon: 'rect', itemWidth: 10, itemHeight: 10, itemGap: 16, textStyle: { fontSize: 11, color: c.label } }

  if (w.type === 'pie' || w.type === 'donut') {
    const y = yCols.value[0]
    const data = rows.value.map(r => {
      const name = String(r[x.value])
      return { name, value: Number(r[y]), itemStyle: dim(name) ? { opacity: 0.25 } : undefined }
    })
    const total = data.reduce((s, d) => s + (Number.isFinite(d.value) ? d.value : 0), 0)
    const donut = w.type === 'donut'
    return {
      ...base,
      tooltip: { trigger: 'item', valueFormatter: fmtFull, ...tooltipStyle },
      legend: { type: 'scroll', bottom: 0, ...legendStyle },
      // 甜甜圈中間顯示合計
      title: donut && m ? {
        text: fmt(total), subtext: '合計', left: 'center', top: '36%',
        textStyle: { fontSize: 22, fontWeight: 700, color: c.text }, subtextStyle: { fontSize: 11, color: c.label }, itemGap: 2,
      } : undefined,
      series: [{
        type: 'pie',
        radius: donut ? (m ? ['54%', '74%'] : ['42%', '66%']) : [0, '66%'],
        center: ['50%', '45%'],
        minShowLabelAngle: 12,
        padAngle: m && donut ? 2 : 0,
        itemStyle: m ? { borderRadius: donut ? 6 : 3, borderColor: c.card, borderWidth: donut ? 0 : 2 } : undefined,
        label: { formatter: '{d}%', fontSize: 11, color: c.label },
        labelLine: m ? { length: 8, length2: 8, lineStyle: { color: c.axis } } : undefined,
        data,
      }],
    }
  }

  if (w.type === 'scatter') {
    const y = yCols.value[0]
    return {
      ...base,
      grid: { left: 8, right: 16, top: 16, bottom: 8, containLabel: true },
      tooltip: { trigger: 'item', ...tooltipStyle },
      xAxis: { type: 'value', name: x.value, scale: true, nameLocation: 'middle', nameGap: 24, axisLabel: { color: c.label }, splitLine: { lineStyle: { color: c.split } } },
      yAxis: { type: 'value', name: y, scale: true, axisLabel: { formatter: fmt, color: c.label }, splitLine: { lineStyle: { color: c.split } } },
      series: [{ type: 'scatter', symbolSize: m ? 10 : 8, itemStyle: m ? { opacity: 0.8, borderColor: c.card, borderWidth: 1 } : undefined, data: rows.value.map(r => [Number(r[x.value]), Number(r[y])]) }],
    }
  }

  const categories = [...rawCategories.value.keys()]
  let series: { name: string; data: (number | null)[] }[]
  if (w.series) {
    const y = yCols.value[0]
    const names = [...new Set(rows.value.map(r => String(r[w.series!])))]
    series = names.map(n => {
      const m = new Map<string, number>()
      for (const r of rows.value) if (String(r[w.series!]) === n) m.set(String(r[x.value]), Number(r[y]))
      return { name: n, data: categories.map(c => m.get(c) ?? null) }
    })
  } else {
    series = yCols.value.map(y => {
      const m = new Map<string, number>()
      for (const r of rows.value) m.set(String(r[x.value]), Number(r[y]))
      return { name: y, data: categories.map(c => m.get(c) ?? null) }
    })
  }

  const horizontal = w.type === 'hbar'
  const isLine = w.type === 'line' || w.type === 'area'
  const catAxis = {
    type: 'category' as const, data: categories, inverse: horizontal,
    axisLabel: { hideOverlap: true, fontSize: 11, color: c.label, margin: m ? 10 : 8 }, axisTick: { show: false },
    axisLine: { show: !m || horizontal === false, lineStyle: { color: c.axis } },
    boundaryGap: !isLine,
  }
  const valAxis = {
    type: 'value' as const,
    axisLabel: { formatter: fmt, fontSize: 11, color: c.label },
    splitLine: { lineStyle: { color: c.split, type: 'dashed' as const } },
  }
  const stacked = w.type === 'stacked' || (w.type === 'area' && !!w.series)
  const radius = (last: boolean) => (!m ? 0 : horizontal ? [0, 6, 6, 0] : stacked && !last ? 0 : [6, 6, 0, 0])

  const colorOf = (i: number) => {
    const col = c.palette[i % c.palette.length]
    return isHex(col) ? col : '#4F6BED'
  }
  return {
    ...base,
    grid: { left: 4, right: 12, top: series.length > 1 || !m ? 30 : 12, bottom: 4, containLabel: true },
    tooltip: { trigger: 'axis', valueFormatter: fmtFull, axisPointer: { type: isLine ? 'line' : 'shadow', lineStyle: { color: c.axis, type: 'dashed' }, shadowStyle: { color: rgba(isHex(c.text) ? c.text : '#000000', 0.04) } }, ...tooltipStyle },
    // 傳統風格：圖例在右上角（單一系列也顯示，像企業看板的「指標 - Actual」）
    legend: !m ? { type: 'scroll', top: 0, right: 0, ...legendStyle } : series.length > 1 ? { type: 'scroll', top: 0, left: 0, ...legendStyle } : undefined,
    xAxis: horizontal ? valAxis : catAxis,
    yAxis: horizontal ? catAxis : valAxis,
    series: series.map((s, si) => {
      const col = colorOf(si)
      const last = si === series.length - 1
      return {
        name: s.name,
        type: isLine ? 'line' : 'bar',
        stack: stacked ? 'total' : undefined,
        data: s.data.map((v, i) => (dim(categories[i]) ? { value: v, itemStyle: { opacity: 0.25 } } : v)),
        // 精緻風格：平滑曲線、滑過才顯示資料點；面積用漸層；長條圓角加漸層
        smooth: isLine && m ? 0.35 : false,
        symbol: isLine ? 'circle' : undefined,
        showSymbol: isLine ? !m || categories.length <= 12 : undefined,
        symbolSize: m ? 6 : 5,
        lineStyle: isLine && m ? { width: 2.5 } : undefined,
        itemStyle: isLine
          ? (m ? { borderColor: c.card, borderWidth: 1.5 } : undefined)
          : { borderRadius: radius(last), color: m && !stacked ? (horizontal ? hGradient(col, 0.55, 1) : vGradient(col, 1, 0.55)) : undefined },
        areaStyle: w.type === 'area'
          ? (m ? { color: vGradient(col, stacked ? 0.45 : 0.35, 0.02) } : { opacity: 0.2 })
          : (w.type === 'line' && m && series.length <= 2 ? { color: vGradient(col, 0.16, 0) } : undefined),
        barMaxWidth: m ? 28 : 40,
        barGap: m ? '30%' : undefined,
        connectNulls: true,
        emphasis: { focus: series.length > 1 ? 'series' : 'none' },
      }
    }),
  } as EChartsOption
})

function onPoint(p: { name: string; series?: string; value: unknown; x: number; y: number }) {
  const category = rawCategories.value.has(p.name) ? rawCategories.value.get(p.name)! : p.name
  // ECharts 自動產生的數列名稱（series0）沒有意義，不顯示
  const series = p.series && !/^series\s*\d+$/i.test(p.series) ? p.series : undefined
  emit('point', { category, series, value: p.value, x: p.x, y: p.y })
}

function onPick(name: string) {
  emit('pick', rawCategories.value.has(name) ? rawCategories.value.get(name)! : name)
}
</script>

<template>
  <EChart :option="option" @pick="onPick" @point="onPoint" />
</template>
