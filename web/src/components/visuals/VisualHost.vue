<script setup lang="ts">
import { toCss } from '@/utils/uiScale'
import { tr } from '@/i18n'
import { computed, inject, onBeforeUnmount, provide, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import ChartVisual from './ChartVisual.vue'
import KpiVisual from './KpiVisual.vue'
import TableVisual from './TableVisual.vue'
import SlicerVisual from './SlicerVisual.vue'
import HtmlVisual from './HtmlVisual.vue'
import TextVisual from './TextVisual.vue'
import ComponentVisual from './ComponentVisual.vue'
import { isComponentType } from '@/visuals'
import { isColor, rgba, THEME_KEY } from '@/utils/theme'
import type { PointEvent, Scalar, VisualResult, WidgetSpec } from '@/api/types'
import { formatValue } from '@/utils/format'
import { download, toCsv } from '@/utils/format'

const props = defineProps<{
  widget: WidgetSpec
  result?: VisualResult
  loading?: boolean
  selected?: boolean
  editable?: boolean
  highlight?: { value: Scalar }
  /** 是否顯示「詢問 Copilot」（報表頁才有） */
  askable?: boolean
}>()

const emit = defineEmits<{
  select: []
  pick: [value: Scalar]
  remove: []
  duplicate: []
  focus: []
  /** 詢問 Copilot：不帶參數 = 整張圖；帶資料點 = 針對這個點 */
  ask: [point?: PointEvent]
}>()

/** 右鍵選單（資料點） */
const menu = ref<PointEvent>()
const canAsk = computed(() => props.askable !== false)
function openMenu(p: PointEvent) {
  if (!canAsk.value && !props.widget.field) return
  menu.value = { ...p, x: toCss(p.x), y: toCss(p.y) }
  window.addEventListener('mousedown', closeMenu, { once: true, capture: true })
}
function closeMenu(e?: Event) {
  // 點在選單裡面時讓按鈕自己處理
  if (e && (e.target as HTMLElement | null)?.closest?.('.point-menu')) {
    window.addEventListener('mousedown', closeMenu, { once: true, capture: true })
    return
  }
  menu.value = undefined
}
onBeforeUnmount(() => window.removeEventListener('mousedown', closeMenu, { capture: true }))
const pointLabel = computed(() => {
  const c = menu.value?.category
  return c === null || c === undefined ? tr('這個點') : `「${formatValue(c as Scalar)}」`
})
function askPoint() {
  const p = menu.value
  menu.value = undefined
  if (p) emit('ask', p)
}
function filterPoint() {
  const p = menu.value
  menu.value = undefined
  if (p?.category !== undefined) emit('pick', p.category as Scalar)
}

const isChart = computed(() => !['kpi', 'table', 'slicer', 'html', 'text'].includes(props.widget.type))

// 文字區塊的背景：預設透明（像畫布上的標籤），也可以用卡片底色、主題強調色或自訂顏色
const isText = computed(() => props.widget.type === 'text')
const textBg = computed(() => {
  if (!isText.value) return undefined
  const bg = props.widget.textStyle?.background
  if (bg === 'card') return 'card'
  if (bg === 'accent') return 'accent'
  if (bg === 'soft') return 'soft'
  if (isColor(bg)) return 'custom'
  return 'none'
})
const hostStyle = computed(() => {
  if (textBg.value === 'custom') return { background: props.widget.textStyle!.background }
  // 「樣式」窗格的卡片底色（文字區塊用自己的背景設定）
  const bg = !isText.value ? props.widget.style?.background : undefined
  return isColor(bg) ? { background: bg } : undefined
})
// 「樣式」窗格的文字顏色：標題、副標題、內文（內文 = 圖表座標軸 / 圖例 / 資料標籤、表格、KPI、篩選器的文字）
const titleStyle = computed(() => (!isText.value && isColor(props.widget.style?.titleColor) ? { color: props.widget.style!.titleColor! } : undefined))
const subtitleStyle = computed(() => (!isText.value && isColor(props.widget.style?.subtitleColor) ? { color: props.widget.style!.subtitleColor! } : undefined))
const textColor = computed(() => (!isText.value && isColor(props.widget.style?.textColor) ? props.widget.style!.textColor! : undefined))
/** 內容區：表格、KPI、篩選器用主題的 CSS 變數，這裡換成這張圖的內文顏色 */
const contentStyle = computed(() => (textColor.value ? { '--rt-text': textColor.value, '--rt-text-2': rgba(textColor.value, 0.72) } : undefined))
// 圖表（ECharts）用主題的文字色畫座標軸、圖例：把這張圖的內文顏色當成主題文字色往下傳
const parentTheme = inject(THEME_KEY, undefined)
provide(THEME_KEY, computed(() => (textColor.value ? { ...(parentTheme?.value ?? {}), text: textColor.value } : parentTheme?.value)))

/** 「樣式」窗格：隱藏標題列（工具列改成浮在右上角） */
const noTitle = computed(() => !isText.value && !!props.widget.style?.hideTitle)

function exportCsv() {
  if (!props.result) return
  download(`${props.widget.title || props.widget.id}.csv`, toCsv(props.result.columns.map(c => c.name), props.result.rows))
}
</script>

<template>
  <section
    class="visual"
    :class="{ selected, editable, ['t-' + widget.type]: true, ['bg-' + textBg]: isText, 'no-title': noTitle }"
    :style="hostStyle"
    :data-widget-id="widget.id"
    @mousedown="emit('select')"
  >
    <div v-if="isText && editable" class="text-tools tools" @mousedown.stop>
      <button class="btn-icon sm" :title="tr('複製')" @click="emit('duplicate')"><Icon name="copy" :size="14" /></button>
      <button class="btn-icon sm" :title="tr('刪除')" @click="emit('remove')"><Icon name="trash" :size="14" /></button>
    </div>
    <header v-if="!isText">
      <div class="titles">
        <h3 :title="widget.title" :style="titleStyle">{{ widget.title }}</h3>
        <div v-if="widget.subtitle" class="subtitle" :title="widget.subtitle" :style="subtitleStyle">{{ widget.subtitle }}</div>
      </div>
      <div class="tools" @mousedown.stop>
        <span v-if="widget.field && isChart" class="hint" :title="tr('點選圖表中的項目可交叉篩選整份報表')"><Icon name="filter" :size="12" /></span>
        <button v-if="askable" class="btn-icon sm ask" :title="tr('問 Copilot：針對這張圖提問（也可以在資料點上按右鍵）')" @click="emit('ask')"><Icon name="sparkle" :size="14" /></button>
        <button class="btn-icon sm" :title="tr('焦點模式')" @click="emit('focus')"><Icon name="focus" :size="14" /></button>
        <button class="btn-icon sm" :title="tr('匯出資料（CSV）')" :disabled="!result?.rows.length" @click="exportCsv"><Icon name="download" :size="14" /></button>
        <template v-if="editable">
          <button class="btn-icon sm" :title="tr('複製')" @click="emit('duplicate')"><Icon name="copy" :size="14" /></button>
          <button class="btn-icon sm" :title="tr('刪除')" @click="emit('remove')"><Icon name="trash" :size="14" /></button>
        </template>
      </div>
    </header>

    <div class="content" :style="contentStyle">
      <TextVisual v-if="isText" :widget="widget" :editable="editable" />
      <div v-else-if="!result" class="state">
        <span v-if="loading" class="spinner" />
        <span v-else class="muted">{{ tr('尚未執行') }}</span>
      </div>
      <div v-else-if="result.error" class="state error">
        <ErrorHint :error="result.error" compact class="hint-box" />
      </div>
      <HtmlVisual v-else-if="widget.type === 'html'" :result="result" />
      <div v-else-if="!result.rows.length && widget.type !== 'kpi'" class="state muted">{{ tr('沒有資料') }}</div>

      <KpiVisual v-else-if="widget.type === 'kpi'" :widget="widget" :result="result" />
      <TableVisual v-else-if="widget.type === 'table'" :widget="widget" :result="result" :highlight="highlight" @pick="v => emit('pick', v)" @point="openMenu" />
      <SlicerVisual v-else-if="widget.type === 'slicer'" :widget="widget" :result="result" />
      <ComponentVisual v-else-if="isComponentType(widget.type)" :widget="widget" :result="result" :highlight="highlight" class="chart" @pick="v => emit('pick', v)" @point="openMenu" />
      <ChartVisual v-else :widget="widget" :result="result" :highlight="highlight" class="chart" @pick="v => emit('pick', v)" @point="openMenu" />

      <div v-if="loading && result" class="busy" />
    </div>
    <Teleport to="body">
      <div v-if="menu" class="point-menu" :style="{ left: menu.x + 'px', top: menu.y + 'px' }" @mousedown.stop>
        <button v-if="askable" @click="askPoint"><Icon name="sparkle" :size="13" /> {{ tr('問 Copilot：{0}', pointLabel) }}</button>
        <button v-if="widget.field && menu.category !== undefined" @click="filterPoint"><Icon name="filter" :size="13" /> {{ tr('用{0}篩選報表', pointLabel) }}</button>
      </div>
    </Teleport>
    <footer v-if="result?.truncated" class="muted">{{ tr('僅顯示前 {0} 列', result.rows.length.toLocaleString()) }}</footer>
  </section>
</template>

<style scoped>
.visual {
  position: relative;
  background: var(--rt-card, #fff);
  color: var(--rt-text, inherit);
  border-radius: var(--rt-radius, 12px);
  border: var(--rt-border, 1px solid transparent);
  display: flex;
  flex-direction: column;
  padding: var(--rt-pad, 12px 14px 10px);
  min-width: 0;
  min-height: 0;
  box-shadow: var(--rt-shadow, 0 1px 2px rgba(16, 24, 40, 0.04), 0 4px 14px rgba(16, 24, 40, 0.06));
}
.visual.editable:hover { border-color: #C8C6C4; }
.visual.selected { border-color: #605E5C; box-shadow: 0 0 0 1px #605E5C, 0 1px 2px rgba(0, 0, 0, 0.08); }
header { display: flex; align-items: flex-start; gap: 6px; min-height: 22px; }
.titles { flex: 1; min-width: 0; }
h3 { margin: 0; font-size: 14px; font-weight: 600; color: var(--rt-text, #1D2433); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 22px; }
.subtitle { font-size: 12px; color: var(--rt-text-2, #667085); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; margin-top: 1px; }
.tools { display: flex; align-items: center; gap: 0; opacity: 0; transition: opacity 0.12s; }
.visual:hover .tools, .visual.selected .tools { opacity: 1; }
.hint { color: var(--fg-3); display: flex; padding: 0 4px; }
.content { flex: 1; display: flex; flex-direction: column; min-height: 0; position: relative; margin-top: 4px; color: var(--rt-text, inherit); }
.chart { flex: 1; min-height: 0; }
.state { flex: 1; display: flex; align-items: center; justify-content: center; gap: 6px; font-size: 12px; }
.state.error { flex-direction: column; padding: 0 8px; align-items: stretch; justify-content: flex-start; overflow: auto; }
.hint-box { margin: 4px 0; }
.state code { font-size: 11px; white-space: pre-wrap; max-height: 100%; overflow: auto; text-align: left; }
.busy { position: absolute; inset: 0; background: rgba(255, 255, 255, 0.5); }
footer { font-size: 11px; margin-top: 2px; }
/* KPI 卡片自己畫標題；工具列浮在右上角 */
.t-kpi header { position: absolute; top: 8px; right: 8px; z-index: 2; min-height: 0; }
.t-kpi .titles { display: none; }
.t-kpi .tools { background: var(--rt-card, #fff); border-radius: 6px; }
.t-kpi .content { margin-top: 0; }
/* 隱藏標題列：工具列浮在右上角，內容佔滿整張卡片 */
.no-title header { position: absolute; top: 6px; right: 6px; z-index: 2; min-height: 0; }
.no-title .titles { display: none; }
.no-title .tools { background: var(--rt-card, #fff); border-radius: 6px; }
.no-title .content { margin-top: 0; }
.tools .ask { color: #8764B8; }
/* 文字區塊 */
.t-text { padding: 2px 10px; }
.t-text .content { margin-top: 0; }
.t-text.bg-none { background: transparent; box-shadow: none; }
.t-text.bg-none.editable { border: 1px dashed transparent; }
.t-text.bg-none.editable:hover { border-color: #C8C6C4; }
.t-text.bg-accent { background: var(--rt-accent, #118DFF); color: #fff; }
.t-text.bg-accent :deep(.txt) { color: #fff; }
.t-text.bg-accent :deep(.sub) { color: rgba(255, 255, 255, 0.82); }
/* 柔和的標題列：主題色淡色漸層 + 左側色條 */
.t-text.bg-soft {
  /* 傳統風格（--rt-soft-bg）是灰色橫條；精緻風格是主題色淡色漸層 + 左側色條 */
  background: var(--rt-soft-bg, linear-gradient(100deg, color-mix(in srgb, var(--rt-accent, #4F46E5) 12%, var(--rt-card, #fff)) 0%, color-mix(in srgb, var(--rt-accent, #4F46E5) 4%, var(--rt-card, #fff)) 60%, var(--rt-card, #fff) 100%));
  box-shadow: var(--rt-soft-shadow, inset 4px 0 0 var(--rt-accent, #4F46E5), var(--rt-shadow, 0 1px 2px rgba(16, 24, 40, 0.04), 0 4px 14px rgba(16, 24, 40, 0.06)));
  padding-left: 18px;
}
.text-tools { position: absolute; top: 2px; right: 2px; z-index: 2; background: rgba(255, 255, 255, 0.92); border-radius: 2px; }
</style>
<style>
.point-menu { position: fixed; z-index: 200; background: #fff; border: 1px solid var(--line); box-shadow: 0 6px 18px rgba(0,0,0,.16); min-width: 200px; padding: 4px 0; }
.point-menu button { display: flex; align-items: center; gap: 8px; width: 100%; padding: 7px 12px; border: 0; background: none; text-align: left; font: inherit; font-size: 13px; cursor: pointer; }
.point-menu button:hover { background: #F3F2F1; }
.point-menu .icon { color: #8764B8; }
</style>
