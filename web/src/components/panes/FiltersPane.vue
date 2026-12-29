<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted } from 'vue'
import Icon from '@/components/common/Icon.vue'
import FilterEditor from './FilterEditor.vue'
import { useReportStore } from '@/stores/report'

const report = useReportStore()
const editable = computed(() => report.mode === 'edit')

onMounted(() => void report.loadDatasetFields())

const active = computed(() => {
  const list: { label: string; values: string; clear: () => void }[] = []
  for (const [field, values] of Object.entries(report.slicers)) {
    if (values.length) list.push({ label: field, values: values.join('、'), clear: () => report.setSlicer(field, []) })
  }
  if (report.crossFilter) {
    const cf = report.crossFilter
    list.push({
      label: cf.field + tr('（交叉篩選）'),
      values: String(cf.value),
      clear: () => { report.crossFilter = undefined; void report.run() },
    })
  }
  return list
})

function addFilter() {
  report.spec?.filters.push({ field: '', operator: 'in', values: [] })
}

function removeFilter(i: number) {
  report.spec?.filters.splice(i, 1)
  void report.run()
}
</script>

<template>
  <div class="pane">
    <div class="pane-head">
      <h2>{{ tr('篩選') }}</h2>
      <button class="btn-icon" :title="tr('關閉')" @click="report.showFilters = false"><Icon name="right" /></button>
    </div>
    <div class="pane-body">
      <section v-if="report.spec?.parameters.length" class="section">
        <h3>{{ tr('參數') }}</h3>
        <label v-for="p in report.spec.parameters" :key="p.name" class="field">
          <span>{{ p.label ?? p.name }}</span>
          <input v-model="report.params[p.name]" :type="p.type === 'date' ? 'date' : p.type === 'number' ? 'number' : 'text'" @keydown.enter="report.run()" />
        </label>
        <button class="btn primary sm" :disabled="report.running" @click="report.run()">{{ tr('套用') }}</button>
      </section>

      <section class="section">
        <h3>{{ tr('作用中的篩選') }} <button v-if="active.length" class="link" @click="report.clearFilters()">{{ tr('全部清除') }}</button></h3>
        <div v-if="!active.length" class="muted small">{{ tr('點選圖表中的項目或使用交叉分析篩選器，就會出現在這裡。') }}</div>
        <div v-for="a in active" :key="a.label" class="card">
          <div class="card-head">
            <b>{{ a.label }}</b>
            <button class="btn-icon sm" :title="tr('清除')" @click="a.clear()"><Icon name="close" :size="12" /></button>
          </div>
          <div class="small">{{ a.values }}</div>
        </div>
      </section>

      <section class="section">
        <h3>{{ tr('此報表上的篩選') }}</h3>
        <FilterEditor v-for="(f, i) in report.spec?.filters ?? []" :key="i" :filter="f" :editable="editable" @remove="removeFilter(i)" />
        <div v-if="editable" class="row">
          <button class="btn sm" @click="addFilter"><Icon name="plus" :size="12" /> {{ tr('新增篩選') }}</button>
          <button v-if="report.spec?.filters.length" class="btn sm primary" @click="report.run()">{{ tr('套用篩選') }}</button>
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
