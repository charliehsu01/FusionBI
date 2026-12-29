<script setup lang="ts">
import { toCss } from '@/utils/uiScale'
import { tr } from '@/i18n'
import { computed, nextTick, onBeforeUnmount, ref } from 'vue'
import type { Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { useReportStore } from '@/stores/report'

/** 交叉分析篩選器：直式清單、橫向按鈕或下拉選單；可排序、可設定單選。 */
const props = defineProps<{ widget: WidgetSpec; result: VisualResult }>()
const report = useReportStore()
const search = ref('')

const layout = computed(() => props.widget.slicerStyle?.layout ?? 'vertical')
const single = computed(() => !!props.widget.slicerStyle?.single)

const collator = new Intl.Collator('zh-Hant', { numeric: true })
const values = computed<Scalar[]>(() => {
  const col = props.result.columns[0]?.name
  const list = col ? props.result.rows.map(r => r[col]) : []
  const sort = props.widget.slicerStyle?.sort ?? 'data'
  if (sort === 'data') return list
  const cmp = (a: Scalar, b: Scalar) =>
    a === null ? 1 : b === null ? -1 : typeof a === 'number' && typeof b === 'number' ? a - b : collator.compare(String(a), String(b))
  return [...list].sort((a, b) => (sort === 'asc' ? cmp(a, b) : -cmp(a, b)))
})
const shown = computed(() => values.value.filter(v => !search.value || String(v).toLowerCase().includes(search.value.toLowerCase())))
const selected = computed(() => (props.widget.field ? report.slicers[props.widget.field] ?? [] : []))
const label = (v: Scalar) => (v === null || v === undefined || v === '' ? tr('(空白)') : String(v))

function toggle(v: Scalar) {
  if (!props.widget.field) return
  const cur = selected.value
  const on = cur.includes(v)
  report.setSlicer(props.widget.field, single.value ? (on ? [] : [v]) : on ? cur.filter(x => x !== v) : [...cur, v])
  if (single.value && layout.value === 'dropdown') open.value = false
}
function clear() {
  if (props.widget.field) report.setSlicer(props.widget.field, [])
}

// ── 下拉選單：浮在最上層，不會被視覺效果的框框切掉 ──
const open = ref(false)
const trigger = ref<HTMLButtonElement>()
const pos = ref({ left: 0, top: 0, width: 200 })
async function toggleOpen() {
  open.value = !open.value
  if (!open.value) return
  await nextTick()
  const r = trigger.value!.getBoundingClientRect()
  const below = window.innerHeight - r.bottom
  // 座標是實際像素，設定位置前換回 CSS 像素（介面有放大時）
  pos.value = { left: toCss(r.left), top: toCss(below > 260 ? r.bottom + 2 : Math.max(8, r.top - 262)), width: Math.max(toCss(r.width), 180) }
}
function onDocDown(e: MouseEvent) {
  const t = e.target as HTMLElement
  if (open.value && !t.closest('.slicer-pop') && !trigger.value?.contains(t)) open.value = false
}
document.addEventListener('mousedown', onDocDown)
onBeforeUnmount(() => document.removeEventListener('mousedown', onDocDown))

const summary = computed(() =>
  selected.value.length === 0 ? tr('全部') : selected.value.length === 1 ? label(selected.value[0]) : tr('已選 {0} 項', selected.value.length))
</script>

<template>
  <!-- 直式清單 -->
  <div v-if="layout === 'vertical'" class="slicer">
    <input v-if="values.length > 8" v-model="search" class="search" :placeholder="tr('搜尋')" />
    <ul>
      <li v-for="v in shown" :key="String(v)" :class="{ on: selected.includes(v) }" @click="toggle(v)">
        <span class="box" :class="{ radio: single }" />{{ label(v) }}
      </li>
    </ul>
    <button v-if="selected.length" class="clear" @click="clear">{{ tr('清除選取（{0}）', selected.length) }}</button>
  </div>

  <!-- 橫向按鈕：一排放不下會換行 -->
  <div v-else-if="layout === 'horizontal'" class="slicer h">
    <div class="tiles">
      <button v-for="v in values" :key="String(v)" class="tile" :class="{ on: selected.includes(v) }" @click="toggle(v)">{{ label(v) }}</button>
      <button v-if="selected.length" class="tile clear-tile" :title="tr('清除選取')" @click="clear">{{ tr('✕ 清除') }}</button>
    </div>
  </div>

  <!-- 下拉選單 -->
  <div v-else class="slicer d">
    <button ref="trigger" class="dd" :class="{ active: selected.length }" @click="toggleOpen">
      <span class="dd-text">{{ summary }}</span><span class="caret">▾</span>
    </button>
    <Teleport to="body">
      <div v-if="open" class="slicer-pop" :style="{ left: pos.left + 'px', top: pos.top + 'px', width: pos.width + 'px' }">
        <input v-if="values.length > 8" v-model="search" class="search" :placeholder="tr('搜尋')" />
        <ul>
          <li v-for="v in shown" :key="String(v)" :class="{ on: selected.includes(v) }" @click="toggle(v)">
            <span class="box" :class="{ radio: single }" />{{ label(v) }}
          </li>
        </ul>
        <button v-if="selected.length" class="clear" @click="clear">{{ tr('清除選取（{0}）', selected.length) }}</button>
      </div>
    </Teleport>
  </div>
</template>

<style scoped>
.slicer { flex: 1; display: flex; flex-direction: column; min-height: 0; gap: 4px; }
.search { font-size: 12px; padding: 3px 6px; }
ul { list-style: none; margin: 0; padding: 0; overflow: auto; flex: 1; min-height: 0; }
li { display: flex; align-items: center; gap: 8px; padding: 3px 2px; font-size: 12px; cursor: pointer; border-radius: 2px; }
li:hover { background: var(--rt-line-2, #F3F2F1); }
.box { width: 12px; height: 12px; border: 1px solid var(--rt-text-2, #605E5C); border-radius: 2px; flex-shrink: 0; }
.box.radio { border-radius: 50%; }
li.on .box { background: var(--rt-accent, #252423); border-color: var(--rt-accent, #252423); box-shadow: inset 0 0 0 2px var(--rt-card, #fff); }
.clear { align-self: flex-start; border: none; background: none; color: var(--rt-accent, var(--accent)); font-size: 11px; padding: 0; cursor: pointer; }

/* 橫向按鈕 */
.h { justify-content: center; overflow: auto; }
.tiles { display: flex; flex-wrap: wrap; gap: 6px; align-content: flex-start; }
.tile { font: inherit; font-size: 12px; padding: 4px 12px; border: 1px solid var(--rt-line, #C8C6C4); background: var(--rt-card, #fff); color: var(--rt-text, #252423); border-radius: 2px; cursor: pointer; white-space: nowrap; }
.tile:hover { border-color: var(--rt-accent, #252423); }
.tile.on { background: var(--rt-accent, #252423); border-color: var(--rt-accent, #252423); color: #fff; }
.clear-tile { border-style: dashed; color: var(--rt-text-2, #605E5C); }

/* 下拉選單 */
.d { justify-content: center; }
.dd { font: inherit; font-size: 13px; display: flex; align-items: center; justify-content: space-between; gap: 8px; width: 100%; padding: 5px 8px; border: 1px solid var(--rt-line, #C8C6C4); background: var(--rt-card, #fff); color: var(--rt-text, #252423); cursor: pointer; border-radius: 2px; text-align: left; }
.dd.active { border-color: var(--rt-accent, #252423); }
.dd-text { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.caret { color: var(--rt-text-2, #605E5C); font-size: 11px; }
</style>

<style>
.slicer-pop { position: fixed; z-index: 400; background: #fff; border: 1px solid #C8C6C4; box-shadow: 0 6px 20px rgba(0, 0, 0, 0.18); padding: 6px; display: flex; flex-direction: column; gap: 4px; max-height: 260px; }
.slicer-pop ul { list-style: none; margin: 0; padding: 0; overflow: auto; }
.slicer-pop li { display: flex; align-items: center; gap: 8px; padding: 4px 4px; font-size: 12px; cursor: pointer; border-radius: 2px; }
.slicer-pop li:hover { background: #F3F2F1; }
.slicer-pop .box { width: 12px; height: 12px; border: 1px solid #605E5C; border-radius: 2px; flex-shrink: 0; }
.slicer-pop .box.radio { border-radius: 50%; }
.slicer-pop li.on .box { background: #252423; border-color: #252423; box-shadow: inset 0 0 0 2px #fff; }
.slicer-pop .search { font-size: 12px; padding: 3px 6px; }
.slicer-pop .clear { align-self: flex-start; border: none; background: none; color: #0F6CBD; font-size: 11px; padding: 0; cursor: pointer; }
</style>
