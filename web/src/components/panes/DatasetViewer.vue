<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import { api, errorMessage } from '@/api/client'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import type { DatasetRunInfo, VisualResult, WidgetSpec } from '@/api/types'

/**
 * 檢視報表裡的一張資料表（資料集或合併資料表）：用和視覺效果一樣的方式取資料（套用目前的報表參數與資料位置），
 * 方便確認資料對不對。只讀，不會改報表。
 */
const props = defineProps<{ name: string; kind: 'dataset' | 'view' }>()
const emit = defineEmits<{ close: [] }>()
const report = useReportStore()
const app = useAppStore()
/** 左邊的清單可以切換報表裡的其他資料表 */
const current = ref({ name: props.name, kind: props.kind })
const tables = computed(() => [
  ...(report.spec?.datasets ?? []).map(d => ({ name: d.name, kind: 'dataset' as const, sub: app.sourceName(d.source) })),
  ...(report.spec?.views ?? []).map(v => ({ name: v.name, kind: 'view' as const, sub: tr('合併資料表') })),
])

const LIMIT = 500
const loading = ref(false)
const error = ref<string>()
const result = ref<VisualResult>()
const runs = ref<DatasetRunInfo[]>([])
// 原始資料：不加總計列、不自動加千分位或貨幣符號
const widget: WidgetSpec = { id: 'dataset-viewer', type: 'table', title: '', sql: '', width: 12, height: 8, tableStyle: { totals: false } }

const dataset = computed(() => report.spec?.datasets.find(d => d.name === current.value.name))
const sourceLabel = computed(() => (current.value.kind === 'view' ? tr('合併資料表') : dataset.value ? app.sourceName(dataset.value.source) : ''))
/** 資料集：取回來的總列數（取資料的資訊裡有）；合併資料表：看得到的列數 */
const total = computed(() => (current.value.kind === 'dataset' ? runs.value.find(r => r.name === current.value.name)?.rowCount : undefined))
const shown = computed(() => result.value?.rows.length ?? 0)
const fromCache = computed(() => runs.value.some(r => r.fromCache))
const params = computed(() => Object.entries(report.params).filter(([, v]) => v !== '' && v !== null))

const quote = (n: string) => `"${n.replace(/"/g, '""')}"`

async function load() {
  if (!report.spec) return
  loading.value = true
  error.value = undefined
  try {
    // 資料集只取它自己；合併資料表要用到其他資料表，整份報表的資料集都帶上
    const datasets = current.value.kind === 'dataset' && dataset.value ? [dataset.value] : report.spec.datasets
    const views = current.value.kind === 'view' ? report.spec.views : undefined
    const r = await api.query(datasets, `SELECT * FROM ${quote(current.value.name)} LIMIT ${LIMIT}`, report.params, views)
    runs.value = r.datasets
    const failed = r.datasets.find(d => d.error)
    if (r.result.error || failed) error.value = r.result.error || tr('資料集「{0}」取資料失敗：{1}', failed!.name, failed!.error!)
    else result.value = r.result
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
watch(current, () => { result.value = undefined; runs.value = []; void load() })
</script>

<template>
  <Modal :title="tr('檢視資料')" width="min(1200px, 96vw)" @close="emit('close')">
    <div class="wrap">
    <nav class="tables" :aria-label="tr('資料表')">
      <button v-for="t in tables" :key="t.kind + t.name" :class="{ on: current.name === t.name && current.kind === t.kind }" @click="current = { name: t.name, kind: t.kind }">
        <Icon :name="t.kind === 'view' ? 'model' : 'table'" :size="13" />
        <span><b>{{ t.name }}</b><small>{{ t.sub }}</small></span>
      </button>
    </nav>
    <div class="main">
    <div class="meta">
      <b class="cur">{{ current.name }}</b>
      <span><Icon :name="kind === 'view' ? 'model' : 'table'" :size="13" /> {{ sourceLabel }}</span>
      <template v-if="!loading && result">
        <span v-if="total !== undefined"><b>{{ total.toLocaleString() }}</b> {{ tr('列') }}</span>
        <span>{{ shown < (total ?? shown) || result.truncated ? tr('顯示前 {0} 列', shown.toLocaleString()) : tr('全部 {0} 列', shown.toLocaleString()) }}</span>
        <span>{{ tr('{0} 個欄位', result.columns.length) }}</span>
        <span v-if="fromCache" class="muted">{{ tr('（快取的資料）') }}</span>
      </template>
      <span class="spacer" />
      <button class="btn sm" :disabled="loading" @click="load"><Icon name="refresh" :size="12" /> {{ tr('重新取資料') }}</button>
    </div>
    <p v-if="params.length" class="muted small params">
      {{ tr('套用目前的報表參數：') }}<code v-for="[k, v] in params" :key="k">{{ k }} = {{ v }}</code>
    </p>
    <div v-if="loading" class="muted small"><span class="spinner sm" /> {{ tr('取資料中…') }}</div>
    <ErrorHint v-else-if="error" :error="error" />
    <div v-else-if="result" class="grid-wrap"><TableVisual :widget="widget" :result="result" raw /></div>
    <p class="muted small foot">{{ tr('這裡看到的就是視覺效果用的資料（已套用資料位置與報表參數）。只顯示，不會修改報表。') }}</p>
    </div>
    </div>
  </Modal>
</template>

<style scoped>
.wrap { display: flex; gap: 14px; min-height: 0; }
.tables { width: 200px; flex: none; display: flex; flex-direction: column; gap: 2px; border-right: 1px solid var(--line); padding-right: 10px; max-height: calc(70 * var(--vh, 1vh)); overflow: auto; }
.tables button { display: flex; gap: 8px; align-items: flex-start; text-align: left; border: none; background: none; padding: 7px 8px; font: inherit; cursor: pointer; border-radius: 4px; color: var(--fg-1); }
.tables button:hover { background: #F3F2F1; }
.tables button.on { background: #EFF6FC; box-shadow: inset 3px 0 0 var(--accent); }
.tables button span { display: flex; flex-direction: column; min-width: 0; }
.tables b { font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.tables small { font-size: 11.5px; color: var(--fg-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.main { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.cur { color: var(--fg); font-size: 14px; }
@media (max-width: 700px) { .wrap { flex-direction: column; } .tables { width: auto; flex-direction: row; border-right: none; border-bottom: 1px solid var(--line); padding: 0 0 8px; overflow-x: auto; } }
.meta { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; font-size: 13px; margin-bottom: 8px; color: var(--fg-2); }
.meta span { display: inline-flex; align-items: center; gap: 4px; }
.meta b { color: var(--fg); }
.meta .spacer { flex: 1; }
.params { margin: 0 0 8px; display: flex; gap: 6px; flex-wrap: wrap; align-items: center; }
.params code { background: #F3F2F1; padding: 1px 6px; font-size: 12px; }
.grid-wrap { height: calc(60 * var(--vh, 1vh)); min-height: 280px; border: 1px solid var(--line); overflow: hidden; display: flex; }
.grid-wrap > * { flex: 1; min-width: 0; }
.foot { margin: 8px 0 0; }
</style>
