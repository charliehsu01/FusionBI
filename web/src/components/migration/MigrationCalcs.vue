<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, reactive, ref, watch } from 'vue'
import { api, errorMessage } from '@/api/client'
import MigrationModelPicker from './MigrationModelPicker.vue'
import type { CalcMapping, MigrationPreview, MigrationRecord, MigrationUpdate } from '@/api/migration'
import type { Row } from '@/api/types'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { calcStatusLabel } from './labels'

const props = defineProps<{ record: MigrationRecord }>()
const emit = defineEmits<{ save: [body: MigrationUpdate]; 'update:record': [r: MigrationRecord] }>()
const app = useAppStore()

const key = (c: CalcMapping) => `${c.datasource}|${c.name}`
/** 編輯中的 SQL（還沒存） */
const drafts = reactive<Record<string, { sql: string; aggregate: boolean }>>({})
const results = reactive<Record<string, { rows?: Row[]; error?: string; loading?: boolean }>>({})
const filter = ref<'all' | 'attention'>('attention')

const pending = computed(() => props.record.calcs.filter(c => c.status === 'needsAi'))
const counts = computed(() => {
  const c = { rule: 0, needsAi: 0, ai: 0, manual: 0, unsupported: 0 } as Record<string, number>
  for (const x of props.record.calcs) c[x.status]++
  return c
})
/** 需要看一下的：還沒轉、AI 轉的還沒確認、不轉換的 */
const needsAttention = (c: CalcMapping) => c.status === 'needsAi' || c.status === 'unsupported' || (c.status === 'ai' && !c.confirmed)
const groups = computed(() => props.record.manifest.datasources
  .map(ds => ({ ds, calcs: props.record.calcs.filter(c => c.datasource === ds.name && (filter.value === 'all' || needsAttention(c))) }))
  .filter(g => g.calcs.length > 0))

// 記錄更新後（例如 AI 轉換完），已經存進去的草稿就不用留
watch(() => props.record, r => {
  for (const c of r.calcs) {
    const d = drafts[key(c)]
    if (d && d.sql.trim() === (c.sql ?? '') && d.aggregate === c.aggregate) delete drafts[key(c)]
  }
  preview = undefined
})

function edit(c: CalcMapping) {
  drafts[key(c)] = { sql: c.sql ?? '', aggregate: c.aggregate }
}
function cancel(c: CalcMapping) { delete drafts[key(c)] }
function saveSql(c: CalcMapping) {
  const d = drafts[key(c)]
  if (!d?.sql.trim()) return
  emit('save', { calcs: [{ datasource: c.datasource, name: c.name, sql: d.sql.trim(), aggregate: d.aggregate }] })
}
function reset(c: CalcMapping) {
  if (!confirm(tr('把「{0}」還原成系統的轉換結果？', c.caption))) return
  delete drafts[key(c)]
  emit('save', { calcs: [{ datasource: c.datasource, name: c.name, sql: null }] })
}
function confirmAi(c: CalcMapping, ok: boolean) {
  emit('save', { calcs: [{ datasource: c.datasource, name: c.name, sql: c.sql, confirmed: ok }] })
}

// 給 AI 的補充說明：業務規則、欄位意義（離開輸入框時存）
const notes = ref(props.record.aiNotes ?? '')
const notesOpen = ref(!!props.record.aiNotes)
watch(() => props.record.aiNotes, v => { if ((v ?? '') !== notes.value.trim()) notes.value = v ?? '' })
function saveNotes() {
  if (notes.value.trim() === (props.record.aiNotes ?? '')) return
  emit('save', { aiNotes: notes.value })
}

// 沒有設定任何 AI 模型：不能按「用 AI 轉換」
const noModel = ref(false)

const converting = ref(false)
async function convertAll() {
  converting.value = true
  try {
    emit('update:record', await api.migrationAi(props.record.id))
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    converting.value = false
  }
}

// ── 試算：用目前的對應建出資料表，跑這個運算式 ──
let preview: MigrationPreview | undefined
async function tryIt(c: CalcMapping) {
  const k = key(c)
  const d = drafts[k]
  const sql = (d?.sql ?? c.sql ?? '').trim()
  const aggregate = d?.aggregate ?? c.aggregate
  if (!sql) return
  results[k] = { loading: true }
  try {
    preview ??= await api.migrationPreview(props.record.id)
    const view = preview.viewNames[c.datasource]
    if (!view || !preview.views.some(v => v.name === view)) {
      results[k] = { error: tr('這個資料來源的資料表還沒有對應，無法試算。') }
      return
    }
    const q = aggregate
      ? `SELECT ${sql} AS "結果" FROM "${view}"`
      : `SELECT ${sql} AS "結果" FROM "${view}" LIMIT 8`
    const r = await api.query(preview.datasets, q, preview.parameters, preview.views)
    results[k] = r.result.error ? { error: r.result.error } : { rows: r.result.rows }
  } catch (e) {
    results[k] = { error: errorMessage(e) }
  }
}
const show = (v: unknown) => v === null || v === undefined ? 'NULL' : typeof v === 'number' ? v.toLocaleString(undefined, { maximumFractionDigits: 4 }) : String(v)
</script>

