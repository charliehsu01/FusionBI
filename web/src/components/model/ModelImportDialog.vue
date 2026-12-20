<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import type { SemanticModel } from '@/api/types'
import { exportExcel, parseDefinitionFile, planImport, type ImportMode, type ModelDefinition } from '@/utils/modelImport'

/** 匯入資料治理定義：上傳 → 預覽差異 → 合併或覆蓋 → 儲存 */
const props = defineProps<{ model: SemanticModel }>()
const emit = defineEmits<{ close: []; applied: [model: SemanticModel] }>()
const app = useAppStore()

const fileName = ref<string>()
const def = ref<ModelDefinition>()
const parseError = ref<string>()
const mode = ref<ImportMode>('merge')
const saving = ref(false)
const saveError = ref<string>()
const dragging = ref(false)
const showSame = ref(false)

const plan = computed(() => (def.value ? planImport(def.value, props.model, app.catalog, mode.value) : undefined))
const summary = computed(() => {
  const p = plan.value
  if (!p) return undefined
  return {
    updated: p.datasets.filter(d => d.status === 'update').length,
    fields: p.datasets.reduce((n, d) => n + d.fieldsChanged, 0),
    same: p.datasets.filter(d => d.status === 'same').length,
    missing: p.datasets.filter(d => d.status === 'notFound' || d.status === 'ambiguous').length,
    relAdded: p.relationships.filter(r => r.status === 'add').length,
    relSkipped: p.relationships.filter(r => r.status !== 'add').length,
  }
})
const hasChanges = computed(() => {
  const p = plan.value
  return !!p && (p.datasets.some(d => d.status === 'update') || p.relationships.some(r => r.status === 'add') || p.notesChanged || p.removedRelationships > 0)
})
const rows = computed(() => (plan.value?.datasets ?? []).filter(d => showSame.value || d.status !== 'same'))

watch(mode, () => (saveError.value = undefined))

async function load(file: File | undefined) {
  if (!file) return
  fileName.value = file.name
  def.value = undefined
  parseError.value = undefined
  saveError.value = undefined
  try {
    def.value = await parseDefinitionFile(file)
    if (!def.value.datasets.length && !def.value.relationships.length && !def.value.metrics.length && !def.value.notes)
      parseError.value = '檔案裡沒有讀到任何定義。'
  } catch (e) {
    parseError.value = (e as Error).message
  }
}

function onDrop(e: DragEvent) {
  dragging.value = false
  void load(e.dataTransfer?.files?.[0])
}

async function apply() {
  if (!plan.value) return
  saving.value = true
  saveError.value = undefined
  try {
    const saved = await api.saveModel(plan.value.result)
    emit('applied', saved)
    app.notify('success', `已匯入「${fileName.value}」的定義`)
    // 目錄上的說明是讀取時套上去的，重新取一次就會看到新的說明
    void app.loadCatalog(false)
    emit('close')
  } catch (e) {
    saveError.value = errorMessage(e)
  } finally {
    saving.value = false
  }
}

const template = () => exportExcel({ relationships: [], datasets: [], notes: '' }, app.catalog, 'FusionBI-資料字典範本.xlsx')

const statusText = { update: '更新', same: '不變', notFound: '找不到', ambiguous: '名稱重複' } as const
</script>

