<script setup lang="ts">
import { computed, ref } from 'vue'
import VisualHost from '@/components/visuals/VisualHost.vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import type { Scalar, WidgetSpec } from '@/api/types'

const report = useReportStore()
const focused = ref<WidgetSpec>()
const editable = computed(() => report.mode === 'edit')

function highlightFor(w: WidgetSpec): { value: Scalar } | undefined {
  return report.crossFilter?.widgetId === w.id ? { value: report.crossFilter.value } : undefined
}

function pick(w: WidgetSpec, v: Scalar) {
  if (w.field) report.toggleCrossFilter(w, v)
}

function select(w: WidgetSpec) {
  if (!editable.value) return
  report.selectedId = w.id
  if (report.pane !== 'copilot') report.pane = 'visualizations'
}
</script>

<template>
  <div class="canvas" @mousedown.self="report.selectedId = undefined">
    <div class="page" @mousedown.self="report.selectedId = undefined">
      <div v-if="report.runError" class="banner error">
        <Icon name="warning" /> <pre>{{ report.runError }}</pre>
      </div>
      <div v-for="d in report.result?.datasets.filter(d => d.error) ?? []" :key="d.name" class="banner error">
        <Icon name="warning" /> 資料集 <b>{{ d.name }}</b>（{{ d.source }} / {{ d.tool }}）取資料失敗：{{ d.error }}
      </div>

      <div v-if="report.page && report.page.widgets.length" class="grid">
        <VisualHost
          v-for="w in report.page.widgets"
          :key="w.id"
          :widget="w"
          :result="report.results[w.id]"
          :loading="report.running"
          :selected="report.selectedId === w.id"
          :editable="editable"
          :highlight="highlightFor(w)"
          :style="{ gridColumn: `span ${w.width}`, gridRow: `span ${w.height}` }"
          @select="select(w)"
          @pick="v => pick(w, v)"
          @remove="report.removeWidget(w.id)"
          @duplicate="report.duplicateWidget(w.id)"
          @focus="focused = w"
        />
      </div>

      <div v-else class="empty">
        <div class="empty-art"><Icon name="viz" :size="48" /></div>
        <h2>建立視覺效果</h2>
        <p>從右側「視覺效果」窗格選一種圖表，或請 Copilot 根據你的 MCP 資料來源幫你建立。</p>
        <div class="row">
          <button class="btn primary" @click="report.pane = 'copilot'"><Icon name="sparkle" /> 請 Copilot 建立</button>
          <button class="btn" @click="report.addWidget('bar')"><Icon name="plus" /> 新增視覺效果</button>
        </div>
      </div>
    </div>

    <Teleport to="body">
      <div v-if="focused" class="focus-overlay" @mousedown.self="focused = undefined">
        <div class="focus-box">
          <button class="btn back" @click="focused = undefined"><Icon name="left" /> 返回報表</button>
          <VisualHost :widget="focused" :result="report.results[focused.id]" :loading="report.running" class="focus-visual"
                      @pick="v => pick(focused!, v)" />
        </div>
      </div>
    </Teleport>
  </div>
</template>

<style scoped>
.canvas { flex: 1; overflow: auto; background: #EAEAEA; padding: 20px; min-width: 0; }
.page { background: #fff; min-height: calc(100% - 4px); max-width: 1400px; margin: 0 auto; padding: 14px; box-shadow: 0 2px 6px rgba(0, 0, 0, 0.12); box-sizing: border-box; display: flex; flex-direction: column; gap: 10px; }
.grid { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); grid-auto-rows: 70px; gap: 12px; }
@media (max-width: 1100px) { .grid > * { grid-column: span 12 !important; } }
.banner { display: flex; gap: 8px; align-items: flex-start; padding: 8px 12px; font-size: 12px; }
.banner pre { margin: 0; white-space: pre-wrap; font-family: inherit; }
.banner.error { background: #FDE7E9; color: #A4262C; }
.empty { margin: auto; text-align: center; color: var(--fg-2); max-width: 420px; padding: 60px 0; }
.empty-art { color: #C8C6C4; }
.empty h2 { color: var(--fg-1); font-size: 20px; font-weight: 600; margin: 12px 0 6px; }
.empty p { font-size: 13px; line-height: 1.6; }
.row { display: flex; gap: 8px; justify-content: center; margin-top: 16px; }
.focus-overlay { position: fixed; inset: 0; background: rgba(0, 0, 0, 0.35); z-index: 90; display: flex; padding: 32px; }
.focus-box { flex: 1; display: flex; flex-direction: column; gap: 8px; }
.back { align-self: flex-start; }
.focus-visual { flex: 1; }
</style>
