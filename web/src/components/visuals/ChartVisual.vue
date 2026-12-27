<script setup lang="ts">
import { computed, inject } from 'vue'
import type { EChartsOption } from 'echarts'
import EChart from './EChart.vue'
import type { Scalar, VisualResult, WidgetSpec, PointEvent } from '@/api/types'
import { formatValue } from '@/utils/format'
import { chartColors, isModern, THEME_KEY } from '@/utils/theme'
import { buildChartOption } from '@/visuals/chart'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar } }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()

// 報表主題（Copilot 裡的預覽圖沒有主題，用預設配色）
const theme = inject(THEME_KEY, undefined)
const colors = computed(() => chartColors(theme?.value))
const modern = computed(() => isModern(theme?.value))

const built = computed(() => buildChartOption({
  widget: props.widget,
  result: props.result,
  colors: colors.value,
  modern: modern.value,
  highlight: props.highlight?.value,
  format: (v, short) => formatValue(v as Scalar, props.widget.format, short),
}))
const option = computed<EChartsOption>(() => built.value.option)
const rawCategories = computed(() => built.value.categories)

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