<template>
  <Modal title="匯入資料治理定義" width="820px" @close="emit('close')">
    <div class="intro muted small">
      上傳定義檔，一次匯入資料集與欄位說明、關聯和指標定義。AI 寫 SQL、選圖時都會參考這些說明。
      匯入只會改 FusionBI 裡的說明，不會改到 MCP server 本身。
    </div>

    <label class="drop" :class="{ on: dragging }" @dragover.prevent="dragging = true" @dragleave="dragging = false" @drop.prevent="onDrop">
      <input type="file" accept=".yaml,.yml,.json,.xlsx,.csv,.tsv,.txt" @change="e => load((e.target as HTMLInputElement).files?.[0])" />
      <Icon name="upload" :size="20" />
      <div>
        <b>{{ fileName ?? '選擇檔案或拖曳到這裡' }}</b>
        <div class="muted small">
          支援：Excel / CSV 資料字典、FusionBI 定義檔（.yaml / .json）、dbt <code>schema.yml</code>、Google Toolbox <code>tools.yaml</code>
        </div>
      </div>
    </label>
    <div class="links small">
      沒有現成的檔案？
      <button class="link" @click="template">下載 Excel 範本</button>（已列出目前所有資料集與欄位，填好「欄位說明」再上傳即可）
    </div>

    <ErrorHint v-if="parseError" :error="parseError" />

    <template v-if="def && plan && summary && !parseError">
      <div class="detected small">偵測到：<b>{{ def.format }}</b> · {{ def.datasets.length }} 個資料集 · {{ def.relationships.length }} 個關聯 · {{ def.metrics.length }} 個指標</div>

      <div class="modes">
        <label :class="{ on: mode === 'merge' }"><input v-model="mode" type="radio" value="merge" />
          <span><b>合併</b>（建議）<br /><span class="muted small">只更新檔案裡有填的項目，其他說明與關聯保留</span></span>
        </label>
        <label :class="{ on: mode === 'replace' }"><input v-model="mode" type="radio" value="replace" />
          <span><b>覆蓋</b><br /><span class="muted small">先清除目前所有說明、關聯與指標，只保留檔案內容（範例參數保留）</span></span>
        </label>
      </div>

      <div class="chips">
        <span class="chip ok">更新 {{ summary.updated }} 個資料集</span>
        <span class="chip ok">{{ summary.fields }} 個欄位說明</span>
        <span v-if="summary.relAdded" class="chip ok">新增 {{ summary.relAdded }} 個關聯</span>
        <span v-if="plan.notesChanged" class="chip ok">指標 / 筆記更新</span>
        <span v-if="summary.same" class="chip">{{ summary.same }} 個不變</span>
        <span v-if="summary.missing" class="chip warn">{{ summary.missing }} 個找不到對應資料集</span>
        <span v-if="plan.removedRelationships" class="chip warn">移除 {{ plan.removedRelationships }} 個關聯</span>
      </div>

      <table class="grid">
        <thead><tr><th>檔案中的資料集</th><th>對應到</th><th>變更</th><th>狀態</th></tr></thead>
        <tbody>
          <tr v-for="(d, i) in rows" :key="i" :class="d.status">
            <td><code>{{ d.def.source ? d.def.source + ' / ' : '' }}{{ d.def.dataset }}</code></td>
            <td>{{ d.target?.label ?? (d.candidates?.length ? '多個同名：' + d.candidates.join('、') : '—') }}</td>
            <td class="small">
              <template v-if="d.target">
                <span v-if="d.descriptionChanged">資料集說明 · </span>
                <span v-if="d.fieldsChanged">{{ d.fieldsChanged }} 個欄位說明 · </span>
                <span v-if="d.hiddenChanged">隱藏 · </span>
                <span v-if="d.sampleArgsChanged">範例參數 · </span>
                <span v-if="d.unknownFields.length" class="warn-text" :title="d.unknownFields.join('、')">{{ d.unknownFields.length }} 個欄位目前資料裡沒有（仍會匯入）</span>
              </template>
              <span v-else-if="d.status === 'ambiguous'" class="warn-text">請在檔案加上「資料來源」欄區分</span>
              <span v-else class="warn-text">目前的資料來源沒有這個資料集，會略過</span>
            </td>
            <td><span class="st" :class="d.status">{{ statusText[d.status] }}</span></td>
          </tr>
          <tr v-if="!rows.length"><td colspan="4" class="muted">沒有需要變更的資料集。</td></tr>
        </tbody>
      </table>
      <button v-if="summary.same" class="link small" @click="showSame = !showSame">{{ showSame ? '隱藏' : '顯示' }}不變的資料集</button>

      <div v-if="plan.relationships.length" class="rels small">
        <b>關聯</b>
        <div v-for="(r, i) in plan.relationships" :key="i" :class="r.status">
          <code>{{ r.label }}</code> — {{ r.status === 'add' ? '新增' : r.status === 'exists' ? '已存在' : '略過（' + r.reason + '）' }}
        </div>
      </div>

      <ul v-if="def.warnings.length" class="warnings small">
        <li v-for="(w, i) in def.warnings" :key="i">{{ w }}</li>
      </ul>
      <ErrorHint v-if="saveError" :error="saveError" />
    </template>

    <template #footer>
      <button class="btn" @click="emit('close')">取消</button>
      <button class="btn primary" :disabled="!hasChanges || saving" @click="apply">
        <span v-if="saving" class="spinner sm" /> {{ mode === 'replace' ? '覆蓋並儲存' : '套用並儲存' }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.intro { margin-bottom: 12px; line-height: 1.6; }
.drop { display: flex; align-items: center; gap: 14px; border: 1.5px dashed var(--line-strong, #C8C6C4); padding: 18px; cursor: pointer; background: #FAF9F8; }
.drop.on { border-color: var(--accent); background: #F3F9FF; }
.drop input { display: none; }
.links { margin: 8px 0 12px; color: var(--fg-2); }
.detected { margin: 12px 0 8px; }
.modes { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; margin-bottom: 10px; }
.modes label { display: flex; gap: 8px; align-items: flex-start; border: 1px solid var(--line); padding: 8px 10px; cursor: pointer; line-height: 1.5; }
.modes label.on { border-color: var(--accent); background: #F3F9FF; }
.chips { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 10px; }
.chip { font-size: 12px; padding: 2px 8px; background: #F3F2F1; border-radius: 10px; }
.chip.ok { background: #DFF6DD; color: #0B5A0B; }
.chip.warn { background: #FFF4CE; color: #8A6100; }
.grid { width: 100%; border-collapse: collapse; font-size: 12px; }
.grid th, .grid td { text-align: left; padding: 5px 8px; border-bottom: 1px solid var(--line); vertical-align: top; }
.grid th { background: #FAF9F8; font-weight: 600; }
.grid tr.notFound td, .grid tr.ambiguous td { color: var(--fg-3, #8A8886); }
.st { font-size: 11px; padding: 1px 6px; border-radius: 2px; white-space: nowrap; }
.st.update { background: #DFF6DD; color: #0B5A0B; }
.st.same { background: #F3F2F1; color: #605E5C; }
.st.notFound, .st.ambiguous { background: #FFF4CE; color: #8A6100; }
.warn-text { color: #8A6100; }
.rels { margin-top: 12px; display: grid; gap: 2px; }
.rels .unresolved { color: #8A6100; }
.rels .exists { color: var(--fg-3, #8A8886); }
.warnings { margin: 10px 0 0; padding-left: 18px; color: #8A6100; }
</style>
