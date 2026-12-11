<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import * as echarts from 'echarts'
import type { EChartsOption } from 'echarts'

const props = defineProps<{ option: EChartsOption }>()
const emit = defineEmits<{ pick: [name: string] }>()
const el = ref<HTMLDivElement>()
let chart: echarts.ECharts | undefined
let ro: ResizeObserver | undefined

onMounted(() => {
  chart = echarts.init(el.value!, undefined, { renderer: 'canvas' })
  chart.setOption(props.option)
  chart.on('click', p => emit('pick', String(p.name)))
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
</style>
