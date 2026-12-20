<script setup lang="ts">
import { computed, inject, onBeforeUnmount, onMounted, ref } from 'vue'
import EChart from './EChart.vue'
import type { PointEvent, Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { formatValue } from '@/utils/format'
import { chartColors, THEME_KEY } from '@/utils/theme'
import { buildComponent } from '@/visuals'

/** 內建組件（熱力圖、甘特圖…）：繪圖邏輯在 src/visuals，匯出的獨立 HTML 也用同一份。 */
const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar } }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()
const theme = inject(THEME_KEY, undefined)

// 量實際大小：熱力圖決定格子放不放得下數字、甘特圖決定一次顯示幾列
const box = ref<HTMLDivElement>()
const size = ref<{ w: number; h: number }>()
let ro: ResizeObserver | undefined
let frame = 0
onMounted(() => {
  ro = new ResizeObserver(([e]) => {
    cancelAnimationFrame(frame)
    frame = requestAnimationFrame(() => {
      const w = Math.round(e.contentRect.width), h = Math.round(e.contentRect.height)
      if (!size.value || Math.abs(size.value.w - w) > 8 || Math.abs(size.value.h - h) > 8) size.value = { w, h }
    })
  })
  ro.observe(box.value!)
})
onBeforeUnmount(() => { ro?.disconnect(); cancelAnimationFrame(frame) })

const built = computed(() => buildComponent({
  widget: props.widget,
  result: props.result,
  colors: chartColors(theme?.value),
  format: (v, short) => formatValue(v, props.widget.format ?? undefined, short),
  highlight: props.highlight?.value,
  height: size.value?.h || (props.widget.height ?? 4) * 80 - 40,
  width: size.value?.w,
}))

const raw = (name: string): Scalar => (built.value.names?.has(name) ? built.value.names.get(name)! : name)
function onPick(name: string) {
  if (name && name !== 'undefined') emit('pick', raw(name))
}
function onPoint(p: { name: string; series?: string; value: unknown; x: number; y: number }) {
  if (p.series === '__deps') return
  const series = p.series && !/^series\s*\d+$/i.test(p.series) && p.series !== '工作' ? p.series : undefined
  emit('point', { category: raw(p.name), series, value: Array.isArray(p.value) ? (p.value.length === 3 ? p.value[2] : undefined) : p.value, x: p.x, y: p.y })
}
</script>

<template>
  <div ref="box" class="comp">
    <div v-if="built.error" class="state muted">{{ built.error }}</div>
    <EChart v-else :option="built.option as any" @pick="onPick" @point="onPoint" />
  </div>
</template>

<style scoped>
.comp { display: flex; flex-direction: column; min-height: 0; min-width: 0; }
.comp > * { flex: 1; min-height: 0; }
.state { flex: 1; display: flex; align-items: center; justify-content: center; text-align: center; font-size: 12px; padding: 0 12px; }
</style>
