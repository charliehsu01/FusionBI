<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { kindIcon } from '@/utils/catalog'
import { useAuthStore } from '@/stores/auth'
import ModelImportDialog from '@/components/model/ModelImportDialog.vue'
import { exportExcel, exportYaml } from '@/utils/modelImport'
import type { CatalogDataset, DatasetAnnotation, Relationship, SemanticModel } from '@/api/types'

const app = useAppStore()
const auth = useAuthStore()
const showImport = ref(false)
const showExport = ref(false)
const model = ref<SemanticModel>({ relationships: [], datasets: [], notes: '' })
const savedJson = ref('')
const selected = ref<CatalogDataset>()
const diagram = ref<HTMLDivElement>()
const lines = ref<{ x1: number; y1: number; x2: number; y2: number; c1: number; c2: number; i: number }[]>([])
const hover = ref<number>()
const sampleText = ref('')
const sampleError = ref<string>()
const draft = ref<Relationship>(emptyRel())

function emptyRel(): Relationship {
  return { from: { source: '', dataset: '', field: '' }, to: { source: '', dataset: '', field: '' }, cardinality: 'manyToOne' }
}

onMounted(async () => {
  model.value = await api.model()
  model.value.relationships ??= []
  model.value.datasets ??= []
  savedJson.value = normalized(model.value)
  if (!app.catalog) await app.loadCatalog()
  await layout()
  window.addEventListener('resize', layout)
})
onBeforeUnmount(() => window.removeEventListener('resize', layout))

const meaningful = (a: DatasetAnnotation) => !!(a.description || a.hidden || a.sampleArgs || Object.values(a.fieldDescriptions ?? {}).some(Boolean))
const normalized = (m: SemanticModel) => JSON.stringify({ ...m, datasets: m.datasets.filter(meaningful) })
const dirty = computed(() => normalized(model.value) !== savedJson.value)
const selAnn = ref<DatasetAnnotation>()
const datasets = computed(() => (app.catalog?.sources ?? []).flatMap(s => s.datasets.map(d => ({ ...d, kind: s.kind, sourceName: s.sourceName }))))
const fieldId = (source: string, dataset: string, field: string) => `${source}|${dataset}|${field}`

const linkedFields = computed(() => {
  const set = new Set<string>()
  for (const r of model.value.relationships) {
    set.add(fieldId(r.from.source, r.from.dataset, r.from.field))
    set.add(fieldId(r.to.source, r.to.dataset, r.to.field))
  }
  return set
})

/** 依欄位在畫面上的位置畫出關聯線 */
async function layout() {
  await nextTick()
  const root = diagram.value
  if (!root) return
  const box = root.getBoundingClientRect()
  const find = (id: string) => root.querySelector<HTMLElement>(`[data-field="${CSS.escape(id)}"]`)
  lines.value = model.value.relationships.flatMap((r, i) => {
    const a = find(fieldId(r.from.source, r.from.dataset, r.from.field))
    const b = find(fieldId(r.to.source, r.to.dataset, r.to.field))
    if (!a || !b) return []
    const ra = a.getBoundingClientRect(), rb = b.getBoundingClientRect()
    const ox = root.scrollLeft - box.left
    const oy = root.scrollTop - box.top
    const y1 = ra.top + ra.height / 2 + oy
    const y2 = rb.top + rb.height / 2 + oy
    if (Math.abs(ra.left - rb.left) < 40) {
      // 同一欄的兩張卡片：從左側繞出去
      const x1 = ra.left + ox, x2 = rb.left + ox
      return [{ x1, y1, x2, y2, c1: x1 - 60, c2: x2 - 60, i }]
    }
    const leftToRight = ra.left < rb.left
    const x1 = (leftToRight ? ra.right : ra.left) + ox
    const x2 = (leftToRight ? rb.left : rb.right) + ox
    const mid = (x1 + x2) / 2
    return [{ x1, y1, x2, y2, c1: mid, c2: mid, i }]
  })
}

watch(() => [model.value.relationships.length, app.catalog], layout, { deep: false })

function annotation(d: CatalogDataset): DatasetAnnotation {
  let a = model.value.datasets.find(x => x.source === d.source && x.dataset === d.key)
  if (!a) {
    a = { source: d.source, dataset: d.key, fieldDescriptions: {}, hidden: false }
    model.value.datasets.push(a)
  }
  a.fieldDescriptions ??= {}
  return a
}

function select(d: CatalogDataset) {
  selected.value = d
  const a = annotation(d)
  selAnn.value = a
  sampleText.value = a?.sampleArgs ? JSON.stringify(a.sampleArgs, null, 2) : ''
  sampleError.value = undefined
}

