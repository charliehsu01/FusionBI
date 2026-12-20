<script setup lang="ts">
import { computed, inject } from 'vue'
import type { EChartsOption } from 'echarts'
import EChart from './EChart.vue'
import type { Scalar, VisualResult, WidgetSpec, PointEvent } from '@/api/types'
import { formatValue } from '@/utils/format'
import { chartColors, THEME_KEY } from '@/utils/theme'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar } }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()

// 報表主題（Copilot 裡的預覽圖沒有主題，用預設配色）
const theme = inject(THEME_KEY, undefined)
const colors = computed(() => chartColors(theme?.value))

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
  const c = colors.value
  const base = {
    color: c.palette,
    textStyle: { fontFamily: 'Segoe UI, "Microsoft JhengHei", "PingFang TC", sans-serif', color: c.text },
    animationDuration: 300,
  }

  if (w.type === 'pie' || w.type === 'donut') {
    const y = yCols.value[0]
    return {
      ...base,
      tooltip: { trigger: 'item', valueFormatter: fmtFull },
      legend: { type: 'scroll', bottom: 0, itemWidth: 10, itemHeight: 10, textStyle: { fontSize: 11, color: c.label } },
      series: [{
        type: 'pie',
        radius: w.type === 'donut' ? ['42%', '66%'] : [0, '66%'],
        center: ['50%', '45%'],
        minShowLabelAngle: 12,
        label: { formatter: '{d}%', fontSize: 11, color: c.label },
        data: rows.value.map(r => {
          const name = String(r[x.value])
          return { name, value: Number(r[y]), itemStyle: dim(name) ? { opacity: 0.25 } : undefined }
        }),
      }],
    }
  }

  if (w.type === 'scatter') {
    const y = yCols.value[0]
    return {
      ...base,
      grid: { left: 8, right: 16, top: 16, bottom: 8, containLabel: true },
      tooltip: { trigger: 'item' },
      xAxis: { type: 'value', name: x.value, scale: true, nameLocation: 'middle', nameGap: 24, axisLabel: { color: c.label }, splitLine: { lineStyle: { color: c.split } } },
      yAxis: { type: 'value', name: y, scale: true, axisLabel: { formatter: fmt, color: c.label }, splitLine: { lineStyle: { color: c.split } } },
      series: [{ type: 'scatter', symbolSize: 8, data: rows.value.map(r => [Number(r[x.value]), Number(r[y])]) }],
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
    axisLabel: { hideOverlap: true, fontSize: 11, color: c.label }, axisTick: { show: false },
    axisLine: { lineStyle: { color: c.axis } },
  }
  const valAxis = {
    type: 'value' as const,
    axisLabel: { formatter: fmt, fontSize: 11, color: c.label },
    splitLine: { lineStyle: { color: c.split, type: 'dashed' as const } },
  }

  return {
    ...base,
    grid: { left: 4, right: 12, top: series.length > 1 ? 28 : 12, bottom: 4, containLabel: true },
    tooltip: { trigger: 'axis', valueFormatter: fmtFull, axisPointer: { type: isLine ? 'line' : 'shadow' } },
    legend: series.length > 1 ? { type: 'scroll', top: 0, left: 0, itemWidth: 10, itemHeight: 10, textStyle: { fontSize: 11, color: c.label } } : undefined,
    xAxis: horizontal ? valAxis : catAxis,
    yAxis: horizontal ? catAxis : valAxis,
    series: series.map(s => ({
      name: s.name,
      type: isLine ? 'line' : 'bar',
      stack: w.type === 'stacked' || (w.type === 'area' && w.series) ? 'total' : undefined,
      data: s.data.map((v, i) => (dim(categories[i]) ? { value: v, itemStyle: { opacity: 0.25 } } : v)),
      symbol: isLine ? 'circle' : undefined,
      symbolSize: 5,
      areaStyle: w.type === 'area' ? { opacity: 0.2 } : undefined,
      barMaxWidth: 40,
      connectNulls: true,
    })),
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
