<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Modal from './Modal.vue'
import Icon from './Icon.vue'
import ErrorHint from './ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import { api, errorMessage } from '@/api/client'
import type { DataShape, DataShapeNode, Json, VisualResult, WidgetSpec } from '@/api/types'

/**
 * 資料位置選擇器：把 tool 的回傳內容當成資料夾瀏覽，選要用哪一層當成資料表。
 * 物件 = 資料夾、清單 = 表格（每一筆是一列），右邊即時預覽選到的那一層。
 */
const props = defineProps<{ source: string; tool: string; args: Record<string, Json>; modelValue?: string | null; title?: string }>()
const emit = defineEmits<{ close: []; apply: [path: string | null] }>()

const shape = ref<DataShape>()
const loadError = ref<string>()
const loading = ref(true)
/** null = 自動 */
const selected = ref<string | null>(props.modelValue || null)
const expanded = ref<Set<string>>(new Set())
/** 右邊改看 tool 實際回傳的原始內容 */
const showRaw = ref(false)
/** 整份回傳解析不出結構（不是 JSON） */
const flat = computed(() => shape.value?.root.kind === 'value')

onMounted(async () => {
  try {
    shape.value = await api.explore(props.source, props.tool, props.args)
    // 預設展開到目前選的（或自動找到的）那一層
    openTo(selected.value ?? shape.value.autoPath ?? '')
    expanded.value.add('')
  } catch (e) {
    loadError.value = errorMessage(e)
  } finally {
    loading.value = false
  }
  void runPreview()
})

/** 把路徑上的每一層都展開 */
function openTo(path: string) {
  const parts = path.split('/').filter(Boolean)
  let p = ''
  expanded.value.add('')
  for (const seg of parts) { p += '/' + seg; expanded.value.add(p) }
  expanded.value = new Set(expanded.value)
}

interface Row { node: DataShapeNode; depth: number; isItem: boolean }
/** 樹狀攤平成清單（只列展開中的） */
const rows = computed<Row[]>(() => {
  const out: Row[] = []
  const walk = (n: DataShapeNode, depth: number, isItem: boolean) => {
    out.push({ node: n, depth, isItem })
    if (!expanded.value.has(n.path)) return
    for (const c of n.children) walk(c, depth + 1, n.kind === 'array')
  }
  if (shape.value) walk(shape.value.root, 0, false)
  return out
})

const hasChildren = (n: DataShapeNode) => n.children.length > 0
function toggle(n: DataShapeNode) {
  const s = new Set(expanded.value)
  if (s.has(n.path)) s.delete(n.path)
  else s.add(n.path)
  expanded.value = s
}
const selectable = (n: DataShapeNode) => n.kind !== 'value'
function pick(n: DataShapeNode) {
  if (!selectable(n)) return
  selected.value = n.path
  if (hasChildren(n) && !expanded.value.has(n.path)) toggle(n)
  void runPreview()
}
function pickAuto() {
  selected.value = null
  if (shape.value?.autoPath) openTo(shape.value.autoPath)
  void runPreview()
}

/** 自動會拿哪裡；拿到的是一組欄位（不是清單）時，整組會變成一列 */
const autoLabel = computed(() => {
  const s = shape.value
  if (!s) return '…'
  if (s.autoPath === null) return tr('整份當成一列')
  if (s.autoPath === '') return tr('最外層的清單')
  return find(s.root, s.autoPath)?.kind === 'object' ? tr('{0}（整組當成一列）', s.autoPath) : s.autoPath
})

const effectivePath = computed(() => selected.value ?? shape.value?.autoPath ?? '')
/** 麵包屑：回傳內容 › data › data */
const crumbs = computed(() => {
  const out = [{ name: tr('回傳內容'), path: '' }]
  let p = ''
  for (const seg of effectivePath.value.split('/').filter(Boolean)) {
    p += '/' + seg
    out.push({ name: /^\d+$/.test(seg) ? tr('第 {0} 筆', Number(seg) + 1) : seg.replace(/~1/g, '/').replace(/~0/g, '~'), path: p })
  }
  return out
})
function crumb(path: string) {
  const n = find(shape.value?.root, path)
  if (n) pick(n)
}
function find(n: DataShapeNode | undefined, path: string): DataShapeNode | undefined {
  if (!n) return undefined
  if (n.path === path) return n
  for (const c of n.children) { const f = find(c, path); if (f) return f }
  return undefined
}

