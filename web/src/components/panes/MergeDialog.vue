<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { buildMergeSql } from '@/utils/sqlBuilder'
import { findCatalogDataset } from '@/utils/catalog'
import type { DerivedTable, JoinType, MergeDefinition, VisualResult, WidgetSpec } from '@/api/types'

/**
 * 手動融合（Power BI「合併查詢 / 附加查詢」）：
 * 選兩張資料表 → 選 JOIN 方式與鍵 → 勾選輸出欄位 → 成為一張衍生資料表，可直接拿來做視覺效果。
 */
const props = defineProps<{ view?: DerivedTable }>()
const emit = defineEmits<{ close: [] }>()
const report = useReportStore()
const app = useAppStore()

const name = ref(props.view?.name ?? 'merged')
const description = ref(props.view?.description ?? '')
const def = ref<MergeDefinition>(props.view?.merge
  ? JSON.parse(JSON.stringify(props.view.merge))
  : { left: report.spec?.datasets[0]?.name ?? '', right: report.spec?.datasets[1]?.name ?? '', joinType: 'left', keys: [], columns: [] })
const leftCols = ref<string[]>([])
const rightCols = ref<string[]>([])
const loading = ref(false)
const error = ref<string>()
const preview = ref<VisualResult>()

/** 可當來源的資料表：dataset 與「排在目前這張之前」的衍生表 */
const tables = computed(() => {
  const views = report.spec?.views ?? []
  const idx = props.view ? views.findIndex(v => v.name === props.view!.name) : views.length
  return [...(report.spec?.datasets.map(d => d.name) ?? []), ...views.slice(0, idx < 0 ? views.length : idx).map(v => v.name)]
})
const priorViews = computed(() => {
  const views = report.spec?.views ?? []
  const idx = props.view ? views.findIndex(v => v.name === props.view!.name) : views.length
  return views.slice(0, idx < 0 ? views.length : idx)
})

