<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Scalar, VisualResult, WidgetSpec, PointEvent, Row } from '@/api/types'
import { formatValue, guessFormat } from '@/utils/format'
import { buildTableModel, cellClass, cellInnerHtml, TABLE_CSS } from '@/visuals/table'

/** raw：顯示原始值（不加千分位、貨幣符號），給「檢視資料」核對資料用 */
const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar }; raw?: boolean }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()

// 表格樣式只需要載入一次
if (typeof document !== 'undefined' && !document.getElementById('fbt-css')) {
  const el = document.createElement('style')
  el.id = 'fbt-css'
  el.textContent = TABLE_CSS
  document.head.appendChild(el)
}

const sortCol = ref<string>()
const desc = ref(true)
const numeric = computed(() => new Set(props.result.columns.filter(c => c.type === 'number').map(c => c.name)))

function fmt(c: string, v: Scalar) {
  if (props.raw) return v === null || v === undefined ? '' : String(v)
  return formatValue(v, typeof v === 'number' ? guessFormat(c, props.widget.format) : undefined)
}

const model = computed(() => buildTableModel(props.widget, props.result, fmt, sortCol.value ? { column: sortCol.value, desc: desc.value } : undefined))

/** 表頭儲存格對應的資料欄（可排序的欄位）：只有一列表頭、或跨兩列的欄位、或第二列 */
function headKey(ri: number, ci: number): string | undefined {
  const m = model.value
  if (!m.sortable) return undefined
  if (m.head.length === 1) return m.sortKeys[ci]
  // 兩列表頭：依序找出每個儲存格對應第幾個資料欄
  let col = 0
  const top = m.head[0]!
  if (ri === 0) {
    for (let i = 0; i < ci; i++) col += top[i]!.rowspan === 2 ? 1 : (top[i]!.colspan ?? 1)
    return top[ci]!.rowspan === 2 ? m.sortKeys[col] : undefined
  }
  // 第二列：跳過跨兩列的欄位
  let seen = 0
  for (let i = 0; i < top.length; i++) {
    const t = top[i]!
    if (t.rowspan === 2) { col++; continue }
    const span = t.colspan ?? 1
    if (ci < seen + span) return m.sortKeys[col + (ci - seen)]
    seen += span
    col += span
  }
  return undefined
}

function sort(key: string | undefined) {
  if (!key) return
  if (sortCol.value === key) desc.value = !desc.value
  else { sortCol.value = key; desc.value = true }
}

const keyCol = computed(() => props.widget.field?.split('.').slice(1).join('.'))
const columns = computed(() => props.result.columns.map(c => c.name))

function rowClick(r?: Row) {
  if (!r || !props.widget.field) return
  const key = keyCol.value && keyCol.value in r ? keyCol.value : columns.value[0]!
  emit('pick', r[key] ?? null)
}

/** 表格列按右鍵：以第一個文字欄位當類別，整列當值 */
function rowPoint(r: Row | undefined, e: MouseEvent) {
  if (!r) return
  const key = columns.value.find(c => !numeric.value.has(c)) ?? columns.value[0]
  emit('point', { category: key ? r[key] : undefined, value: r, x: e.clientX, y: e.clientY })
}
</script>

<template>
  <div class="wrap">
    <div v-if="model.legend.length" class="fbt-legend">
      <span v-for="l in model.legend" :key="l.label + l.color"><i :style="{ background: l.color }" />{{ l.label }}</span>
    </div>
    <table class="fbt" :class="{ styled: model.styled, tr: model.transposed }">
      <thead>
        <tr v-for="(hr, ri) in model.head" :key="ri">
          <th
            v-for="(c, ci) in hr" :key="ci" :class="[cellClass(c), { sortable: !!headKey(ri, ci) }]"
            :rowspan="c.rowspan" :colspan="c.colspan && c.colspan > 1 ? c.colspan : undefined"
            @click="sort(headKey(ri, ci))"
          >
            {{ c.text }}<span v-if="headKey(ri, ci) && sortCol === headKey(ri, ci)" class="sort">{{ desc ? '▼' : '▲' }}</span>
          </th>
        </tr>
      </thead>
      <tbody>
        <tr
          v-for="(r, i) in model.body" :key="i" :class="{ band: r.band, clickable: !!widget.field && !!r.row }"
          @click="rowClick(r.row)" @contextmenu.prevent="e => rowPoint(r.row, e)"
        >
          <!-- eslint-disable-next-line vue/no-v-html -- cellInnerHtml 會跳脫文字，只產生固定的長條 / 燈號標記 -->
          <td v-for="(c, ci) in r.cells" :key="ci" :class="cellClass(c)" :rowspan="c.rowspan" :title="c.title" v-html="cellInnerHtml(c)" />
        </tr>
      </tbody>
      <tfoot v-if="model.foot">
        <tr><td v-for="(c, ci) in model.foot" :key="ci" :class="cellClass(c)">{{ c.text }}</td></tr>
      </tfoot>
    </table>
  </div>
</template>

<style scoped>
.wrap { flex: 1; overflow: auto; min-height: 0; }
th.sortable { cursor: pointer; }
.sort { font-size: 9px; margin-left: 4px; color: var(--rt-text-2, var(--fg-2)); }
tbody tr.clickable { cursor: pointer; }
tbody tr:hover td:not(.g) { background: var(--rt-line, #EDEBE9) !important; }
</style>