function describe(n: DataShapeNode, isItem: boolean): string {
  if (n.kind === 'array') return tr('{0} 筆', n.count ?? 0) + (n.children.length ? '' : n.preview ? `：${n.preview}` : '')
  if (n.kind === 'object') return isItem ? tr('每一筆的欄位') : tr('{0} 個項目', n.count ?? 0)
  return n.preview ?? ''
}
const icon = (n: DataShapeNode) => (n.kind === 'array' ? 'table' : n.kind === 'object' ? 'folder' : 'braces')

// ── 預覽 ──
const preview = ref<VisualResult>()
const previewRows = ref<number>()
const previewError = ref<string>()
const previewing = ref(false)
let seq = 0
async function runPreview() {
  const my = ++seq
  previewing.value = true
  previewError.value = undefined
  try {
    const r = await api.preview(props.source, props.tool, props.args, 'SELECT * FROM data LIMIT 50', selected.value)
    if (my !== seq) return
    if (r.result.error) { previewError.value = r.result.error; preview.value = undefined }
    else { preview.value = r.result; previewRows.value = r.datasets[0]?.rowCount }
  } catch (e) {
    if (my !== seq) return
    previewError.value = errorMessage(e)
    preview.value = undefined
  } finally {
    if (my === seq) previewing.value = false
  }
}
const widget: WidgetSpec = { id: 'path-preview', type: 'table', title: '', sql: '', width: 12, height: 6 }
</script>

<template>
  <Modal :title="title ?? tr('選擇資料位置')" width="1040px" @close="emit('close')">
    <p class="muted small intro">
      {{ tr('tool 回傳的內容可能有好幾層。像選資料夾一樣，挑出要當成資料表的那一層：') }}
      <span class="legend"><Icon name="folder" :size="12" /> {{ tr('一組欄位') }}</span>
      <span class="legend"><Icon name="table" :size="12" /> {{ tr('清單（每一筆變成一列）') }}</span>
    </p>
    <div class="layout">
      <div class="tree">
        <div class="auto" :class="{ on: selected === null }" @click="pickAuto">
          <Icon name="sparkle" :size="13" />
          <span><b>{{ tr('自動') }}</b>{{ tr('（建議）') }}<br><span class="muted small">{{ autoLabel }}</span></span>
        </div>
        <div v-if="loading" class="muted small pad"><span class="spinner sm" /> {{ tr('呼叫 tool 讀取回傳內容…') }}</div>
        <ErrorHint v-else-if="loadError" :error="loadError" />
        <div v-else-if="flat" class="flat-hint small">
          <Icon name="warning" :size="13" /> {{ tr('回傳內容看起來不是 JSON，無法往下展開。按右上角「原始回傳」看 tool 實際回傳了什麼；可以把內容貼給管理員或開發者確認格式。') }}
        </div>
        <div v-for="r in rows" :key="r.node.path" class="node"
             :class="{ on: selected === r.node.path, auto: selected === null && shape?.autoPath === r.node.path, leaf: !selectable(r.node), item: r.isItem }"
             :style="{ paddingLeft: 6 + r.depth * 16 + 'px' }" :title="r.node.path || '/'" @click="pick(r.node)">
          <button class="caret" :class="{ hide: !hasChildren(r.node) }" @click.stop="toggle(r.node)">
            <Icon :name="expanded.has(r.node.path) ? 'chevronDown' : 'chevronRight'" :size="11" />
          </button>
          <Icon :name="icon(r.node)" :size="13" class="ic" />
          <span class="name">{{ r.node.name }}</span>
          <span v-if="r.node.fromString" class="tag" :title="tr('這一層原本是一段 JSON 文字，系統會自動解開')">{{ tr('JSON 文字') }}</span>
          <span class="desc">{{ describe(r.node, r.isItem) }}</span>
        </div>
      </div>
      <div class="right">
        <div class="crumbs">
          <template v-for="(c, i) in crumbs" :key="c.path">
            <span v-if="i" class="sep">›</span>
            <a href="#" @click.prevent="crumb(c.path)">{{ c.name }}</a>
          </template>
          <span v-if="selected === null" class="badge">{{ tr('自動') }}</span>
          <button v-if="shape?.raw" class="link small raw-btn" @click="showRaw = !showRaw">{{ showRaw ? tr('回到預覽') : tr('原始回傳') }}</button>
        </div>
        <pre v-if="showRaw && shape?.raw" class="raw">{{ shape.raw }}</pre>
        <template v-else>
        <div class="muted small">
          <template v-if="previewing"><span class="spinner sm" /> {{ tr('取資料中…') }}</template>
          <template v-else-if="preview">{{ tr('共 {0} 列、{1} 個欄位{2}', previewRows?.toLocaleString(), preview.columns.length, (previewRows ?? 0) > 50 ? tr('，顯示前 50 列') : '') }}</template>
        </div>
        <ErrorHint v-if="previewError && !previewing" :error="previewError" />
        <div v-else-if="preview && !previewing" class="grid-wrap"><TableVisual :widget="widget" :result="preview" /></div>
        </template>
      </div>
    </div>
    <template #footer>
      <span class="muted small foot-hint">{{ tr('tool 的回傳格式改變時，指定的位置可能找不到；改回「自動」或重新選擇即可。') }}</span>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="previewing || !!previewError" @click="emit('apply', selected)">{{ tr('使用這個位置') }}</button>
    </template>
  </Modal>
