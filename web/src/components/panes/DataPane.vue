<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import MergeDialog from './MergeDialog.vue'
import DatasetViewer from './DatasetViewer.vue'
import DataPathPicker from '@/components/common/DataPathPicker.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import { datasetColumns } from '@/utils/catalog'
import type { DatasetSpec, DerivedTable, Json } from '@/api/types'

const report = useReportStore()
const app = useAppStore()
const open = ref<Record<string, boolean>>({})
const argsText = ref<Record<string, string>>({})
const argsError = ref<Record<string, string>>({})
const editable = computed(() => report.mode === 'edit')
const merging = ref<DerivedTable | 'new'>()
/** 檢視資料：方便確認報表裡的資料對不對 */
const viewing = ref<{ name: string; kind: 'dataset' | 'view' }>()

function removeView(v: DerivedTable) {
  if (!report.spec || !confirm(tr('移除衍生資料表「{0}」？使用它的視覺效果會出錯。', v.name))) return
  report.spec.views = report.spec.views.filter(x => x !== v)
}

onMounted(() => { if (!app.catalog) void app.loadCatalog() })

function remove(ds: DatasetSpec) {
  if (!report.spec) return
  if (!confirm(tr('移除資料表「{0}」？使用它的視覺效果會出錯。', ds.name))) return
  report.spec.datasets = report.spec.datasets.filter(d => d !== ds)
}

function argsOf(ds: DatasetSpec) {
  return argsText.value[ds.name] ?? JSON.stringify(ds.args, null, 2)
}

function applyArgs(ds: DatasetSpec, text: string) {
  argsText.value[ds.name] = text
  try {
    ds.args = JSON.parse(text)
    delete argsError.value[ds.name]
  } catch (e) {
    argsError.value[ds.name] = tr('JSON 格式錯誤：') + (e as Error).message
  }
}

// ── 資料位置 ──
const pathFor = ref<DatasetSpec>()
/** 把參數中的 {{param}} 換成目前的報表參數值，選位置時才能真的呼叫 tool */
function resolvedArgs(ds: DatasetSpec): Record<string, Json> {
  const fill = (v: Json): Json => {
    if (typeof v === 'string') {
      const whole = /^\{\{\s*(\w+)\s*\}\}$/.exec(v)
      if (whole) return (report.params[whole[1]!] ?? v) as Json
      return v.replace(/\{\{\s*(\w+)\s*\}\}/g, (m, n) => String(report.params[n] ?? m))
    }
    if (Array.isArray(v)) return v.map(fill)
    if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k, fill(x as Json)]))
    return v
  }
  return fill(ds.args as Json) as Record<string, Json>
}
function applyPath(ds: DatasetSpec, path: string | null) {
  pathFor.value = undefined
  if ((ds.dataPath || null) === path) return
  if (path) ds.dataPath = path
  else delete ds.dataPath
  report.columnsReset()
  void report.loadDatasetFields(true)
  void report.run()
  app.notify('success', path ? tr('「{0}」改用 {1} 這一層的資料', ds.name, path) : tr('「{0}」改回自動判斷資料位置', ds.name))
}

function addParam() {
  report.spec?.parameters.push({ name: `param${(report.spec?.parameters.length ?? 0) + 1}`, type: 'string', label: '' })
}
</script>

