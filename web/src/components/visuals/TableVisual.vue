<script setup lang="ts">
import { computed, ref } from 'vue'
import type { Scalar, VisualResult, WidgetSpec, PointEvent } from '@/api/types'
import { formatValue, guessFormat } from '@/utils/format'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult; highlight?: { value: Scalar } }>()
const emit = defineEmits<{ pick: [value: Scalar]; point: [p: PointEvent] }>()

const columns = computed(() => props.result.columns.map(c => c.name))
const numeric = computed(() => new Set(props.result.columns.filter(c => c.type === 'number').map(c => c.name)))
const sortCol = ref<string>()
const desc = ref(true)

const rows = computed(() => {
  if (!sortCol.value) return props.result.rows
  const c = sortCol.value
  const dir = desc.value ? -1 : 1
  return [...props.result.rows].sort((a, b) => {
    const va = a[c], vb = b[c]
    if (va === vb) return 0
    if (va === null || va === undefined) return 1
    if (vb === null || vb === undefined) return -1
    return (va > vb ? 1 : -1) * dir
  })
})

const totals = computed(() => {
  const t: Record<string, number> = {}
  for (const c of numeric.value) {
    if (/率|rate|ratio|id$|_id|編號/i.test(c)) continue
    t[c] = props.result.rows.reduce((s, r) => s + (typeof r[c] === 'number' ? (r[c] as number) : 0), 0)
  }
  return t
})

const keyCol = computed(() => props.widget.field?.split('.').slice(1).join('.'))

function sort(c: string) {
  if (sortCol.value === c) desc.value = !desc.value
  else { sortCol.value = c; desc.value = true }
}

function cell(c: string, v: Scalar) {
  return formatValue(v, typeof v === 'number' ? guessFormat(c, props.widget.format) : undefined)
}

function rowClick(r: Record<string, Scalar>) {
  const key = keyCol.value && keyCol.value in r ? keyCol.value : columns.value[0]
  if (props.widget.field) emit('pick', r[key])
}

/** 表格列按右鍵：以第一個文字欄位當類別，整列當值 */
function rowPoint(r: Record<string, Scalar>, e: MouseEvent) {
  const key = columns.value.find(c => !numeric.value.has(c)) ?? columns.value[0]
  emit('point', { category: key ? r[key] : undefined, value: r, x: e.clientX, y: e.clientY })
}
</script>

<template>
  <div class="wrap">
    <table>
      <thead>
        <tr>
          <th v-for="c in columns" :key="c" :class="{ num: numeric.has(c) }" @click="sort(c)">
            {{ c }}<span class="sort" v-if="sortCol === c">{{ desc ? '▼' : '▲' }}</span>
          </th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(r, i) in rows" :key="i" :class="{ clickable: !!widget.field }" @click="rowClick(r)" @contextmenu.prevent="e => rowPoint(r, e)">
          <td v-for="c in columns" :key="c" :class="{ num: numeric.has(c) }">{{ cell(c, r[c]) }}</td>
        </tr>
      </tbody>
      <tfoot v-if="Object.keys(totals).length && rows.length > 1">
        <tr>
          <td v-for="(c, i) in columns" :key="c" :class="{ num: numeric.has(c) }">
            {{ i === 0 ? '總計' : c in totals ? cell(c, totals[c]) : '' }}
          </td>
        </tr>
      </tfoot>
    </table>
  </div>
</template>

<style scoped>
.wrap { flex: 1; overflow: auto; min-height: 0; }
table { width: 100%; border-collapse: collapse; font-size: 12px; }
th { position: sticky; top: 0; background: var(--rt-card, #fff); text-align: left; font-weight: 600; padding: 6px 8px; border-bottom: 1px solid var(--rt-line, #C8C6C4); cursor: pointer; white-space: nowrap; user-select: none; }
.sort { font-size: 9px; margin-left: 4px; color: var(--rt-text-2, var(--fg-2)); }
td { padding: 5px 8px; border-bottom: 1px solid var(--rt-line-2, #F3F2F1); white-space: nowrap; }
.num { text-align: right; font-variant-numeric: tabular-nums; }
tbody tr:nth-child(even) { background: var(--rt-line-2, #FAF9F8); }
tbody tr.clickable { cursor: pointer; }
tbody tr:hover { background: var(--rt-line, #EDEBE9); }
tfoot td { position: sticky; bottom: 0; background: var(--rt-card, #fff); font-weight: 600; border-top: 1px solid var(--rt-line, #C8C6C4); }
</style>
