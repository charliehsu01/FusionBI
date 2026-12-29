<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import { api, errorMessage } from '@/api/client'
import type { CatalogDataset, Json, VisualResult, WidgetSpec } from '@/api/types'

/**
 * Tableau 查詢建構器：從一個已發佈資料來源挑維度、量值（彙總）、日期粒度與篩選，
 * 產生 query-datasource 的參數。同一個資料來源可以拆成好幾個資料集（例如「各區月營收」「客戶清單」）。
 */
const props = defineProps<{ dataset: CatalogDataset; takenNames: string[] }>()
const emit = defineEmits<{ add: [entry: { name: string; label: string; args: Record<string, Json> }] }>()

interface FieldRow {
  caption: string
  type?: string
  measure: boolean
  isDate: boolean
  include: boolean
  agg: string
  grain: string
  alias: string
  description?: string
}

const aggs = [
  { v: 'SUM', t: tr('加總') }, { v: 'AVG', t: tr('平均') }, { v: 'MIN', t: tr('最小') }, { v: 'MAX', t: tr('最大') },
  { v: 'COUNT', t: tr('計數') }, { v: 'COUNTD', t: tr('相異計數') },
]
const grains = [
  { v: '', t: tr('原始日期') }, { v: 'TRUNC_YEAR', t: tr('年') }, { v: 'TRUNC_QUARTER', t: tr('季') },
  { v: 'TRUNC_MONTH', t: tr('月') }, { v: 'TRUNC_WEEK', t: tr('週') }, { v: 'TRUNC_DAY', t: tr('日') },
]

/** 英數欄位名轉成好寫 SQL 的別名；中文名稱維持原樣（DuckDB 用雙引號即可） */
function slug(s: string) {
  const a = s.toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '')
  return /^[a-z_]/.test(a) ? a : a ? 'f_' + a : ''
}

const fields = ref<FieldRow[]>([])
const name = ref('')
const dateFilter = ref<{ field: string; mode: 'none' | 'param' | 'fixed'; min: string; max: string }>({ field: '', mode: 'none', min: '', max: '' })
const setFilter = ref<{ field: string; values: string; exclude: boolean }>({ field: '', values: '', exclude: false })
const limit = ref<number | null>(null)
const preview = ref<VisualResult>()
const previewError = ref<string>()
const previewing = ref(false)

function reset() {
  fields.value = props.dataset.fields.map(f => {
    const isDate = /date|time/i.test(f.type ?? '')
    const measure = f.role === 'measure'
    return {
      caption: f.name, type: f.type, measure, isDate, include: false,
      agg: 'SUM', grain: isDate ? 'TRUNC_MONTH' : '', alias: slug(f.name), description: f.description,
    }
  })
  const base = slug(props.dataset.name.split('/').pop()?.trim() ?? '') || 'tableau'
  let n = base
  for (let i = 2; props.takenNames.includes(n); i++) n = `${base}_${i}`
  name.value = n
  const dateField = fields.value.find(f => f.isDate)
  dateFilter.value = { field: dateField?.caption ?? '', mode: 'none', min: '', max: '' }
  setFilter.value = { field: '', values: '', exclude: false }
  preview.value = undefined
  previewError.value = undefined
}
watch(() => props.dataset.key, reset, { immediate: true })

const dims = computed(() => fields.value.filter(f => !f.measure))
const measures = computed(() => fields.value.filter(f => f.measure))
const chosen = computed(() => fields.value.filter(f => f.include))

const outName = (f: FieldRow) => f.alias || (f.measure ? `${f.agg}(${f.caption})` : f.caption)

const args = computed<Record<string, Json>>(() => {
  const qf = chosen.value.map(f => {
    const o: Record<string, Json> = { fieldCaption: f.caption }
    if (f.measure) o.function = f.agg
    else if (f.isDate && f.grain) o.function = f.grain
    const alias = f.alias || (f.measure && f.agg !== 'SUM' ? slug(`${f.agg}_${f.caption}`) : '')
    if (f.alias || alias) o.fieldAlias = f.alias || alias
    return o
  })
  const filters: Json[] = []
  const df = dateFilter.value
  if (df.field && df.mode !== 'none') {
    filters.push({
      field: { fieldCaption: df.field }, filterType: 'QUANTITATIVE_DATE', quantitativeFilterType: 'RANGE',
      minDate: df.mode === 'param' ? '{{start_date}}' : df.min, maxDate: df.mode === 'param' ? '{{end_date}}' : df.max,
    })
  }
  const sf = setFilter.value
  const values = sf.values.split(/[,，\n]/).map(v => v.trim()).filter(Boolean)
  if (sf.field && values.length) filters.push({ field: { fieldCaption: sf.field }, filterType: 'SET', values, exclude: sf.exclude })
  const query: Record<string, Json> = { fields: qf }
  if (filters.length) query.filters = filters
  const a: Record<string, Json> = { datasourceLuid: (props.dataset.defaultArgs?.datasourceLuid as string) ?? props.dataset.key, query }
  if (limit.value) a.limit = limit.value
  return a
})

