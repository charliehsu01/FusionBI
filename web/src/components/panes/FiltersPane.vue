<script setup lang="ts">
import { computed } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { datasetColumns } from '@/utils/catalog'
import type { FilterOperator, FilterSpec, Scalar } from '@/api/types'

const report = useReportStore()
const app = useAppStore()
const editable = computed(() => report.mode === 'edit')

const fieldOptions = computed(() =>
  (report.spec?.datasets ?? []).flatMap(ds => datasetColumns(app.catalog, ds).map(c => `${ds.name}.${c}`)))

const active = computed(() => {
  const list: { label: string; values: string; clear: () => void }[] = []
  for (const [field, values] of Object.entries(report.slicers)) {
    if (values.length) list.push({ label: field, values: values.join('、'), clear: () => report.setSlicer(field, []) })
  }
  if (report.crossFilter) {
    const cf = report.crossFilter
    list.push({
      label: cf.field + '（交叉篩選）',
      values: String(cf.value),
      clear: () => { report.crossFilter = undefined; void report.run() },
    })
  }
  return list
})

const opLabels: Record<FilterOperator, string> = {
  in: '等於任一', notIn: '不等於', between: '介於', gte: '大於等於', lte: '小於等於', contains: '包含',
}

function addFilter() {
  report.spec?.filters.push({ field: fieldOptions.value[0] ?? '', operator: 'in', values: [] })
}

function setValues(f: FilterSpec, text: string) {
  f.values = text.split(',').map(s => s.trim()).filter(Boolean).map<Scalar>(s => (s !== '' && !isNaN(Number(s)) ? Number(s) : s))
}

function removeFilter(i: number) {
  report.spec?.filters.splice(i, 1)
  void report.run()
}
</script>

<template>
  <div class="pane">
    <div class="pane-head">
      <h2>篩選</h2>
      <button class="btn-icon" title="關閉" @click="report.showFilters = false"><Icon name="right" /></button>
    </div>
    <div class="pane-body">
      <section v-if="report.spec?.parameters.length" class="section">
        <h3>參數</h3>
        <label v-for="p in report.spec.parameters" :key="p.name" class="field">
          <span>{{ p.label ?? p.name }}</span>
          <input v-model="report.params[p.name]" :type="p.type === 'date' ? 'date' : p.type === 'number' ? 'number' : 'text'" @keydown.enter="report.run()" />
        </label>
        <button class="btn primary sm" :disabled="report.running" @click="report.run()">套用</button>
      </section>

      <section class="section">
        <h3>作用中的篩選 <button v-if="active.length" class="link" @click="report.clearFilters()">全部清除</button></h3>
        <div v-if="!active.length" class="muted small">點選圖表中的項目或使用交叉分析篩選器，就會出現在這裡。</div>
        <div v-for="a in active" :key="a.label" class="card">
          <div class="card-head">
            <b>{{ a.label }}</b>
            <button class="btn-icon sm" title="清除" @click="a.clear()"><Icon name="close" :size="12" /></button>
          </div>
          <div class="small">{{ a.values }}</div>
        </div>
      </section>

      <section class="section">
        <h3>此報表上的篩選</h3>
        <div v-for="(f, i) in report.spec?.filters ?? []" :key="i" class="card">
          <div class="card-head">
            <input v-model="f.field" list="filter-fields" class="grow" :disabled="!editable" placeholder="dataset.欄位" />
            <button v-if="editable" class="btn-icon sm" title="移除" @click="removeFilter(i)"><Icon name="close" :size="12" /></button>
          </div>
          <select v-model="f.operator" :disabled="!editable">
            <option v-for="(label, op) in opLabels" :key="op" :value="op">{{ label }}</option>
          </select>
          <input :value="f.values.join(', ')" :disabled="!editable" placeholder="值，以逗號分隔" @change="e => setValues(f, (e.target as HTMLInputElement).value)" />
        </div>
        <datalist id="filter-fields"><option v-for="o in fieldOptions" :key="o" :value="o" /></datalist>
        <div v-if="editable" class="row">
          <button class="btn sm" @click="addFilter"><Icon name="plus" :size="12" /> 新增篩選</button>
          <button v-if="report.spec?.filters.length" class="btn sm" @click="report.run()">套用</button>
        </div>
      </section>
    </div>
  </div>
</template>

<style scoped>
.card { border: 1px solid var(--line); background: #fff; padding: 8px; display: flex; flex-direction: column; gap: 6px; margin-bottom: 6px; font-size: 12px; }
.card-head { display: flex; align-items: center; gap: 4px; justify-content: space-between; }
.grow { flex: 1; min-width: 0; }
.row { display: flex; gap: 6px; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; font-size: 11px; float: right; }
</style>