function setSample(text: string) {
  if (!selected.value) return
  sampleText.value = text
  try {
    annotation(selected.value).sampleArgs = text.trim() ? JSON.parse(text) : null
    sampleError.value = undefined
  } catch (e) {
    sampleError.value = (e as Error).message
  }
}

function fieldsOf(source: string, dataset: string) {
  return datasets.value.find(d => d.source === source && d.key === dataset)?.fields.map(f => f.name) ?? []
}

function addRelationship() {
  const r = draft.value
  if (!r.from.field || !r.to.field) return
  model.value.relationships.push(JSON.parse(JSON.stringify(r)))
  draft.value = emptyRel()
  void layout()
}

function removeRelationship(i: number) {
  model.value.relationships.splice(i, 1)
  void layout()
}

function pickDataset(side: 'from' | 'to', value: string) {
  const [source, dataset] = value.split('|')
  draft.value[side] = { source, dataset, field: '' }
}

async function save() {
  try {
    model.value = await api.saveModel({ ...model.value, datasets: model.value.datasets.filter(meaningful) })
    model.value.datasets ??= []
    savedJson.value = normalized(model.value)
    if (selected.value) selAnn.value = annotation(selected.value)
    app.notify('success', tr('模型已儲存，AI 與報表會使用新的關聯'))
    void app.loadCatalog(true)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

/** 匯入完成：換成存好的模型 */
function onImported(saved: SemanticModel) {
  model.value = saved
  model.value.relationships ??= []
  model.value.datasets ??= []
  savedJson.value = normalized(model.value)
  if (selected.value) select(selected.value)
  void layout()
}

const stamp = () => new Date().toISOString().slice(0, 10)

async function doExport(kind: 'excel' | 'yaml') {
  showExport.value = false
  if (kind === 'excel') {
    await exportExcel(model.value, app.catalog, tr('FusionBI-資料字典-{0}.xlsx', stamp()))
    return
  }
  const blob = new Blob([exportYaml(model.value, app.catalog)], { type: 'text/yaml;charset=utf-8' })
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = tr('FusionBI-定義檔-{0}.yaml', stamp())
  a.click()
  URL.revokeObjectURL(a.href)
}

const cardLabel = (c: string) => ({ manyToOne: tr('多對一 (*:1)'), oneToOne: tr('一對一 (1:1)'), oneToMany: tr('一對多 (1:*)'), manyToMany: tr('多對多 (*:*)') }[c] ?? c)
</script>

<template>
  <div class="model-view">
    <ModelImportDialog v-if="showImport" :model="model" @close="showImport = false" @applied="onImported" />
    <div class="toolbar">
      <h1>{{ tr('治理') }}</h1>
      <span class="muted small">{{ tr('資料治理（語意層）：定義跨資料來源的關聯、欄位說明與隱藏欄位。所有報表共用；篩選會沿關聯傳遞，Copilot 也依這裡的定義理解資料。') }}</span>
      <div class="spacer" />
      <button class="btn" :disabled="app.catalogLoading" @click="app.loadCatalog(true).then(layout)"><Icon name="refresh" :size="12" /> {{ tr('重新整理') }}</button>
      <button v-if="auth.isAdmin" class="btn" :title="tr('上傳資料字典或定義檔，一次匯入說明、關聯與指標')" @click="showImport = true"><Icon name="upload" :size="12" /> {{ tr('匯入定義') }}</button>
      <div class="export">
        <button class="btn" @click="showExport = !showExport"><Icon name="download" :size="12" /> {{ tr('匯出') }}</button>
        <div v-if="showExport" class="menu" @mouseleave="showExport = false">
          <button @click="doExport('excel')"><b>{{ tr('Excel 資料字典') }}</b><span>{{ tr('所有資料集與欄位，可當範本填寫後匯入') }}</span></button>
          <button @click="doExport('yaml')"><b>{{ tr('FusionBI 定義檔（YAML）') }}</b><span>{{ tr('完整定義：說明、關聯、指標、範例參數') }}</span></button>
        </div>
      </div>
      <button class="btn primary" :disabled="!dirty" @click="save"><Icon name="save" :size="12" /> {{ tr('儲存') }}</button>
    </div>

    <div class="body">
      <div ref="diagram" class="diagram" @scroll="layout">
        <svg class="lines">
          <g v-for="l in lines" :key="l.i" :class="{ hot: hover === l.i }" @mouseenter="hover = l.i" @mouseleave="hover = undefined">
            <path :d="`M${l.x1},${l.y1} C${l.c1},${l.y1} ${l.c2},${l.y2} ${l.x2},${l.y2}`" />
            <text :x="l.x1 + (l.c1 > l.x1 ? 6 : -14)" :y="l.y1 - 4">*</text>
            <text :x="l.x2 + (l.c2 < l.x2 ? -12 : 6)" :y="l.y2 - 4">1</text>
          </g>
        </svg>
        <div v-if="app.catalogLoading" class="muted pad"><span class="spinner sm" /> {{ tr('讀取資料來源…') }}</div>
        <div class="cards">
          <div v-for="s in app.catalog?.sources ?? []" :key="s.sourceId" class="column">
            <div class="col-head"><Icon :name="kindIcon[s.kind]" /> {{ s.sourceName }}</div>
            <div v-if="s.error" class="error small">{{ s.error }}</div>
            <div v-for="d in s.datasets" :key="d.key" class="card" :class="{ on: selected?.key === d.key && selected?.source === d.source }" @click="select(d)">
              <div class="card-title"><Icon name="table" :size="13" /> {{ d.name }}</div>
              <div class="card-fields">
                <div v-for="f in d.fields" :key="f.name" class="fld" :class="{ linked: linkedFields.has(fieldId(d.source, d.key, f.name)) }"
                     :data-field="fieldId(d.source, d.key, f.name)">
                  <span class="t">{{ f.role === 'measure' ? 'Σ' : '' }}</span>{{ f.name }}
                </div>
                <div v-if="!d.fields.length" class="muted small">{{ d.error ?? tr('無欄位資訊') }}</div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <aside class="props">
        <section class="section">
          <h3>{{ tr('關聯（{0}）', model.relationships.length) }}</h3>
          <div v-for="(r, i) in model.relationships" :key="i" class="rel" :class="{ hot: hover === i }" @mouseenter="hover = i" @mouseleave="hover = undefined">
            <div class="grow">
              <div><b>{{ r.from.dataset }}</b>.{{ r.from.field }}</div>
              <div class="muted small">→ <b>{{ r.to.dataset }}</b>.{{ r.to.field }} · {{ cardLabel(r.cardinality) }}</div>
            </div>
            <button class="btn-icon sm" :title="tr('刪除')" @click="removeRelationship(i)"><Icon name="trash" :size="12" /></button>
          </div>

          <div class="new-rel">
            <b class="small">{{ tr('新增關聯') }}</b>
            <select @change="e => pickDataset('from', (e.target as HTMLSelectElement).value)">
              <option value="">{{ tr('「多」端資料集…') }}</option>
              <option v-for="d in datasets" :key="d.source + d.key" :value="d.source + '|' + d.key">{{ d.sourceName }} / {{ d.name }}</option>
            </select>
            <select v-model="draft.from.field" :disabled="!draft.from.dataset">
              <option value="">{{ tr('欄位…') }}</option>
              <option v-for="f in fieldsOf(draft.from.source, draft.from.dataset)" :key="f" :value="f">{{ f }}</option>
            </select>
            <select @change="e => pickDataset('to', (e.target as HTMLSelectElement).value)">
              <option value="">{{ tr('「一」端資料集…') }}</option>
              <option v-for="d in datasets" :key="d.source + d.key" :value="d.source + '|' + d.key">{{ d.sourceName }} / {{ d.name }}</option>
            </select>
            <select v-model="draft.to.field" :disabled="!draft.to.dataset">
              <option value="">{{ tr('欄位…') }}</option>
              <option v-for="f in fieldsOf(draft.to.source, draft.to.dataset)" :key="f" :value="f">{{ f }}</option>
            </select>
            <select v-model="draft.cardinality">
              <option value="manyToOne">{{ tr('多對一 (*:1)') }}</option>
              <option value="oneToOne">{{ tr('一對一 (1:1)') }}</option>
              <option value="manyToMany">{{ tr('多對多 (*:*)') }}</option>
            </select>
            <button class="btn sm primary" :disabled="!draft.from.field || !draft.to.field" @click="addRelationship"><Icon name="plus" :size="12" /> {{ tr('加入') }}</button>
          </div>
        </section>

        <section v-if="selected && selAnn" class="section">
          <h3>{{ selected.name }}</h3>
          <label class="field"><span>{{ tr('說明（給 AI 看）') }}</span>
            <textarea v-model="selAnn.description" rows="2" :placeholder="selected.description" />
          </label>
          <label class="check"><input v-model="selAnn.hidden" type="checkbox" /> {{ tr('從目錄隱藏（AI 不會使用）') }}</label>
          <label class="field"><span>{{ tr('範例參數（推斷欄位 / Tableau 預設查詢用，JSON）') }}</span>
            <textarea class="code" rows="4" :value="sampleText" spellcheck="false" @change="e => setSample((e.target as HTMLTextAreaElement).value)" />
          </label>
          <div v-if="sampleError" class="error small">{{ sampleError }}</div>
          <div class="field"><span>{{ tr('欄位說明') }}</span></div>
          <div v-for="f in selected.fields" :key="f.name" class="fdesc">
            <span>{{ f.name }}</span>
            <input v-model="selAnn.fieldDescriptions[f.name]" :placeholder="f.description ?? tr('說明')" />
          </div>
        </section>

        <section class="section">
          <h3>{{ tr('業務說明 / 指標定義') }}</h3>
          <textarea v-model="model.notes" rows="7" class="notes" :placeholder="tr('例如：營收 = SUM(orders.amount)；毛利率 = 毛利 / 營收')" />
        </section>
      </aside>
    </div>
  </div>
</template>

<style scoped>
.model-view { flex: 1; display: flex; flex-direction: column; min-height: 0; }
.toolbar { display: flex; align-items: center; gap: 12px; padding: 10px 16px; background: #fff; border-bottom: 1px solid var(--line); }
.toolbar h1 { margin: 0; font-size: 18px; font-weight: 600; }
.spacer { flex: 1; }
.body { flex: 1; display: flex; min-height: 0; }
.diagram { flex: 1; position: relative; overflow: auto; background: #F3F2F1; background-image: radial-gradient(#D2D0CE 1px, transparent 1px); background-size: 16px 16px; }
.lines { position: absolute; top: 0; left: 0; width: 100%; height: 100%; min-width: 2000px; min-height: 1600px; pointer-events: none; }
.lines path { fill: none; stroke: #605E5C; stroke-width: 1.5; pointer-events: stroke; }
.lines g.hot path { stroke: var(--accent); stroke-width: 2.5; }
.lines text { font-size: 12px; fill: #605E5C; font-weight: 600; }
.cards { display: flex; gap: 120px; padding: 24px 32px; align-items: flex-start; position: relative; }
.column { display: flex; flex-direction: column; gap: 18px; min-width: 210px; }
.col-head { font-size: 12px; font-weight: 600; color: var(--fg-2); display: flex; align-items: center; gap: 6px; }
.card { background: #fff; border: 1px solid #C8C6C4; box-shadow: 0 1px 3px rgba(0, 0, 0, 0.1); cursor: pointer; width: 210px; }
.card.on { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
.card-title { background: #F3F2F1; padding: 6px 10px; font-size: 12px; font-weight: 600; border-bottom: 1px solid #E1DFDD; display: flex; gap: 6px; align-items: center; }
.card-fields { padding: 4px 0; max-height: 260px; overflow: auto; }
.fld { font-size: 12px; padding: 2px 10px; display: flex; gap: 4px; }
.fld.linked { background: #DEECF9; font-weight: 600; }
.t { width: 10px; color: var(--fg-3); }
.props { width: 300px; border-left: 1px solid var(--line); background: var(--pane-bg); overflow-y: auto; padding: 8px 12px; flex-shrink: 0; }
.rel { display: flex; gap: 6px; padding: 6px; font-size: 12px; border: 1px solid var(--line); background: #fff; margin-bottom: 4px; }
.rel.hot { border-color: var(--accent); }
.grow { flex: 1; min-width: 0; }
.new-rel { display: flex; flex-direction: column; gap: 4px; margin-top: 10px; padding: 8px; background: #fff; border: 1px dashed #C8C6C4; }
.new-rel select { font-size: 12px; }
.fdesc { display: grid; grid-template-columns: 90px 1fr; gap: 6px; align-items: center; font-size: 11px; margin-bottom: 3px; }
.fdesc span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.fdesc input { font-size: 11px; padding: 2px 4px; }
.notes { width: 100%; box-sizing: border-box; font-size: 12px; }
.check { display: flex; gap: 6px; font-size: 12px; align-items: center; margin: 4px 0 8px; }
.pad { padding: 16px; }
.error { color: var(--danger); }
.export { position: relative; }
.export .menu { position: absolute; right: 0; top: calc(100% + 4px); z-index: 20; background: #fff; border: 1px solid var(--line); box-shadow: 0 6px 18px rgba(0,0,0,.12); width: 300px; }
.export .menu button { display: flex; flex-direction: column; gap: 2px; width: 100%; text-align: left; padding: 8px 12px; border: 0; background: none; cursor: pointer; font: inherit; }
.export .menu button:hover { background: #F3F2F1; }
.export .menu span { font-size: 11px; color: var(--fg-2); }
</style>
