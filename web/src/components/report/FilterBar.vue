<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import FilterEditor from '@/components/panes/FilterEditor.vue'
import { useReportStore } from '@/stores/report'
import type { FilterSpec, ReportParameter } from '@/api/types'

/**
 * Tableau 風格的篩選列：放在畫布上方，一列顯示參數、報表篩選（膠囊）與作用中的交叉篩選。
 * 改了就自動套用，不需要按「套用」。
 */
/** viewer：發佈 / 嵌入畫面（沒有編輯模式；沒有任何篩選時整條不顯示） */
const props = defineProps<{ viewer?: boolean }>()
const report = useReportStore()
const editable = computed(() => report.mode === 'edit')
const openIdx = ref<number>()
const bar = ref<HTMLDivElement>()

onMounted(() => {
  void report.loadDatasetFields()
  document.addEventListener('mousedown', onOutside)
})
onBeforeUnmount(() => document.removeEventListener('mousedown', onOutside))

// ── 參數：開始 / 結束日期合併成一個日期區間 ──
const params = computed(() => report.spec?.parameters ?? [])
const isStart = (p: ReportParameter) => p.type === 'date' && /start|from|begin|開始/i.test(p.name)
const isEnd = (p: ReportParameter) => p.type === 'date' && /end|to$|until|結束/i.test(p.name)
const range = computed(() => {
  const s = params.value.find(isStart)
  const e = params.value.find(isEnd)
  return s && e ? { s, e } : undefined
})
const others = computed(() => params.value.filter(p => !range.value || (p !== range.value.s && p !== range.value.e)))

let timer: ReturnType<typeof setTimeout> | undefined
function rerun(delay = 500) {
  clearTimeout(timer)
  timer = setTimeout(() => void report.run(), delay)
}
function setParam(name: string, v: string) {
  report.params = { ...report.params, [name]: v }
  rerun()
}

// ── 報表篩選（膠囊） ──
const filters = computed(() => report.spec?.filters ?? [])
const short = (f: string) => f.split('.').pop() || f

function summary(f: FilterSpec) {
  if (!f.field) return { name: tr('新篩選'), text: tr('選擇欄位') }
  const name = short(f.field)
  const v = f.values.filter(x => x !== null && x !== '')
  if (!v.length) return { name, text: tr('全部') }
  switch (f.operator) {
    case 'in': return { name, text: v.length > 2 ? tr('{0} 等 {1} 項', v.slice(0, 2).join('、'), v.length) : v.join('、') }
    case 'notIn': return { name, text: tr('排除 ') + (v.length > 2 ? tr('{0} 項', v.length) : v.join('、')) }
    case 'between': return { name, text: `${v[0] ?? '…'} ~ ${v[1] ?? '…'}` }
    case 'gte': return { name, text: `≥ ${v[0]}` }
    case 'lte': return { name, text: `≤ ${v[0]}` }
    case 'contains': return { name, text: tr('包含「{0}」', v[0]) }
    default: return { name, text: v.join('、') }
  }
}

function addFilter() {
  report.spec?.filters.push({ field: '', operator: 'in', values: [] })
  openIdx.value = filters.value.length - 1
}

function removeFilter(i: number) {
  report.spec?.filters.splice(i, 1)
  openIdx.value = undefined
  void report.run()
}

function toggleOpen(i: number) {
  if (openIdx.value === i) close()
  else openIdx.value = i
}

function close() {
  if (openIdx.value === undefined) return
  const f = filters.value[openIdx.value]
  openIdx.value = undefined
  // 沒選欄位的空篩選直接移除
  if (f && !f.field) report.spec?.filters.splice(filters.value.indexOf(f), 1)
  void report.run()
}

function onOutside(e: MouseEvent) {
  if (openIdx.value === undefined) return
  const t = e.target as HTMLElement
  if (bar.value?.contains(t)) {
    if (t.closest('.pop') || t.closest('.pill')) return
  }
  close()
}
watch(() => report.spec?.id, () => (openIdx.value = undefined))

// ── 作用中的交叉篩選 / 交叉分析篩選器 ──
const active = computed(() => {
  const list: { key: string; label: string; values: string; clear: () => void }[] = []
  for (const [field, values] of Object.entries(report.slicers)) {
    if (values.length) list.push({ key: 's:' + field, label: short(field), values: values.join('、'), clear: () => report.setSlicer(field, []) })
  }
  const cf = report.crossFilter
  if (cf) list.push({ key: 'cf', label: short(cf.field), values: String(cf.value), clear: () => { report.crossFilter = undefined; void report.run() } })
  return list
})

const empty = computed(() => !params.value.length && !filters.value.length && !active.value.length)
</script>

