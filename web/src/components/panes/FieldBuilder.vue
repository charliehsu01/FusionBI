<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import { errorMessage } from '@/api/client'
import { aggLabels, buildVisualSql } from '@/utils/sqlBuilder'
import type { Aggregate, VisualQuery, WidgetSpec } from '@/api/types'

/** 欄位模式：選資料表、類別、值與彙總方式，自動產生 SQL（不需要寫程式也不需要 AI）。 */
const props = defineProps<{ widget: WidgetSpec }>()
const report = useReportStore()
const columns = ref<string[]>([])
const error = ref<string>()
const loading = ref(false)

function ensureQuery(): VisualQuery {
  if (!props.widget.query) {
    props.widget.query = { table: report.tableNames[0] ?? '', dimension: null, measures: [], sort: null, limit: null, dateGrain: null, series: null }
  }
  return props.widget.query
}
const q = ref<VisualQuery>(ensureQuery())

async function loadColumns() {
  if (!q.value.table) return
  loading.value = true
  error.value = undefined
  try {
    columns.value = await report.columnsOf(q.value.table)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
/** 欄位一改就自動套用：SQL、X 軸、Y 軸同步寫進視覺效果 */
function scheduleApply() {
  clearTimeout(timer)
  timer = setTimeout(apply, 350)
}

function apply() {
  // 還沒選任何欄位時不覆寫（例如剛從 SQL 模式切過來）
  if (!q.value.table || (!q.value.dimension && !q.value.measures.length)) return
  const r = buildVisualSql(q.value)
  props.widget.sql = r.sql
  props.widget.x = r.x
  props.widget.y = r.y
  props.widget.series = r.series
  void report.run()
}

function addMeasure() {
  const numeric = columns.value.find(c => /amount|revenue|sales|qty|quantity|price|cost|金額|數量|營收|人數|數/i.test(c))
  q.value.measures.push({ field: numeric ?? '*', aggregate: numeric ? 'sum' : 'count', alias: '' })
}

watch(() => props.widget.id, () => { clearTimeout(timer); q.value = ensureQuery(); void loadColumns() })
// 換選其他視覺效果時不要套用（只有使用者改欄位才套用）
watch(() => [props.widget.id, q.value.dimension, q.value.dateGrain, q.value.series, q.value.sort, q.value.limit, JSON.stringify(q.value.measures)] as const,
  (now, before) => { if (now[0] === before[0]) scheduleApply() })
watch(() => q.value.table, () => { q.value.dimension = null; q.value.series = null; q.value.measures = []; void loadColumns() })
onMounted(loadColumns)

const aggs = Object.keys(aggLabels) as Aggregate[]
</script>

<template>
  <div class="builder">
    <label class="field"><span>資料表</span>
      <select v-model="q.table"><option v-for="t in report.tableNames" :key="t" :value="t">{{ t }}</option></select>
    </label>
    <div v-if="loading" class="muted small"><span class="spinner sm" /> 讀取欄位…</div>
    <div v-if="error" class="err small">{{ error }}</div>

    <template v-if="widget.type !== 'kpi' && widget.type !== 'slicer'">
      <label class="field"><span>X 軸（類別 / 分組）</span>
        <select v-model="q.dimension">
          <option :value="null">（請選擇 X 軸欄位）</option>
          <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
        </select>
      </label>
      <label v-if="q.dimension" class="field"><span>日期分組（類別是日期時）</span>
        <select v-model="q.dateGrain">
          <option :value="null">不轉換</option><option value="day">日</option><option value="month">月</option>
          <option value="quarter">季</option><option value="year">年</option>
        </select>
      </label>
      <label v-if="q.dimension && !['pie', 'donut', 'table'].includes(widget.type)" class="field"><span>圖例（拆成多系列）</span>
        <select v-model="q.series">
          <option :value="null">（無）</option>
          <option v-for="c in columns.filter(c => c !== q.dimension)" :key="c" :value="c">{{ c }}</option>
        </select>
      </label>
    </template>

    <div class="field">
      <span>{{ widget.type === 'kpi' ? '數值' : 'Y 軸（值）' }}</span>
      <div v-if="!q.measures.length" class="muted small">按「新增值」選要彙總的數值欄位，例如 加總 amount。</div>
      <div v-for="(m, i) in q.measures" :key="i" class="measure">
        <select v-model="m.aggregate"><option v-for="a in aggs" :key="a" :value="a">{{ aggLabels[a] }}</option></select>
        <select v-model="m.field">
          <option value="*">（所有列）</option>
          <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
        </select>
        <input v-model="m.alias" placeholder="名稱（選填）" />
        <button class="btn-icon sm" @click="q.measures.splice(i, 1)"><Icon name="close" :size="12" /></button>
      </div>
      <button class="btn sm" :disabled="!columns.length" @click="addMeasure"><Icon name="plus" :size="12" /> 新增值</button>
    </div>

    <div class="grid2">
      <label class="field"><span>排序</span>
        <select v-model="q.sort">
          <option :value="null">自動</option><option value="value_desc">值 由大到小</option>
          <option value="value_asc">值 由小到大</option><option value="dimension">依類別</option>
        </select>
      </label>
      <label class="field"><span>前 N 筆</span><input v-model.number="q.limit" type="number" min="1" placeholder="全部" /></label>
    </div>

    <div class="summary small">
      <span :class="{ miss: widget.type !== 'kpi' && !widget.x }">X：<b>{{ widget.type === 'kpi' ? '—' : widget.x || '未設定' }}</b></span>
      <span :class="{ miss: !widget.y?.length }">Y：<b>{{ widget.y?.join('、') || '未設定' }}</b></span>
      <span v-if="widget.series">圖例：<b>{{ widget.series }}</b></span>
    </div>
    <div class="muted small">變更會自動套用到圖表。</div>
  </div>
</template>

<style scoped>
.builder { display: flex; flex-direction: column; gap: 2px; }
.measure { display: grid; grid-template-columns: 72px 1fr 1fr 20px; gap: 4px; margin-bottom: 4px; }
.measure select, .measure input { font-size: 11px; padding: 3px 4px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.summary { display: flex; flex-wrap: wrap; gap: 4px 12px; background: #F3F2F1; padding: 6px 8px; margin-top: 6px; }
.summary .miss { color: var(--danger); }
.err { color: var(--danger); white-space: pre-wrap; }
</style>