/** 給「已選擇」清單看的一行摘要，例如「Region、月(Order Date) × SUM(Sales)」 */
const label = computed(() => {
  const d = chosen.value.filter(f => !f.measure).map(f => (f.isDate && f.grain ? `${grains.find(g => g.v === f.grain)?.t}(${f.caption})` : f.caption))
  const m = chosen.value.filter(f => f.measure).map(f => `${f.agg}(${f.caption})`)
  return [d.join('、'), m.join('、')].filter(Boolean).join(' × ')
})

const nameError = computed(() => {
  if (!/^[A-Za-z_][A-Za-z0-9_]{0,62}$/.test(name.value) || name.value.startsWith('__')) return tr('資料表名稱只能用英文、數字、底線，且不能以數字開頭')
  if (props.takenNames.includes(name.value)) return tr('這個名稱已經用過了')
  return undefined
})
const aliasDup = computed(() => {
  const names = chosen.value.map(outName)
  return names.find((n, i) => names.indexOf(n) !== i)
})
const canAdd = computed(() => chosen.value.length > 0 && !nameError.value && !aliasDup.value)

/** 預覽時把報表參數換成今年的區間 */
function previewArgs() {
  const y = new Date().getFullYear()
  return JSON.parse(JSON.stringify(args.value).replace(/\{\{start_date\}\}/g, `${y}-01-01`).replace(/\{\{end_date\}\}/g, `${y}-12-31`))
}

async function runPreview() {
  previewing.value = true
  previewError.value = undefined
  preview.value = undefined
  try {
    const r = await api.preview(props.dataset.source, props.dataset.fetchTool, previewArgs(), 'SELECT * FROM data LIMIT 50')
    if (r.result.error) previewError.value = r.result.error
    else preview.value = r.result
  } catch (e) {
    previewError.value = errorMessage(e)
  } finally {
    previewing.value = false
  }
}

function add() {
  if (!canAdd.value) return
  emit('add', { name: name.value, label: label.value, args: JSON.parse(JSON.stringify(args.value)) })
  // 準備下一個：保留欄位設定，換一個名稱
  let n = name.value
  for (let i = 2; [...props.takenNames, name.value].includes(n); i++) n = `${name.value.replace(/_\d+$/, '')}_${i}`
  name.value = n
}

const previewWidget: WidgetSpec = { id: 'tableau-preview', type: 'table', title: '', sql: '', width: 12, height: 6 }
</script>

