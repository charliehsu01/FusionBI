<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { useReportStore } from '@/stores/report'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult }>()
const report = useReportStore()
const search = ref('')

const values = computed<Scalar[]>(() => {
  const col = props.result.columns[0]?.name
  return col ? props.result.rows.map(r => r[col]) : []
})
const shown = computed(() => values.value.filter(v => !search.value || String(v).toLowerCase().includes(search.value.toLowerCase())))
const selected = computed(() => (props.widget.field ? report.slicers[props.widget.field] ?? [] : []))

function toggle(v: Scalar) {
  if (!props.widget.field) return
  const cur = selected.value
  report.setSlicer(props.widget.field, cur.includes(v) ? cur.filter(x => x !== v) : [...cur, v])
}

function clear() {
  if (props.widget.field) report.setSlicer(props.widget.field, [])
}
</script>

<template>
  <div class="slicer">
    <input v-if="values.length > 8" v-model="search" class="search" placeholder="搜尋" />
    <ul>
      <li v-for="v in shown" :key="String(v)" :class="{ on: selected.includes(v) }" @click="toggle(v)">
        <span class="box" />{{ v ?? '(空白)' }}
      </li>
    </ul>
    <button v-if="selected.length" class="clear" @click="clear">清除選取（{{ selected.length }}）</button>
  </div>
</template>

<style scoped>
.slicer { flex: 1; display: flex; flex-direction: column; min-height: 0; gap: 4px; }
.search { font-size: 12px; padding: 3px 6px; }
ul { list-style: none; margin: 0; padding: 0; overflow: auto; flex: 1; min-height: 0; }
li { display: flex; align-items: center; gap: 8px; padding: 3px 2px; font-size: 12px; cursor: pointer; border-radius: 2px; }
li:hover { background: #F3F2F1; }
.box { width: 12px; height: 12px; border: 1px solid #605E5C; border-radius: 2px; flex-shrink: 0; }
li.on .box { background: #252423; border-color: #252423; box-shadow: inset 0 0 0 2px #fff; }
.clear { align-self: flex-start; border: none; background: none; color: var(--accent); font-size: 11px; padding: 0; cursor: pointer; }
</style>
