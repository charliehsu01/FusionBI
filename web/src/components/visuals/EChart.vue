<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import * as echarts from 'echarts'
import type { EChartsOption } from 'echarts'

const props = defineProps<{ option: EChartsOption }>()
const emit = defineEmits<{ pick: [name: string]; point: [p: { name: string; series?: string; value: unknown; x: number; y: number }] }>()
const el = ref<HTMLDivElement>()
let chart: echarts.ECharts | undefined
let ro: ResizeObserver | undefined

onMounted(() => {
  chart = echarts.init(el.value!, undefined, { renderer: 'canvas' })
  chart.setOption(props.option)
  chart.on('click', p => emit('pick', String(p.name)))
  // 在資料點上按右鍵：交給外層顯示選單（詢問 Copilot、篩選）
  chart.on('contextmenu', p => {
    const ev = (p.event as { event?: MouseEvent } | undefined)?.event
    ev?.preventDefault()
    emit('point', { name: String(p.name), series: p.seriesName, value: p.value, x: ev?.clientX ?? 0, y: ev?.clientY ?? 0 })
  })
  ro = new ResizeObserver(() => chart?.resize())
  ro.observe(el.value!)
})

watch(() => props.option, o => chart?.setOption(o, true))

onBeforeUnmount(() => {
  ro?.disconnect()
  chart?.dispose()
})
</script>

<template>
  <div ref="el" class="echart" />
</template>

<style scoped>
.echart { width: 100%; height: 100%; min-height: 0; }
/* 介面放大（CSS zoom）時 ECharts 算不準滑鼠位置，所以圖表本身維持原尺寸計算 */
.echart { zoom: calc(1 / var(--ui-zoom, 1)); }
</style>