<template>
  <div v-if="!(props.viewer && empty)" ref="bar" class="fbar">
    <span class="lead"><Icon name="filter" :size="14" /> {{ tr('篩選') }}</span>

    <!-- 日期區間 -->
    <div v-if="range" class="ctl" :title="`${range.s.name} / ${range.e.name}`">
      <span class="lbl">{{ tr('日期') }}</span>
      <input type="date" :value="report.params[range.s.name] ?? ''" @change="e => setParam(range!.s.name, (e.target as HTMLInputElement).value)" />
      <span class="arrow">→</span>
      <input type="date" :value="report.params[range.e.name] ?? ''" @change="e => setParam(range!.e.name, (e.target as HTMLInputElement).value)" />
    </div>
    <!-- 其他參數 -->
    <div v-for="p in others" :key="p.name" class="ctl">
      <span class="lbl">{{ p.label ?? p.name }}</span>
      <input :type="p.type === 'date' ? 'date' : p.type === 'number' ? 'number' : 'text'" :value="report.params[p.name] ?? ''"
             :class="{ short: p.type !== 'date' }" @change="e => setParam(p.name, (e.target as HTMLInputElement).value)" />
    </div>

    <span v-if="params.length && (filters.length || editable)" class="sep" />

    <!-- 報表篩選：膠囊，點開編輯 -->
    <div v-for="(f, i) in filters" :key="i" class="pill-wrap">
      <button class="pill" :class="{ open: openIdx === i, unset: !f.field }" @click="toggleOpen(i)">
        <b>{{ summary(f).name }}</b><span>{{ summary(f).text }}</span><Icon name="chevronDown" :size="10" />
      </button>
      <div v-if="openIdx === i" class="pop">
        <FilterEditor :filter="f" :editable="editable" @remove="removeFilter(i)" />
        <div class="pop-foot">
          <span class="muted small">{{ editable ? tr('關閉後自動套用') : props.viewer ? tr('報表設定的篩選條件') : tr('閱讀模式只能查看，切到「編輯」才能修改') }}</span>
          <button class="btn sm primary" @click="close">{{ tr('完成') }}</button>
        </div>
      </div>
    </div>
    <button v-if="editable" class="add" :title="tr('新增報表篩選')" @click="addFilter"><Icon name="plus" :size="12" /> {{ tr('篩選') }}</button>

    <!-- 作用中的交叉篩選 -->
    <template v-if="active.length">
      <span class="sep" />
      <span v-for="a in active" :key="a.key" class="chip" :title="tr('由圖表點選或交叉分析篩選器產生')">
        <Icon name="filter" :size="10" /> {{ a.label }}：{{ a.values }}
        <button :title="tr('清除')" @click="a.clear()"><Icon name="close" :size="10" /></button>
      </span>
      <button class="clear" @click="report.clearFilters()">{{ tr('全部清除') }}</button>
    </template>

    <span v-if="empty && !props.viewer" class="muted small">{{ tr('這份報表還沒有篩選。點圖表中的項目可以交叉篩選。') }}</span>
    <span v-if="report.running" class="spinner sm" />
  </div>
</template>

<style scoped>
.fbar { display: flex; align-items: center; flex-wrap: wrap; gap: 6px 8px; padding: 6px 14px; background: #fff; border-bottom: 1px solid var(--line); font-size: 12px; min-height: 40px; box-sizing: border-box; flex-shrink: 0; }
.lead { display: flex; align-items: center; gap: 4px; font-weight: 600; color: var(--fg-2); margin-right: 2px; }
.ctl { display: flex; align-items: center; gap: 4px; border: 1px solid var(--line); background: #FAF9F8; padding: 2px 6px; height: 28px; box-sizing: border-box; }
.ctl .lbl { color: var(--fg-2); }
.ctl input { border: none; background: transparent; font: inherit; font-size: 12px; padding: 0 2px; height: 22px; width: 118px; }
.ctl input.short { width: 90px; }
.ctl input:focus { outline: 1px solid var(--accent); }
.arrow { color: var(--fg-3); }
.sep { width: 1px; height: 20px; background: var(--line); }
.pill-wrap { position: relative; }
.pill { display: flex; align-items: center; gap: 6px; height: 28px; padding: 0 10px; border: 1px solid #C8C6C4; border-radius: 14px; background: #fff; font: inherit; font-size: 12px; cursor: pointer; max-width: 300px; }
.pill span { color: var(--fg-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.pill:hover, .pill.open { border-color: #252423; }
.pill.open { box-shadow: 0 0 0 1px #252423; }
.pill.unset { border-style: dashed; }
.pop { position: absolute; top: 34px; left: 0; z-index: 40; width: 280px; background: #fff; border: 1px solid var(--line); box-shadow: 0 8px 24px rgba(0, 0, 0, 0.18); padding: 8px; }
.pop :deep(.card) { border: none; padding: 0; margin: 0; }
.pop-foot { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-top: 8px; padding-top: 8px; border-top: 1px solid #F3F2F1; }
.add { display: flex; align-items: center; gap: 4px; height: 28px; padding: 0 10px; border: 1px dashed #A19F9D; border-radius: 14px; background: none; color: var(--fg-2); font: inherit; font-size: 12px; cursor: pointer; }
.add:hover { border-color: #252423; color: var(--fg-1); }
.chip { display: flex; align-items: center; gap: 4px; height: 26px; padding: 0 4px 0 10px; border-radius: 13px; background: #FFF4CE; color: #5C4A00; }
.chip button { border: none; background: none; cursor: pointer; display: flex; padding: 3px; color: inherit; }
.clear { border: none; background: none; color: var(--accent); cursor: pointer; font-size: 12px; }
</style>