<template>
  <div class="head">
    <div>
      <h3>{{ tr('計算欄位') }}</h3>
      <p class="muted">{{ tr('一般的公式用規則直接轉換；LOD 運算式與表計算要請 AI 改寫成視窗函數，轉好之後請試算、確認。送給 AI 的只有欄位名稱、型別與公式，不會送資料。') }}</p>
    </div>
    <div v-if="pending.length" class="ai-box">
      <MigrationModelPicker :disabled="converting" @ready="ok => noModel = !ok" />
      <button class="btn primary" :disabled="converting || noModel" @click="convertAll">
        <span v-if="converting" class="spinner sm light" /><Icon v-else name="sparkle" /> {{ tr('用 AI 轉換 {0} 個', pending.length) }}
      </button>
    </div>
  </div>

  <div v-if="pending.length || record.aiNotes" class="ai-notes">
    <button v-if="!notesOpen" class="linkish small" @click="notesOpen = true"><Icon name="plus" :size="12" /> {{ tr('給 AI 的補充說明（選填）') }}</button>
    <label v-else>
      <span class="small">{{ tr('給 AI 的補充說明（選填）') }}</span>
      <textarea v-model="notes" rows="3" maxlength="2000" :placeholder="tr('公式看不出來的業務規則，例如：會計年度從 4 月開始；status = 9 代表已取消，不要算進去；去年同期要用同一個星期幾比。')" @blur="saveNotes" />
      <span class="muted small">{{ tr('按「用 AI 轉換」時會一起送給 AI。') }}</span>
    </label>
  </div>

  <div v-if="pending.length && noModel" class="note-box small">
    <Icon name="warning" /> <span>{{ tr('還沒有設定 AI 模型：請到「設定 → AI 模型」設定至少一個模型，或自己改寫這些計算欄位。') }}
      <RouterLink :to="{ name: 'settings', query: { tab: 'ai' } }">{{ tr('前往設定') }}</RouterLink></span>
  </div>

  <div class="summary">
    <span class="badge rule">{{ tr('已轉換 {0}', counts.rule + counts.manual) }}</span>
    <span v-if="counts.ai" class="badge ai">{{ tr('AI 轉換 {0}', counts.ai) }}</span>
    <span v-if="counts.needsAi" class="badge needsAi">{{ tr('需要 AI 轉換 {0}', counts.needsAi) }}</span>
    <span v-if="counts.unsupported" class="badge unsupported">{{ tr('不轉換 {0}', counts.unsupported) }}</span>
    <span class="grow" />
    <label class="muted small"><input v-model="filter" type="radio" value="attention" /> {{ tr('只看需要處理的') }}</label>
    <label class="muted small"><input v-model="filter" type="radio" value="all" /> {{ tr('全部') }}</label>
  </div>

  <div v-if="!groups.length" class="empty muted">{{ filter === 'attention' ? tr('沒有需要處理的計算欄位。') : tr('工作簿沒有計算欄位。') }}</div>
  <div v-for="g in groups" :key="g.ds.name" class="ds">
    <div class="ds-head"><b>{{ g.ds.caption }}</b></div>
    <div v-for="c in g.calcs" :key="key(c)" class="calc">
      <div class="c-head">
        <b>{{ c.caption }}</b>
        <span class="badge" :class="c.status">{{ calcStatusLabel(c.status) }}</span>
        <span v-if="c.sql" class="muted small">{{ c.aggregate ? tr('聚合') : tr('每一列') }}</span>
        <span class="grow" />
        <label v-if="c.status === 'ai'" class="confirm small"><input type="checkbox" :checked="c.confirmed" @change="confirmAi(c, ($event.target as HTMLInputElement).checked)" /> {{ tr('已確認') }}</label>
      </div>
      <div class="pair">
        <div>
          <div class="cap muted small">Tableau</div>
          <pre class="code">{{ c.formula || tr('（群組或分組，沒有公式）') }}</pre>
        </div>
        <div>
          <div class="cap muted small">DuckDB SQL</div>
          <template v-if="drafts[key(c)]">
            <textarea v-model="drafts[key(c)].sql" class="code" rows="3" spellcheck="false" />
            <div class="row">
              <select v-model="drafts[key(c)].aggregate">
                <option :value="false">{{ tr('每一列算一個值（變成欄位）') }}</option>
                <option :value="true">{{ tr('聚合（放在圖表的彙總）') }}</option>
              </select>
              <span class="grow" />
              <button class="btn sm" @click="cancel(c)">{{ tr('取消') }}</button>
              <button class="btn sm primary" :disabled="!drafts[key(c)].sql.trim()" @click="saveSql(c)">{{ tr('儲存') }}</button>
            </div>
          </template>
          <pre v-else-if="c.sql" class="code">{{ c.sql }}</pre>
          <div v-else class="muted small none">{{ tr('還沒有 SQL') }}</div>
          <div v-if="c.note" class="note small">{{ c.note }}</div>
          <div v-if="c.model && (c.status === 'ai' || c.status === 'needsAi')" class="muted small">{{ tr('轉換模型：{0}', c.model) }}</div>
          <div class="row">
            <button v-if="c.sql || drafts[key(c)]?.sql" class="btn sm" @click="tryIt(c)"><Icon name="play" /> {{ tr('試算') }}</button>
            <button v-if="!drafts[key(c)]" class="btn sm" @click="edit(c)"><Icon name="edit" /> {{ c.sql ? tr('修改') : tr('自己寫') }}</button>
            <button v-if="c.status === 'manual' || c.status === 'ai'" class="btn sm" @click="reset(c)">{{ tr('還原') }}</button>
          </div>
          <div v-if="results[key(c)]" class="result small">
            <span v-if="results[key(c)].loading" class="muted"><span class="spinner sm" /> {{ tr('試算中…') }}</span>
            <span v-else-if="results[key(c)].error" class="err">{{ results[key(c)].error }}</span>
            <template v-else>
              <span class="muted">{{ tr('結果：') }}</span>
              <code v-for="(r, i) in results[key(c)].rows" :key="i">{{ show(r['結果']) }}</code>
              <span v-if="!results[key(c)].rows?.length" class="muted">{{ tr('（沒有資料）') }}</span>
            </template>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.head { display: flex; justify-content: space-between; gap: 16px; align-items: flex-start; }
