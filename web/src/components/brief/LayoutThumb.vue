<script setup lang="ts">
import { computed } from 'vue'
import type { LayoutSlot, ReportTheme } from '@/api/types'
import { gridRows } from '@/utils/layout'

/**
 * 版面風格的縮圖：用和報表一樣的 12 欄 CSS grid 排出每個位置，
 * 每個位置畫成該圖表類型的簡化示意（顏色用版面建議的主題）。
 */
const props = withDefaults(defineProps<{
  slots: LayoutSlot[]; theme?: ReportTheme | null; rowHeight?: number; gap?: number; showPurpose?: boolean
  /** 指定總高度（px）時自動算列高，讓不同版面的縮圖一樣高 */
  height?: number
}>(), {
  rowHeight: 9,
  gap: 3,
})

const rowPx = computed(() => {
  if (!props.height) return props.rowHeight
  const rows = Math.max(1, gridRows(props.slots))
  return Math.max(2, (props.height - props.gap * (rows + 1)) / rows)
})
const palette = computed(() => props.theme?.palette?.length ? props.theme.palette : ['#118DFF', '#12239E', '#E66C37', '#6B007B', '#E044A7', '#744EC2'])
const c = (i: number) => palette.value[i % palette.value.length]
const accent = computed(() => props.theme?.accent ?? palette.value[0])
const vars = computed(() => ({
  '--bg': props.theme?.background ?? '#F3F2F1',
  '--card': props.theme?.card ?? '#FFFFFF',
  '--text': props.theme?.text ?? '#252423',
  '--accent': accent.value,
  '--radius': `${Math.min(6, Math.round((props.theme?.radius ?? 4) / 2))}px`,
  '--row': `${rowPx.value}px`,
  '--gap': `${props.gap}px`,
}))
/** 每種類型的示意資料（固定值，讓縮圖每次都一樣） */
const bars = [0.55, 0.85, 0.4, 0.7, 0.95, 0.6]
const line = '0,30 15,22 30,26 45,14 60,18 75,8 90,12 100,4'
</script>

