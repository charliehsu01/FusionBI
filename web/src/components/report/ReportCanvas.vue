<script setup lang="ts">
import { toCss } from '@/utils/uiScale'
import { tr } from '@/i18n'
import { computed, provide, ref, watch } from 'vue'
import VisualHost from '@/components/visuals/VisualHost.vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import { useReportStore } from '@/stores/report'
import type { PointEvent, Scalar, WidgetSpec } from '@/api/types'
import { THEME_KEY, themeVars } from '@/utils/theme'

const report = useReportStore()

// 報表主題：CSS 變數放在畫面最外層（含放大檢視），圖表透過 inject 取得配色
const theme = computed(() => report.spec?.theme ?? undefined)
provide(THEME_KEY, theme)
const themeStyle = computed(() => themeVars(theme.value))
const focused = ref<WidgetSpec>()
const editable = computed(() => report.mode === 'edit')

function highlightFor(w: WidgetSpec): { value: Scalar } | undefined {
  return report.crossFilter?.widgetId === w.id ? { value: report.crossFilter.value } : undefined
}

function pick(w: WidgetSpec, v: Scalar) {
  if (w.field) report.toggleCrossFilter(w, v)
}

// ── 拖拉調整大小 / 拖曳移動（12 欄格線，列高 70px，間距 12px） ──
const grid = ref<HTMLDivElement>()
const ROW = 70

// AI 產生完成：視覺效果依序淡入（像一張一張畫上去）
const revealing = ref(false)
let revealTimer: number | undefined
watch(() => report.revealSeq, () => {
  window.clearTimeout(revealTimer)
  revealing.value = false
  requestAnimationFrame(() => {
    revealing.value = true
    const n = report.page?.widgets.length ?? 0
    revealTimer = window.setTimeout(() => { revealing.value = false }, n * 110 + 700)
  })
})
/** 格線間距（精緻風格 16px、經典 12px；從畫面讀實際值） */
const gap = () => (grid.value ? parseFloat(getComputedStyle(grid.value).rowGap) : NaN) || 16
const MAX_H = 12
const resizing = ref<{ id: string; w: number; h: number }>()
const moving = ref<string>()

function steps() {
  const width = grid.value?.clientWidth ?? 1200
  const g = gap()
  return { col: (width - g * 11) / 12 + g, row: ROW + g }
}

function track(move: (ev: PointerEvent) => void, done: () => void) {
  const up = () => {
    window.removeEventListener('pointermove', move)
    window.removeEventListener('pointerup', up)
    done()
  }
  window.addEventListener('pointermove', move)
  window.addEventListener('pointerup', up)
}

function startResize(e: PointerEvent, w: WidgetSpec, dir: 'x' | 'y' | 'xy') {
  if (!editable.value) return
  e.preventDefault()
  e.stopPropagation()
  select(w)
  const { col, row } = steps()
  const x0 = e.clientX, y0 = e.clientY, w0 = w.width, h0 = w.height
  resizing.value = { id: w.id, w: w0, h: h0 }
  track(ev => {
    if (dir !== 'y') w.width = Math.min(12, Math.max(1, Math.round(w0 + toCss(ev.clientX - x0) / col)))
    if (dir !== 'x') w.height = Math.min(MAX_H, Math.max(1, Math.round(h0 + toCss(ev.clientY - y0) / row)))
    resizing.value = { id: w.id, w: w.width, h: w.height }
  }, () => { resizing.value = undefined })
}

/** 按住視覺效果的標題列拖曳換位置：拖到另一個視覺效果上，就插到它的位置 */
function startMove(e: PointerEvent, w: WidgetSpec) {
  if (!editable.value || e.button !== 0) return
  const t = e.target as HTMLElement
  if (!t.closest('header') || t.closest('.tools')) return
  const x0 = e.clientX, y0 = e.clientY
  track(ev => {
    if (!moving.value && Math.hypot(ev.clientX - x0, ev.clientY - y0) < 6) return
    moving.value = w.id
    const targetId = document.elementFromPoint(ev.clientX, ev.clientY)?.closest<HTMLElement>('.cell')?.dataset.id
    const list = report.page?.widgets
    if (!list || !targetId || targetId === w.id) return
    const from = list.findIndex(x => x.id === w.id)
    const to = list.findIndex(x => x.id === targetId)
    if (from >= 0 && to >= 0) list.splice(to, 0, ...list.splice(from, 1))
  }, () => { moving.value = undefined })
}

// ── 問 Copilot：整張圖、資料點，或反白的文字 ──
function ask(w: WidgetSpec, p?: PointEvent) {
  report.askCopilot({
    visualIds: [w.id],
    point: p ? { visualId: w.id, category: p.category, series: p.series, value: p.value } : undefined,
  })
}