.head h3 { margin: 0 0 6px; }
.head p { margin: 0 0 12px; line-height: 1.6; max-width: 760px; }
.ai-box { display: flex; gap: 8px; align-items: flex-end; flex: none; flex-wrap: wrap; justify-content: flex-end; }
.note-box { display: flex; gap: 8px; align-items: center; background: #FFF4CE; color: #835B00; border-radius: 4px; padding: 8px 10px; margin-bottom: 10px; }
.ai-notes { margin-bottom: 10px; }
.ai-notes label { display: flex; flex-direction: column; gap: 4px; }
.ai-notes textarea { width: 100%; }
.linkish { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0; display: inline-flex; gap: 4px; align-items: center; font: inherit; }
.summary { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; margin-bottom: 8px; }
.summary label { display: inline-flex; gap: 4px; align-items: center; cursor: pointer; }
.grow { flex: 1; }
.badge { font-size: 12px; padding: 1px 8px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); white-space: nowrap; }
.badge.rule, .badge.manual { background: #DFF6DD; color: #107C10; }
.badge.ai { background: #EBF3FC; color: #0F6CBD; }
.badge.needsAi { background: #FFF4CE; color: #835B00; }
.badge.unsupported { background: #FDE7E9; color: #A4262C; }
.ds { margin-top: 12px; }
.ds-head { margin-bottom: 6px; }
.calc { border: 1px solid var(--line); border-radius: 6px; padding: 10px 12px; margin-bottom: 8px; }
.c-head { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; margin-bottom: 6px; }
.confirm { display: inline-flex; gap: 4px; align-items: center; cursor: pointer; }
.pair { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
.pair > div { min-width: 0; }
.cap { margin-bottom: 3px; }
pre.code { margin: 0; background: #FAF9F8; border: 1px solid var(--line); border-radius: 4px; padding: 6px 8px; white-space: pre-wrap; word-break: break-word; }
textarea.code { width: 100%; }
.row { display: flex; gap: 6px; align-items: center; margin-top: 6px; flex-wrap: wrap; }
.none { padding: 6px 0; }
.note { margin-top: 6px; color: var(--fg-2); line-height: 1.5; }
.result { margin-top: 6px; display: flex; gap: 4px; flex-wrap: wrap; align-items: center; }
.err { color: #A4262C; white-space: pre-wrap; }
.empty { padding: 20px; text-align: center; border: 1px dashed var(--line); border-radius: 6px; }
@media (max-width: 760px) {
  .head { flex-direction: column; }
  .pair { grid-template-columns: 1fr; }
}
</style>