<template>
  <div class="thumb" :style="vars">
    <div v-for="(s, i) in slots" :key="i" class="slot" :class="s.type" :title="showPurpose ? s.purpose : undefined"
         :style="{ gridColumn: `span ${s.width}`, gridRow: `span ${s.height}` }">
      <!-- 標題列 / 分段標題 -->
      <template v-if="s.type === 'text'">
        <span class="text-bar" :class="{ header: i === 0 }" />
      </template>
      <template v-else-if="s.type === 'kpi'">
        <span class="kpi-label" />
        <span class="kpi-value" :style="{ background: c(i) }" />
      </template>
      <template v-else-if="s.type === 'pie' || s.type === 'donut'">
        <span class="pie" :class="{ donut: s.type === 'donut' }" :style="{ background: `conic-gradient(${c(0)} 0 50%, ${c(1)} 0 80%, ${c(2)} 0 100%)` }" />
      </template>
      <template v-else-if="s.type === 'slicer'">
        <span class="pill" /><span class="pill" /><span class="pill on" />
      </template>
      <svg v-else viewBox="0 0 100 36" preserveAspectRatio="none" class="art">
        <!-- 直條 -->
        <g v-if="s.type === 'bar'">
          <rect v-for="(b, k) in bars" :key="k" :x="6 + k * 16" :y="34 - b * 30" width="10" :height="b * 30" :fill="c(0)" rx="1" />
        </g>
        <!-- 橫條（排行） -->
        <g v-else-if="s.type === 'hbar'">
          <rect v-for="(b, k) in [0.95, 0.8, 0.62, 0.5, 0.36, 0.25]" :key="k" x="4" :y="3 + k * 5.6" :width="b * 90" height="3.6" :fill="c(k === 0 ? 1 : 0)" rx="1" />
        </g>
        <g v-else-if="s.type === 'stacked'">
          <g v-for="(b, k) in bars" :key="k">
            <rect :x="6 + k * 16" :y="34 - b * 30" width="10" :height="b * 14" :fill="c(1)" />
            <rect :x="6 + k * 16" :y="34 - b * 16" width="10" :height="b * 16" :fill="c(0)" />
          </g>
        </g>
        <g v-else-if="s.type === 'line'">
          <polyline :points="line" fill="none" :stroke="c(0)" stroke-width="2" vector-effect="non-scaling-stroke" />
          <polyline points="0,32 15,28 30,30 45,24 60,26 75,20 90,22 100,18" fill="none" :stroke="c(1)" stroke-width="1.5" vector-effect="non-scaling-stroke" />
        </g>
        <g v-else-if="s.type === 'area'">
          <polygon :points="line + ' 100,36 0,36'" :fill="c(0)" opacity="0.35" />
          <polyline :points="line" fill="none" :stroke="c(0)" stroke-width="2" vector-effect="non-scaling-stroke" />
        </g>
        <g v-else-if="s.type === 'scatter'">
          <circle v-for="(p, k) in [[12, 28], [22, 22], [30, 25], [42, 16], [55, 18], [63, 11], [75, 13], [86, 6]]" :key="k" :cx="p[0]" :cy="p[1]" r="2.2" :fill="c(k % 2)" />
        </g>
        <g v-else-if="s.type === 'heatmap'">
          <template v-for="y in 4" :key="y">
            <rect v-for="x in 8" :key="x" :x="2 + (x - 1) * 12" :y="2 + (y - 1) * 8.4" width="11" height="7.6" :fill="c(0)" :opacity="0.15 + (((x * 7 + y * 5) % 9) / 10)" />
          </template>
        </g>
        <g v-else-if="s.type === 'gantt'">
          <rect v-for="(g, k) in [[4, 30], [20, 34], [34, 26], [52, 30], [66, 28]]" :key="k" :x="g[0]" :y="3 + k * 6.6" :width="g[1]" height="4.4" :fill="c(k % 3)" rx="1" />
        </g>
        <g v-else-if="s.type === 'table'">
          <rect x="2" y="2" width="96" height="5" :fill="accent" opacity="0.25" />
          <rect v-for="k in 4" :key="k" x="2" :y="2 + k * 7.6" width="96" height="1" fill="#C8C6C4" />
        </g>
        <g v-else>
          <rect x="6" y="6" width="88" height="24" :fill="c(0)" opacity="0.2" />
        </g>
      </svg>
    </div>
  </div>
</template>

<style scoped>
.thumb { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); grid-auto-rows: var(--row); gap: var(--gap); padding: var(--gap); background: var(--bg); border-radius: 4px; }
.slot { background: var(--card); border-radius: var(--radius); box-shadow: 0 0 0 1px rgba(0, 0, 0, 0.06); display: flex; flex-direction: column; justify-content: center; padding: 2px 3px; overflow: hidden; min-width: 0; }
.slot.text { background: transparent; box-shadow: none; padding: 0; }
.text-bar { display: block; height: 100%; border-radius: var(--radius); background: var(--card); box-shadow: 0 0 0 1px rgba(0, 0, 0, 0.06); }
.text-bar.header { background: var(--accent); box-shadow: none; }
.kpi-label { display: block; height: 18%; width: 55%; background: #D2D0CE; border-radius: 1px; margin-bottom: 8%; }
.kpi-value { display: block; height: 30%; width: 70%; border-radius: 1px; }
.slicer { flex-direction: row; align-items: center; gap: 6%; }
.pill { flex: 1; height: 36%; border-radius: 6px; background: #E1DFDD; }
.pill.on { background: var(--accent); }
.art { width: 100%; height: 100%; display: block; }
.slot.pie, .slot.donut { align-items: center; }
.pie { display: block; height: 82%; aspect-ratio: 1; border-radius: 50%; }
.pie.donut { -webkit-mask: radial-gradient(circle, transparent 38%, #000 39%); mask: radial-gradient(circle, transparent 38%, #000 39%); }
</style>