<template>
  <div class="tqb">
    <div class="intro small muted">
      {{ tr('勾選要的欄位：') }}<b>{{ tr('維度') }}</b>{{ tr('決定「依什麼分組」，') }}<b>{{ tr('量值') }}</b>{{ tr('選彙總方式。結果就是 Tableau 依這些維度彙總後的表。 同一個資料來源可以拆成多個資料集，加入一個之後可以再調整欄位加入下一個。') }}
    </div>

    <div class="cols">
      <div class="col">
        <h5>{{ tr('維度（分組）') }}</h5>
        <div v-for="f in dims" :key="f.caption" class="frow" :class="{ on: f.include }">
          <label class="chk" :title="f.description"><input v-model="f.include" type="checkbox" /> {{ f.caption }}</label>
          <select v-if="f.isDate && f.include" v-model="f.grain" class="mini">
            <option v-for="g in grains" :key="g.v" :value="g.v">{{ g.t }}</option>
          </select>
          <input v-if="f.include" v-model="f.alias" class="alias" :placeholder="f.caption" :title="tr('在 SQL 中使用的欄位名稱')" />
        </div>
      </div>
      <div class="col">
        <h5>{{ tr('量值（彙總）') }}</h5>
        <div v-for="f in measures" :key="f.caption" class="frow" :class="{ on: f.include }">
          <label class="chk" :title="f.description"><input v-model="f.include" type="checkbox" /> {{ f.caption }}</label>
          <select v-if="f.include" v-model="f.agg" class="mini">
            <option v-for="a in aggs" :key="a.v" :value="a.v">{{ a.t }}</option>
          </select>
          <input v-if="f.include" v-model="f.alias" class="alias" :placeholder="`${f.agg}(${f.caption})`" :title="tr('在 SQL 中使用的欄位名稱')" />
        </div>
        <div v-if="!measures.length" class="muted small">{{ tr('這個資料來源沒有標成量值的欄位。') }}</div>
      </div>
    </div>

    <div class="filters">
      <div v-if="dims.some(f => f.isDate)" class="fline">
        <span class="lbl">{{ tr('日期篩選') }}</span>
        <select v-model="dateFilter.field" class="mini">
          <option v-for="f in dims.filter(x => x.isDate)" :key="f.caption" :value="f.caption">{{ f.caption }}</option>
        </select>
        <select v-model="dateFilter.mode" class="mini">
          <option value="none">{{ tr('不篩選') }}</option>
          <option value="param">{{ tr('依報表的開始 / 結束日期（看報表的人可以調整）') }}</option>
          <option value="fixed">{{ tr('固定區間') }}</option>
        </select>
        <template v-if="dateFilter.mode === 'fixed'">
          <input v-model="dateFilter.min" type="date" class="mini" /> ~ <input v-model="dateFilter.max" type="date" class="mini" />
        </template>
      </div>
      <div class="fline">
        <span class="lbl">{{ tr('只包含') }}</span>
        <select v-model="setFilter.field" class="mini">
          <option value="">{{ tr('（不篩選）') }}</option>
          <option v-for="f in dims.filter(x => !x.isDate)" :key="f.caption" :value="f.caption">{{ f.caption }}</option>
        </select>
        <template v-if="setFilter.field">
          <input v-model="setFilter.values" class="vals" :placeholder="tr('值，用逗號分隔，例如：北區, 南區')" />
          <label class="chk small"><input v-model="setFilter.exclude" type="checkbox" /> {{ tr('排除這些值') }}</label>
        </template>
      </div>
      <div class="fline">
        <span class="lbl">{{ tr('最多') }}</span>
        <input v-model.number="limit" type="number" min="1" class="mini num" :placeholder="tr('不限')" /> <span class="muted small">{{ tr('列') }}</span>
      </div>
    </div>

    <div class="bottom">
      <label class="nm"><span class="small">{{ tr('資料表名稱') }}</span><input v-model="name" :class="{ bad: nameError }" /></label>
      <button class="btn sm" :disabled="!chosen.length || previewing" @click="runPreview"><Icon name="play" :size="11" /> {{ tr('預覽') }}</button>
      <button class="btn sm primary" :disabled="!canAdd" @click="add"><Icon name="plus" :size="11" /> {{ tr('加入這個資料集') }}</button>
    </div>
    <div v-if="nameError && chosen.length" class="err small">{{ nameError }}</div>
    <div v-if="aliasDup" class="err small">{{ tr('欄位名稱「{0}」重複，請修改別名。', aliasDup) }}</div>
    <div v-if="label" class="muted small">{{ label }}</div>

    <div v-if="previewing" class="muted small"><span class="spinner sm" /> {{ tr('向 Tableau 查詢中…') }}</div>
    <ErrorHint v-else-if="previewError" :error="previewError" compact />
    <div v-else-if="preview" class="grid-wrap"><TableVisual :widget="previewWidget" :result="preview" /></div>
  </div>
</template>

<style scoped>
.tqb { display: flex; flex-direction: column; gap: 8px; min-height: 0; overflow: auto; }
.intro { line-height: 1.6; }
.cols { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.col h5 { margin: 0 0 4px; font-size: 12px; }
.frow { display: grid; grid-template-columns: minmax(0, 1fr) auto auto; gap: 4px; align-items: center; padding: 2px 4px; }
.frow.on { background: #F3F9FF; }
.chk { display: flex; align-items: center; gap: 5px; font-size: 12px; cursor: pointer; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.mini { font-size: 12px; padding: 2px 4px; max-width: 220px; }
.mini.num { width: 90px; }
.alias { font-size: 12px; padding: 2px 4px; width: 96px; font-family: Consolas, Menlo, monospace; }
.filters { display: grid; gap: 6px; border-top: 1px solid var(--line); padding-top: 8px; }
.fline { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; font-size: 12px; }
.lbl { width: 56px; color: var(--fg-2); }
.vals { flex: 1; min-width: 160px; font-size: 12px; padding: 2px 6px; }
.bottom { display: flex; gap: 8px; align-items: flex-end; border-top: 1px solid var(--line); padding-top: 8px; }
.nm { display: flex; flex-direction: column; gap: 2px; flex: 1; }
.nm input { font-family: Consolas, Menlo, monospace; }
.nm input.bad { border-color: #D13438; }
.err { color: #A80000; }
.grid-wrap { min-height: 160px; max-height: 260px; overflow: auto; border: 1px solid var(--line); }
</style>