async function loadColumns() {
  error.value = undefined
  loading.value = true
  try {
    leftCols.value = def.value.left ? await report.columnsOf(def.value.left, priorViews.value) : []
    rightCols.value = def.value.right ? await report.columnsOf(def.value.right, priorViews.value) : []
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

/** 依模型關聯或同名欄位，自動建議 JOIN 鍵 */
function suggestKeys() {
  const keys: { left: string; right: string }[] = []
  const lds = report.spec?.datasets.find(d => d.name === def.value.left)
  const rds = report.spec?.datasets.find(d => d.name === def.value.right)
  const lc = lds && findCatalogDataset(app.catalog, lds)
  const rc = rds && findCatalogDataset(app.catalog, rds)
  for (const r of app.catalog?.relationships ?? []) {
    if (lc && rc && r.from.source === lc.source && r.from.dataset === lc.key && r.to.source === rc.source && r.to.dataset === rc.key)
      keys.push({ left: r.from.field, right: r.to.field })
    if (lc && rc && r.to.source === lc.source && r.to.dataset === lc.key && r.from.source === rc.source && r.from.dataset === rc.key)
      keys.push({ left: r.to.field, right: r.from.field })
  }
  if (!keys.length) {
    const same = leftCols.value.filter(c => rightCols.value.includes(c) && /id$|_id|code|編號|代碼/i.test(c))
    for (const c of same.length ? same : leftCols.value.filter(c => rightCols.value.includes(c)).slice(0, 1)) keys.push({ left: c, right: c })
  }
  def.value.keys = keys
}

/** 預設輸出：左表全部欄位 + 右表非鍵欄位（重名加 _2） */
function defaultColumns() {
  const out: MergeDefinition['columns'] = leftCols.value.map(c => ({ side: 'left' as const, column: c, alias: c }))
  const rightKeys = new Set(def.value.keys.map(k => k.right))
  for (const c of rightCols.value) {
    if (rightKeys.has(c)) continue
    out.push({ side: 'right', column: c, alias: out.some(o => o.alias === c) ? `${c}_2` : c })
  }
  def.value.columns = out
}

watch(() => [def.value.left, def.value.right], async () => {
  await loadColumns()
  if (def.value.joinType !== 'union') {
    suggestKeys()
    defaultColumns()
  }
})

onMounted(async () => {
  await loadColumns()
  if (!props.view && def.value.left && def.value.right) {
    suggestKeys()
    defaultColumns()
  }
})

const sql = computed(() => buildMergeSql(def.value))
const nameValid = computed(() => /^[A-Za-z_][A-Za-z0-9_]{0,62}$/.test(name.value) && !name.value.startsWith('__')
  && !(report.spec?.datasets.some(d => d.name === name.value)) && !(report.spec?.views.some(v => v.name === name.value && v !== props.view)))

function isOn(side: 'left' | 'right', column: string) {
  return def.value.columns.some(c => c.side === side && c.column === column)
}

function toggle(side: 'left' | 'right', column: string) {
  if (isOn(side, column)) def.value.columns = def.value.columns.filter(c => !(c.side === side && c.column === column))
  else def.value.columns.push({ side, column, alias: def.value.columns.some(c => c.alias === column) ? `${column}_2` : column })
}

async function runPreview() {
  if (!report.spec) return
  error.value = undefined
  loading.value = true
  try {
    const r = await api.query(report.spec.datasets, `WITH m AS (${sql.value}) SELECT * FROM m LIMIT 200`, report.params, priorViews.value)
    if (r.result.error) throw new Error(r.result.error)
    preview.value = r.result
  } catch (e) {
    error.value = errorMessage(e)
    preview.value = undefined
  } finally {
    loading.value = false
  }
}

function save() {
  if (!report.spec || !nameValid.value) return
  const v: DerivedTable = { name: name.value, description: description.value, sql: sql.value, merge: JSON.parse(JSON.stringify(def.value)) }
  const views = report.spec.views
  const i = props.view ? views.findIndex(x => x.name === props.view!.name) : -1
  if (i >= 0) views.splice(i, 1, v)
  else views.push(v)
  app.notify('success', tr('已建立衍生資料表「{0}」，可在視覺效果中直接使用', v.name))
  void report.run()
  emit('close')
}

const joinTypes: { value: JoinType; label: string; desc: string }[] = [
  { value: 'left', label: tr('左外部'), desc: tr('保留左表全部，右表有對應才帶入') },
  { value: 'inner', label: tr('內部'), desc: tr('只保留兩邊都對得上的列') },
  { value: 'full', label: tr('完整外部'), desc: tr('兩邊全部保留') },
  { value: 'right', label: tr('右外部'), desc: tr('保留右表全部') },
  { value: 'union', label: tr('附加（上下合併）'), desc: tr('欄位依名稱對齊，把兩張表的列接在一起') },
]

const tableWidget: WidgetSpec = { id: 'merge-preview', type: 'table', title: '', sql: '', width: 12, height: 6 }
</script>

<template>
  <Modal :title="view ? tr('編輯合併資料表') : tr('合併資料表（手動融合）')" width="980px" @close="emit('close')">
    <div class="grid">
      <label class="field"><span>{{ tr('左表') }}</span>
        <select v-model="def.left"><option v-for="t in tables" :key="t" :value="t">{{ t }}</option></select>
      </label>
      <label class="field"><span>{{ tr('合併方式') }}</span>
        <select v-model="def.joinType">
          <option v-for="j in joinTypes" :key="j.value" :value="j.value">{{ j.label }}</option>
        </select>
        <small class="muted">{{ joinTypes.find(j => j.value === def.joinType)?.desc }}</small>
      </label>
      <label class="field"><span>{{ tr('右表') }}</span>
        <select v-model="def.right"><option v-for="t in tables" :key="t" :value="t">{{ t }}</option></select>
      </label>
    </div>

    <div v-if="loading" class="muted small"><span class="spinner sm" /> {{ tr('讀取欄位中（會向資料來源取資料）…') }}</div>

    <template v-if="def.joinType !== 'union'">
      <section class="block">
        <h3>{{ tr('對應鍵') }} <button class="btn sm" @click="suggestKeys"><Icon name="sparkle" :size="12" /> {{ tr('依模型關聯建議') }}</button></h3>
        <div v-for="(k, i) in def.keys" :key="i" class="key">
          <select v-model="k.left"><option v-for="c in leftCols" :key="c" :value="c">{{ def.left }}.{{ c }}</option></select>
          <span>=</span>
          <select v-model="k.right"><option v-for="c in rightCols" :key="c" :value="c">{{ def.right }}.{{ c }}</option></select>
          <button class="btn-icon sm" @click="def.keys.splice(i, 1)"><Icon name="close" :size="12" /></button>
        </div>
        <button class="btn sm" @click="def.keys.push({ left: leftCols[0] ?? '', right: rightCols[0] ?? '' })"><Icon name="plus" :size="12" /> {{ tr('新增鍵') }}</button>
      </section>

      <section class="block cols">
        <div>
          <h3>{{ tr('{0} 的欄位', def.left) }}</h3>
          <label v-for="c in leftCols" :key="c" class="check"><input type="checkbox" :checked="isOn('left', c)" @change="toggle('left', c)" /> {{ c }}</label>
        </div>
        <div>
          <h3>{{ tr('{0} 的欄位', def.right) }}</h3>
          <label v-for="c in rightCols" :key="c" class="check"><input type="checkbox" :checked="isOn('right', c)" @change="toggle('right', c)" /> {{ c }}</label>
        </div>
        <div>
          <h3>{{ tr('輸出欄位名稱') }}</h3>
          <div v-for="c in def.columns" :key="c.side + c.column" class="alias">
            <span class="muted small">{{ c.side === 'left' ? def.left : def.right }}.{{ c.column }}</span>
            <input v-model="c.alias" />
          </div>
        </div>
      </section>
    </template>

    <section class="block">
      <div class="grid2">
        <label class="field"><span>{{ tr('新資料表名稱（英文、數字、底線）') }}</span><input v-model="name" :class="{ bad: !nameValid }" /></label>
        <label class="field"><span>{{ tr('說明（選填）') }}</span><input v-model="description" :placeholder="tr('例如：訂單 + 客戶')" /></label>
      </div>
      <details>
        <summary class="small">{{ tr('產生的 SQL') }}</summary>
        <pre class="code">{{ sql }}</pre>
      </details>
    </section>

    <div v-if="error" class="err"><Icon name="warning" /> {{ error }}</div>
    <div v-if="preview" class="preview">
      <div class="muted small">{{ tr('預覽前 {0} 列', preview.rows.length) }}</div>
      <TableVisual :widget="tableWidget" :result="preview" />
    </div>

    <template #footer>
      <button class="btn" :disabled="loading" @click="runPreview"><Icon name="play" :size="12" /> {{ tr('預覽') }}</button>
      <div class="spacer" />
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="!nameValid || !def.left || !def.right" @click="save">{{ view ? tr('更新') : tr('建立') }}</button>
    </template>
  </Modal>
</template>

<style scoped>
.grid { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 12px; }
.grid2 { display: grid; grid-template-columns: 1fr 2fr; gap: 12px; }
.block { border-top: 1px solid var(--line); padding: 10px 0; }
.block h3 { font-size: 13px; margin: 0 0 8px; display: flex; align-items: center; gap: 10px; }
.key { display: grid; grid-template-columns: 1fr 20px 1fr 24px; gap: 6px; align-items: center; margin-bottom: 6px; }
.key span { text-align: center; }
.cols { display: grid; grid-template-columns: 1fr 1fr 1.3fr; gap: 16px; max-height: 280px; overflow: auto; }
.check { display: flex; gap: 6px; align-items: center; font-size: 12px; padding: 2px 0; }
.alias { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; align-items: center; margin-bottom: 3px; }
.alias input { font-size: 12px; padding: 2px 6px; }
pre.code { background: #F3F2F1; padding: 8px; font-size: 12px; white-space: pre-wrap; margin: 6px 0 0; }
.bad { border-color: var(--danger) !important; }
.err { color: var(--danger); display: flex; gap: 6px; font-size: 13px; margin: 8px 0; white-space: pre-wrap; }
.preview { height: 260px; display: flex; flex-direction: column; border: 1px solid var(--line); margin-top: 8px; }
.spacer { flex: 1; }
</style>