</template>

<style scoped>
.intro { margin: 0 0 10px; display: flex; flex-wrap: wrap; gap: 4px 12px; align-items: center; }
.legend { display: inline-flex; align-items: center; gap: 4px; }
.layout { display: grid; grid-template-columns: 360px 1fr; gap: 14px; height: calc(56 * var(--vh, 1vh)); min-height: 320px; }
.tree { border: 1px solid var(--line); border-radius: 4px; overflow: auto; padding: 4px 0; font-size: 12px; }
.auto { display: flex; gap: 8px; align-items: flex-start; padding: 6px 10px; margin: 0 4px 4px; border-radius: 4px; cursor: pointer; border: 1px dashed var(--line); }
.auto.on { background: #DEECF9; border-color: var(--accent, #0078D4); }
.node { display: flex; align-items: center; gap: 4px; padding: 3px 8px 3px 6px; cursor: pointer; white-space: nowrap; }
.node:hover { background: #F3F2F1; }
.node.on { background: #DEECF9; font-weight: 600; }
.node.auto { box-shadow: inset 3px 0 0 var(--accent, #0078D4); }
.node.leaf { cursor: default; color: var(--fg-2, #605E5C); }
.node.leaf:hover { background: transparent; }
.node.item .name { font-style: italic; }
.caret { border: 0; background: transparent; padding: 0; width: 14px; display: flex; cursor: pointer; color: inherit; }
.caret.hide { visibility: hidden; }
.ic { flex: none; color: #605E5C; }
.node:not(.leaf) .ic { color: #C19C00; }
.node .name { flex: none; }
.desc { color: var(--fg-3, #8A8886); overflow: hidden; text-overflow: ellipsis; min-width: 0; flex: 1; font-weight: 400; }
.tag { font-size: 11px; padding: 0 4px; border-radius: 3px; background: #FFF4CE; color: #8A6A00; font-weight: 400; }
.right { display: flex; flex-direction: column; gap: 6px; min-width: 0; min-height: 0; }
.crumbs { display: flex; align-items: center; gap: 4px; flex-wrap: wrap; font-size: 13px; }
.crumbs a { color: var(--accent, #0078D4); text-decoration: none; }
.crumbs a:hover { text-decoration: underline; }
.sep { color: var(--fg-3, #8A8886); }
.badge { font-size: 12px; padding: 0 6px; border-radius: 8px; background: #DEECF9; color: #005A9E; }
.grid-wrap { flex: 1; min-height: 0; overflow: auto; border: 1px solid var(--line); }
.pad { padding: 8px 10px; }
.flat-hint { margin: 6px 8px; padding: 8px 10px; background: #FFF4CE; border-radius: 4px; line-height: 1.6; display: flex; gap: 6px; align-items: flex-start; }
.raw-btn { margin-left: auto; }
.raw { flex: 1; min-height: 0; overflow: auto; margin: 0; padding: 10px 12px; background: #FAF9F8; border: 1px solid var(--line); font: 12px/1.5 ui-monospace, SFMono-Regular, Menlo, monospace; white-space: pre-wrap; word-break: break-all; }
.foot-hint { margin-right: auto; align-self: center; }
</style>