/** 反白文字後出現的「問 Copilot」按鈕 */
const selection = ref<{ text: string; visualId?: string; x: number; y: number }>()
function onMouseUp() {
  // 等瀏覽器完成選取
  setTimeout(() => {
    const sel = window.getSelection()
    const text = sel?.toString().replace(/\s+/g, ' ').trim() ?? ''
    if (!sel || !text || text.length > 500 || !sel.rangeCount) { selection.value = undefined; return }
    const node = sel.anchorNode instanceof Element ? sel.anchorNode : sel.anchorNode?.parentElement
    if (!node?.closest('.canvas')) { selection.value = undefined; return }
    const rect = sel.getRangeAt(0).getBoundingClientRect()
    selection.value = { text, visualId: node.closest<HTMLElement>('[data-widget-id]')?.dataset.widgetId, x: toCss(rect.right), y: toCss(rect.bottom) }
  })
}
function askSelection() {
  const s = selection.value
  if (!s) return
  report.askCopilot({ visualIds: s.visualId ? [s.visualId] : [], text: s.text })
  selection.value = undefined
  window.getSelection()?.removeAllRanges()
}

function select(w: WidgetSpec) {
  if (!editable.value) return
  report.selectedId = w.id
  if (report.pane !== 'copilot') report.pane = 'visualizations'
}
</script>

<template>
  <div class="canvas" :class="{ themed: !!theme }" :style="themeStyle" @mousedown.self="report.selectedId = undefined" @mouseup="onMouseUp" @scroll="selection = undefined">
    <Teleport to="body">
      <button v-if="selection" class="ask-selection" :style="{ left: selection.x + 'px', top: selection.y + 6 + 'px' }"
              @mousedown.prevent @click="askSelection"><Icon name="sparkle" :size="13" /> {{ tr('問 Copilot') }}</button>
    </Teleport>
    <div class="page" @mousedown.self="report.selectedId = undefined">
      <ErrorHint v-if="report.runError" :error="report.runError" />
      <ErrorHint v-for="d in report.result?.datasets.filter(d => d.error) ?? []" :key="d.name"
                 :error="tr('資料集「{0}」取資料失敗：{1}', d.name, d.error)" />

      <div v-if="report.page && report.page.widgets.length" ref="grid" class="grid" :class="{ busy: resizing || moving }">
        <div
          v-for="(w, i) in report.page.widgets"
          :key="w.id"
          class="cell"
          :class="{ editable, moving: moving === w.id, resizing: resizing?.id === w.id, reveal: revealing }"
          :data-id="w.id"
          :style="{ gridColumn: `span ${w.width}`, gridRow: `span ${w.height}`, animationDelay: revealing ? `${i * 110}ms` : undefined }"
          @pointerdown="startMove($event, w)"
        >
          <VisualHost
            class="fill"
            :widget="w"
            :result="report.results[w.id]"
            :loading="report.running"
            :selected="report.selectedId === w.id"
            :editable="editable"
            :highlight="highlightFor(w)"
            @select="select(w)"
            @pick="v => pick(w, v)"
            @remove="report.removeWidget(w.id)"
            @duplicate="report.duplicateWidget(w.id)"
            @focus="focused = w"
            :askable="true"
            @ask="p => ask(w, p)"
          />
          <template v-if="editable">
            <div class="rh rh-x" :title="tr('拖拉調整寬度')" @pointerdown="startResize($event, w, 'x')" />
            <div class="rh rh-y" :title="tr('拖拉調整高度')" @pointerdown="startResize($event, w, 'y')" />
            <div class="rh rh-xy" :title="tr('拖拉調整大小')" @pointerdown="startResize($event, w, 'xy')" />
            <div v-if="resizing?.id === w.id" class="size-badge">{{ tr('{0} 欄 × {1} 列', resizing.w, resizing.h) }}</div>
          </template>
        </div>
      </div>

      <div v-else-if="!report.spec?.datasets.length" class="empty">
        <div class="empty-art"><Icon name="database" :size="48" /></div>
        <h2>{{ tr('先加入資料') }}</h2>
        <p>{{ tr('從既有的 MCP 資料來源（Google Toolbox、Tableau、政府開放資料…）挑選要放進這份報表的資料集。') }}</p>
        <div class="row">
          <button class="btn primary" :disabled="report.mode === 'read'" @click="report.showAddData = true"><Icon name="plus" /> {{ tr('加入資料集') }}</button>
        </div>
      </div>
      <div v-else class="empty">
        <div class="empty-art"><Icon name="viz" :size="48" /></div>
        <h2>{{ tr('建立視覺效果') }}</h2>
        <p>{{ tr('從右側「視覺效果」窗格選一種圖表，或請 Copilot 根據你的 MCP 資料來源幫你建立。') }}</p>
        <div class="row">
          <button class="btn primary" @click="report.startBrief()"><Icon name="sparkle" /> {{ tr('請 Copilot 建立') }}</button>
          <button class="btn" @click="report.addWidget('bar')"><Icon name="plus" /> {{ tr('新增視覺效果') }}</button>
        </div>
      </div>
    </div>

    <Teleport to="body">
      <div v-if="focused" class="focus-overlay" :style="themeStyle" @mousedown.self="focused = undefined">
        <div class="focus-box">
          <button class="btn back" @click="focused = undefined"><Icon name="left" /> {{ tr('返回報表') }}</button>
          <VisualHost :widget="focused" :result="report.results[focused.id]" :loading="report.running" class="focus-visual"
                      :askable="true" @ask="p => { ask(focused!, p); focused = undefined }"
                      @pick="v => pick(focused!, v)" />
        </div>
      </div>
    </Teleport>
  </div>
