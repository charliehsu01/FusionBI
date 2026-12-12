<script setup lang="ts">
import { computed } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import ChartVisual from './ChartVisual.vue'
import KpiVisual from './KpiVisual.vue'
import TableVisual from './TableVisual.vue'
import SlicerVisual from './SlicerVisual.vue'
import type { Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { download, toCsv } from '@/utils/format'

const props = defineProps<{
  widget: WidgetSpec
  result?: VisualResult
  loading?: boolean
  selected?: boolean
  editable?: boolean
  highlight?: { value: Scalar }
}>()

const emit = defineEmits<{
  select: []
  pick: [value: Scalar]
  remove: []
  duplicate: []
  focus: []
}>()

const isChart = computed(() => !['kpi', 'table', 'slicer'].includes(props.widget.type))

function exportCsv() {
  if (!props.result) return
  download(`${props.widget.title || props.widget.id}.csv`, toCsv(props.result.columns.map(c => c.name), props.result.rows))
}
</script>

<template>
  <section
    class="visual"
    :class="{ selected, editable, ['t-' + widget.type]: true }"
    @mousedown="emit('select')"
  >
    <header>
      <h3 :title="widget.title">{{ widget.title }}</h3>
      <div class="tools" @mousedown.stop>
        <span v-if="widget.field && isChart" class="hint" title="點選圖表中的項目可交叉篩選整份報表"><Icon name="filter" :size="12" /></span>
        <button class="btn-icon sm" title="焦點模式" @click="emit('focus')"><Icon name="focus" :size="14" /></button>
        <button class="btn-icon sm" title="匯出資料（CSV）" :disabled="!result?.rows.length" @click="exportCsv"><Icon name="download" :size="14" /></button>
        <template v-if="editable">
          <button class="btn-icon sm" title="複製" @click="emit('duplicate')"><Icon name="copy" :size="14" /></button>
          <button class="btn-icon sm" title="刪除" @click="emit('remove')"><Icon name="trash" :size="14" /></button>
        </template>
      </div>
    </header>

    <div class="content">
      <div v-if="!result" class="state">
        <span v-if="loading" class="spinner" />
        <span v-else class="muted">尚未執行</span>
      </div>
      <div v-else-if="result.error" class="state error">
        <ErrorHint :error="result.error" compact class="hint-box" />
      </div>
      <div v-else-if="!result.rows.length && widget.type !== 'kpi'" class="state muted">沒有資料</div>

      <KpiVisual v-else-if="widget.type === 'kpi'" :widget="widget" :result="result" />
      <TableVisual v-else-if="widget.type === 'table'" :widget="widget" :result="result" :highlight="highlight" @pick="v => emit('pick', v)" />
      <SlicerVisual v-else-if="widget.type === 'slicer'" :widget="widget" :result="result" />
      <ChartVisual v-else :widget="widget" :result="result" :highlight="highlight" class="chart" @pick="v => emit('pick', v)" />

      <div v-if="loading && result" class="busy" />
    </div>
    <footer v-if="result?.truncated" class="muted">僅顯示前 {{ result.rows.length.toLocaleString() }} 列</footer>
  </section>
</template>

<style scoped>
.visual {
  position: relative;
  background: #fff;
  border: 1px solid transparent;
  display: flex;
  flex-direction: column;
  padding: 8px 10px 8px;
  min-width: 0;
  min-height: 0;
  box-shadow: 0 1px 2px rgba(0, 0, 0, 0.08);
}
.visual.editable:hover { border-color: #C8C6C4; }
.visual.selected { border-color: #605E5C; box-shadow: 0 0 0 1px #605E5C, 0 1px 2px rgba(0, 0, 0, 0.08); }
header { display: flex; align-items: center; gap: 6px; min-height: 22px; }
h3 { margin: 0; font-size: 13px; font-weight: 600; color: #252423; flex: 1; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.tools { display: flex; align-items: center; gap: 0; opacity: 0; transition: opacity 0.12s; }
.visual:hover .tools, .visual.selected .tools { opacity: 1; }
.hint { color: var(--fg-3); display: flex; padding: 0 4px; }
.content { flex: 1; display: flex; flex-direction: column; min-height: 0; position: relative; margin-top: 4px; }
.chart { flex: 1; min-height: 0; }
.state { flex: 1; display: flex; align-items: center; justify-content: center; gap: 6px; font-size: 12px; }
.state.error { flex-direction: column; padding: 0 8px; align-items: stretch; justify-content: flex-start; overflow: auto; }
.hint-box { margin: 4px 0; }
.state code { font-size: 11px; white-space: pre-wrap; max-height: 100%; overflow: auto; text-align: left; }
.busy { position: absolute; inset: 0; background: rgba(255, 255, 255, 0.5); }
footer { font-size: 11px; margin-top: 2px; }
.t-kpi h3 { font-weight: 400; color: #605E5C; }
</style>