<template>
  <div class="pane">
    <div class="pane-head">
      <h2>{{ tr('資料') }}</h2>
      <button class="btn-icon" :title="tr('關閉')" @click="report.pane = null"><Icon name="right" /></button>
    </div>
    <div class="pane-body">
      <section class="section">
        <h3>
          {{ tr('此報表的資料表') }}
          <button v-if="editable" class="btn sm" @click="report.showAddData = true"><Icon name="plus" :size="12" /> {{ tr('加入資料集') }}</button>
        </h3>
        <div v-if="!report.spec?.datasets.length" class="muted small">{{ tr('尚未加入資料。按「加入資料集」從既有的 MCP 資料來源挑選。') }}</div>
        <div v-for="ds in report.spec?.datasets ?? []" :key="ds.name" class="ds">
          <div class="ds-head" @click="open[ds.name] = !open[ds.name]">
            <Icon :name="open[ds.name] ? 'chevronDown' : 'chevronRight'" :size="12" />
            <Icon name="table" :size="14" />
            <b>{{ ds.name }}</b>
            <span class="muted small src">{{ app.sourceName(ds.source) }}</span>
            <button class="btn-icon sm" :title="tr('檢視資料')" @click.stop="viewing = { name: ds.name, kind: 'dataset' }"><Icon name="eye" :size="12" /></button>
            <button v-if="editable" class="btn-icon sm" :title="tr('移除')" @click.stop="remove(ds)"><Icon name="trash" :size="12" /></button>
          </div>
          <div v-if="open[ds.name]" class="ds-body">
            <ul class="fields">
              <li v-for="c in (report.datasetFields[ds.name]?.length ? report.datasetFields[ds.name] : ds.dataPath ? [] : datasetColumns(app.catalog, ds))" :key="c"><span class="sigma">Σ</span>{{ c }}</li>
            </ul>
            <div class="small muted">tool：<code>{{ ds.tool }}</code></div>
            <div v-if="ds.source !== 'uploads'" class="small muted path-line">
              <Icon name="folder" :size="12" /> {{ tr('資料位置：') }}<code v-if="ds.dataPath">{{ ds.dataPath }}</code><span v-else>{{ tr('自動') }}</span>
              <button v-if="editable" class="link small" @click="pathFor = ds">{{ tr('變更') }}</button>
            </div>
            <label class="field">
              <span>{{ tr('參數（JSON，可用 {0}參數{1}）', '{' + '{', '}' + '}') }}</span>
              <textarea class="code" rows="5" :value="argsOf(ds)" :disabled="!editable" spellcheck="false"
                        @change="e => applyArgs(ds, (e.target as HTMLTextAreaElement).value)" />
            </label>
            <div v-if="argsError[ds.name]" class="error small">{{ argsError[ds.name] }}</div>
          </div>
        </div>
      </section>

      <section class="section">
        <h3>
          {{ tr('合併資料表（手動融合）') }}
          <button v-if="editable" class="btn sm" :disabled="(report.spec?.datasets.length ?? 0) < 1" @click="merging = 'new'"><Icon name="plus" :size="12" /> {{ tr('合併') }}</button>
        </h3>
        <p class="muted small hint">{{ tr('像 Power BI 的「合併查詢」：選兩張資料表與對應鍵 JOIN（或上下附加），結果成為新的資料表，不需要 AI 也不需要寫 SQL。') }}</p>
        <div v-for="v in report.spec?.views ?? []" :key="v.name" class="ds-head view">
          <Icon name="model" :size="14" />
          <b>{{ v.name }}</b>
          <span class="muted small src">{{ v.merge ? `${v.merge.left} ⋈ ${v.merge.right}` : 'SQL' }}</span>
          <button class="btn-icon sm" :title="tr('檢視資料')" @click="viewing = { name: v.name, kind: 'view' }"><Icon name="eye" :size="12" /></button>
          <button v-if="editable && v.merge" class="btn-icon sm" :title="tr('編輯')" @click="merging = v"><Icon name="edit" :size="12" /></button>
          <button v-if="editable" class="btn-icon sm" :title="tr('移除')" @click="removeView(v)"><Icon name="trash" :size="12" /></button>
        </div>
      </section>

      <section class="section">
        <h3>{{ tr('報表參數') }}</h3>
        <div v-for="(p, i) in report.spec?.parameters ?? []" :key="i" class="param">
          <input v-model="p.name" :disabled="!editable" :placeholder="tr('名稱')" />
          <select v-model="p.type" :disabled="!editable">
            <option value="string">{{ tr('文字') }}</option><option value="number">{{ tr('數字') }}</option><option value="date">{{ tr('日期') }}</option>
          </select>
          <input v-model="p.label" :disabled="!editable" :placeholder="tr('顯示名稱')" />
          <input :value="p.default ?? ''" :disabled="!editable" :placeholder="tr('預設值')" @change="e => (p.default = (e.target as HTMLInputElement).value)" />
          <button v-if="editable" class="btn-icon sm" @click="report.spec?.parameters.splice(i, 1)"><Icon name="close" :size="12" /></button>
        </div>
        <button v-if="editable" class="btn sm" @click="addParam"><Icon name="plus" :size="12" /> {{ tr('新增參數') }}</button>
      </section>
    </div>
    <DataPathPicker v-if="pathFor" :source="pathFor.source" :tool="pathFor.tool" :args="resolvedArgs(pathFor)" :model-value="pathFor.dataPath"
                    :title="tr('選擇「{0}」的資料位置', pathFor.name)" @close="pathFor = undefined" @apply="p => pathFor && applyPath(pathFor, p)" />
    <DatasetViewer v-if="viewing" :name="viewing.name" :kind="viewing.kind" @close="viewing = undefined" />
    <MergeDialog v-if="merging" :view="merging === 'new' ? undefined : merging" @close="merging = undefined" />
  </div>
</template>

<style scoped>
.ds { border-bottom: 1px solid #F3F2F1; }
.ds-head { display: flex; align-items: center; gap: 6px; padding: 5px 2px; cursor: pointer; font-size: 12px; }
.ds-head:hover { background: #F3F2F1; }
.src { flex: 1; text-align: right; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.ds-body { padding: 4px 0 10px 20px; display: flex; flex-direction: column; gap: 6px; }
.fields { list-style: none; margin: 0; padding: 0; font-size: 12px; }
.fields li { padding: 2px 0; display: flex; gap: 6px; align-items: center; }
.sigma { color: var(--fg-3); width: 12px; font-size: 12px; }
.param { display: grid; grid-template-columns: 1fr 64px 1fr 1fr 20px; gap: 4px; margin-bottom: 4px; }
.param input, .param select { font-size: 12px; padding: 3px 4px; min-width: 0; }
.error { color: var(--danger); }
.hint { margin: 0 0 6px; line-height: 1.5; }
.view { cursor: default; }
.path-line { display: flex; align-items: center; gap: 4px; }
</style>