</template>

<style scoped>
.canvas { flex: 1; overflow: auto; background: #EAEAEA; padding: 20px; min-width: 0; }
.page { background: var(--rt-bg, #F4F6FA); color: var(--rt-text, inherit); min-height: calc(100% - 4px); max-width: 1400px; margin: 0 auto; padding: var(--rt-page-pad, 20px); box-shadow: 0 2px 6px rgba(0, 0, 0, 0.12); box-sizing: border-box; display: flex; flex-direction: column; gap: 10px; }
.grid { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); grid-auto-rows: 70px; gap: var(--rt-gap, 16px); }
@media (max-width: 1100px) { .grid > * { grid-column: span 12 !important; } }
.cell { position: relative; min-width: 0; min-height: 0; display: flex; }
.cell.reveal { animation: reveal-up 0.55s cubic-bezier(0.2, 0.7, 0.2, 1) both; }
@keyframes reveal-up {
  from { opacity: 0; transform: translateY(14px) scale(0.985); }
  to { opacity: 1; transform: none; }
}
@media (prefers-reduced-motion: reduce) { .cell.reveal { animation: none; } }
.fill { flex: 1; min-width: 0; }
.cell.editable :deep(header) { cursor: grab; }
.cell.moving { opacity: 0.45; }
.grid.busy { user-select: none; cursor: grabbing; }
.grid.busy .cell :deep(.content) { pointer-events: none; }
.cell.resizing { outline: 2px dashed #F2C811; outline-offset: 2px; }
.rh { position: absolute; z-index: 3; }
.rh-x { top: 8px; bottom: 8px; right: -7px; width: 10px; cursor: ew-resize; }
.rh-y { left: 8px; right: 8px; bottom: -7px; height: 10px; cursor: ns-resize; }
.rh-xy { right: -6px; bottom: -6px; width: 14px; height: 14px; cursor: nwse-resize; }
.rh::after { content: ''; position: absolute; opacity: 0; transition: opacity .12s; }
.rh-x::after { top: 50%; left: 3px; width: 4px; height: 28px; transform: translateY(-50%); background: #605E5C; border-radius: 2px; }
.rh-y::after { left: 50%; top: 3px; height: 4px; width: 28px; transform: translateX(-50%); background: #605E5C; border-radius: 2px; }
.rh-xy::after { right: 4px; bottom: 4px; width: 8px; height: 8px; border-right: 2px solid #605E5C; border-bottom: 2px solid #605E5C; }
.cell:hover .rh::after, .cell.resizing .rh::after { opacity: 1; }
.size-badge { position: absolute; right: 10px; bottom: 10px; z-index: 4; background: #252423; color: #fff; font-size: 12px; padding: 3px 8px; border-radius: 3px; pointer-events: none; }
.banner { display: flex; gap: 8px; align-items: flex-start; padding: 8px 12px; font-size: 12px; }
.banner pre { margin: 0; white-space: pre-wrap; font-family: inherit; }
.banner.error { background: #FDE7E9; color: #A4262C; }
.empty { margin: auto; text-align: center; color: var(--fg-2); max-width: 420px; padding: 60px 0; }
.empty-art { color: #C8C6C4; }
.empty h2 { color: var(--fg-1); font-size: 20px; font-weight: 600; margin: 12px 0 6px; }
.empty p { font-size: 13px; line-height: 1.6; }
.row { display: flex; gap: 8px; justify-content: center; margin-top: 16px; }
.focus-overlay { position: fixed; inset: 0; background: rgba(0, 0, 0, 0.35); z-index: 90; display: flex; padding: 32px; }
.focus-box { background: var(--rt-bg, #fff); flex: 1; display: flex; flex-direction: column; gap: 8px; }
.back { align-self: flex-start; }
.focus-visual { flex: 1; }
</style>
<style>
.ask-selection { position: fixed; z-index: 200; display: flex; align-items: center; gap: 5px; padding: 4px 10px; border: 1px solid #C8B6E2; background: #fff; color: #5C2E91; font: inherit; font-size: 12px; cursor: pointer; box-shadow: 0 4px 12px rgba(0,0,0,.15); border-radius: 3px; }
.ask-selection:hover { background: #F7F4FB; }
</style>
