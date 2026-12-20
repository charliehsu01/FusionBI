<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useReportStore } from '@/stores/report'
import { errorMessage } from '@/api/client'
import { aggLabels, buildComponentSql } from '@/utils/sqlBuilder'
import type { Aggregate, RoleBinding, VisualComponentDef, VisualQuery, WidgetSpec } from '@/api/types'

/** 內建組件的欄位模式：依組件定義的角色逐一挑欄位，自動產生 SQL 與 roles。 */
const props = defineProps<{ widget: WidgetSpec; def: VisualComponentDef }>()
const report = useReportStore()
const columns = ref<string[]>([])
const error = ref<string>()
const loading = ref(false)

function ensureQuery(): VisualQuery {
  const w = props.widget
  if (!w.query) w.query = { table: report.tableNames[0] ?? '', measures: [], roles: {} }
  w.query.roles ??= {}
  return w.query
}
const q = ref<VisualQuery>(ensureQuery())
const binding = (role: string): RoleBinding => (q.value.roles![role] ??= { field: '' })

async function loadColumns() {
  if (!q.value.table) return
  loading.value = true
  error.value = undefined
  try { columns.value = await report.columnsOf(q.value.table) } catch (e) { error.value = errorMessage(e) } finally { loading.value = false }
}

/** 第一次選資料表時依欄位名稱先幫忙對應，使用者再調整 */
const hints: Record<string, RegExp | RegExp[]> = {
  task: /task|name|title|工作|任務|項目|名稱/i, start: /start|begin|開始|起/i, end: /end|finish|due|結束|截止|迄/i,
  group: /group|project|phase|owner|team|專案|階段|負責|部門/i, progress: /progress|percent|進度|完成率/i, status: /status|state|狀態/i,
  id: /^id$|code|代號|編號/i, dependsOn: /depend|predecessor|前置/i,
  value: [/amount|revenue|sales|金額|營收|銷售/i, /qty|quantity|count|數量|人數|price|cost/i],
  row: /region|area|category|channel|store|segment|product|地區|區域|類別|通路|門市|產品/i, column: /date|month|day|week|日期|月份|星期/i,
}
function autoMap() {
  if (Object.values(q.value.roles ?? {}).some(b => b.field)) return
  const used = new Set<string>()
  for (const r of props.def.roles) {
    // 代號欄位（product_id）通常不是想要的類別，排在後面才考慮
    const candidates = [...columns.value].sort((a, b) => Number(/(^|_)id$/i.test(a)) - Number(/(^|_)id$/i.test(b)))
    const patterns = ([] as RegExp[]).concat(hints[r.name] ?? [])
    let hit: string | undefined
    for (const re of patterns) if ((hit = candidates.find(c => !used.has(c) && re.test(c)))) break
    if (!hit) continue
    used.add(hit)
    // 日期欄位當分組時先用「月」，不然每天一格太多
    const grain = props.def.aggregates && !r.measure && /date|day|日期|time/i.test(hit) ? 'month' : null
    q.value.roles![r.name] = { field: hit, aggregate: r.measure ? 'sum' : null, dateGrain: grain }
  }
}

let timer: ReturnType<typeof setTimeout> | undefined
function apply() {
  const r = buildComponentSql(props.def, q.value)
  if (!r) return
  props.widget.sql = r.sql
  props.widget.roles = r.roles
  props.widget.x = undefined
  props.widget.y = undefined
  props.widget.series = undefined
  void report.run()
}
watch(() => [props.widget.id, JSON.stringify(q.value.roles), q.value.limit] as const,
  (now, before) => { if (now[0] === before[0]) { clearTimeout(timer); timer = setTimeout(apply, 350) } })
watch(() => props.widget.id, () => { clearTimeout(timer); q.value = ensureQuery(); void loadColumns() })
watch(() => q.value.table, async (t, old) => {
  if (old !== undefined && t !== old) q.value.roles = {}
  await loadColumns()
  autoMap()
})
onMounted(async () => { await loadColumns(); autoMap() })

const aggs = Object.keys(aggLabels) as Aggregate[]
const missing = computed(() => props.def.roles.filter(r => r.required && !q.value.roles?.[r.name]?.field).map(r => r.label))
</script>

<template>
  <div class="builder">
    <label class="field"><span>資料表</span>
      <select v-model="q.table"><option v-for="t in report.tableNames" :key="t" :value="t">{{ t }}</option></select>
    </label>
    <div v-if="loading" class="muted small"><span class="spinner sm" /> 讀取欄位…</div>
    <div v-if="error" class="err small">{{ error }}</div>

    <div v-for="r in def.roles" :key="r.name" class="role">
      <div class="role-head">
        <span>{{ r.label }}<b v-if="r.required" class="req">*</b></span>
        <span class="muted small">{{ r.help }}</span>
      </div>
      <div class="role-inputs" :class="{ agg: def.aggregates && r.measure, grain: def.aggregates && !r.measure && binding(r.name).field }">
        <select v-if="def.aggregates && r.measure" v-model="binding(r.name).aggregate">
          <option v-for="a in aggs" :key="a" :value="a">{{ aggLabels[a] }}</option>
        </select>
        <select v-model="binding(r.name).field">
          <option value="">{{ r.required ? '（請選擇）' : '（不使用）' }}</option>
          <option v-if="def.aggregates && r.measure" value="*">（所有列）</option>
          <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
        </select>
        <select v-if="def.aggregates && !r.measure && binding(r.name).field" v-model="binding(r.name).dateGrain" title="欄位是日期時可以分組">
          <option :value="null">不轉換</option><option value="day">日</option><option value="week">週</option>
          <option value="weekday">星期幾</option><option value="month">月</option><option value="quarter">季</option><option value="year">年</option>
        </select>
      </div>
    </div>

    <label class="field"><span>最多幾列</span><input v-model.number="q.limit" type="number" min="1" placeholder="全部" /></label>
    <div v-if="missing.length" class="summary small miss">還需要：{{ missing.join('、') }}</div>
    <div v-else class="muted small">變更會自動套用到圖表。</div>
  </div>
</template>

<style scoped>
.builder { display: flex; flex-direction: column; gap: 2px; }
.role { border-top: 1px solid var(--line); padding: 6px 0; }
.role-head { display: flex; flex-direction: column; gap: 1px; margin-bottom: 4px; font-size: 12px; font-weight: 600; }
.role-head .small { font-weight: 400; }
.req { color: var(--danger); margin-left: 2px; }
.role-inputs { display: grid; grid-template-columns: 1fr; gap: 4px; }
.role-inputs.agg { grid-template-columns: 84px 1fr; }
.role-inputs.grain { grid-template-columns: 1fr 84px; }
.role-inputs select { font-size: 12px; padding: 3px 4px; min-width: 0; }
.summary { background: #F3F2F1; padding: 6px 8px; margin-top: 6px; }
.miss { color: var(--danger); }
.err { color: var(--danger); white-space: pre-wrap; }
</style>
