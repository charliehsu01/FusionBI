<script setup lang="ts">
import { tr } from '@/i18n'
import { computed } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import { chartColors, isColor } from '@/utils/theme'
import { chartSeriesNames, chartStyle } from '@/visuals/chart'
import type { LegendPosition, VisualStyle, WidgetSpec } from '@/api/types'

/**
 * 「樣式」窗格：這個視覺效果自己的外觀（不影響整份報表的主題）。
 * section = frame 外框（隱藏標題列、卡片底色）；chart 圖表（配色、圖例、資料標籤、座標軸、線條）。
 */
const props = defineProps<{ widget: WidgetSpec; section: 'frame' | 'chart' }>()
const report = useReportStore()

const st = computed<VisualStyle>(() => chartStyle(props.widget))

function set<K extends keyof VisualStyle>(key: K, value: VisualStyle[K] | undefined) {
  const next: VisualStyle = { ...(props.widget.style ?? {}), [key]: value }
  for (const k of Object.keys(next) as (keyof VisualStyle)[]) {
    const v = next[k]
    if (v === undefined || v === null || v === '' || (Array.isArray(v) && !v.length)) delete next[k]
  }
  props.widget.style = Object.keys(next).length ? next : null
}

/** 標題、副標題、內文的顏色（省略 = 照報表主題） */
const TEXT_COLORS: { key: 'titleColor' | 'subtitleColor' | 'textColor'; label: string; fallback: string }[] = [
  { key: 'titleColor', label: tr('標題'), fallback: '#252423' },
  { key: 'subtitleColor', label: tr('副標題'), fallback: '#667085' },
  { key: 'textColor', label: tr('內文'), fallback: '#252423' },
]
const t2 = tr('內文 = 圖表的座標軸、圖例與資料標籤，以及表格、KPI、交叉篩選器裡的文字。')

const type = computed(() => props.widget.type)
const isPie = computed(() => type.value === 'pie' || type.value === 'donut')
const isLine = computed(() => type.value === 'line' || type.value === 'area')
const hasAxes = computed(() => !isPie.value)
const hasLegend = computed(() => type.value !== 'scatter')

// ── 配色：依系列（圓餅 = 依類別）列出顏色 ──
const result = computed(() => report.results[props.widget.id])
const seriesNames = computed(() => (result.value && !result.value.error ? chartSeriesNames(props.widget, result.value) : []))
const themePalette = computed(() => chartColors(report.spec?.theme).palette)
const colorAt = (i: number) => {
  const own = st.value.colors ?? []
  const c = own.length ? own[i % own.length] : themePalette.value[i % themePalette.value.length]
  return isColor(c) ? c.slice(0, 7) : '#4F6BED'
}
function setColor(i: number, value: string) {
  // 第一次自訂：先把目前顯示的顏色都記下來，只改這一個
  const count = Math.max(seriesNames.value.length, (st.value.colors ?? []).length, i + 1)
  const colors = Array.from({ length: count }, (_, k) => colorAt(k))
  colors[i] = value.toUpperCase()
  set('colors', colors)
  // 舊版存在 options.colors 的配色改存到 style.colors
  if (props.widget.options && 'colors' in props.widget.options) {
    const { colors: _old, ...rest } = props.widget.options
    props.widget.options = Object.keys(rest).length ? rest : null
  }
}
function resetColors() {
  set('colors', undefined)
  if (props.widget.options && 'colors' in props.widget.options) {
    const { colors: _old, ...rest } = props.widget.options
    props.widget.options = Object.keys(rest).length ? rest : null
  }
}
const customColors = computed(() => !!st.value.colors?.length)

const legends: { value: LegendPosition; label: string }[] = [
  { value: 'auto', label: tr('自動') }, { value: 'top', label: tr('上方') }, { value: 'bottom', label: tr('下方') },
  { value: 'right', label: tr('右側') }, { value: 'none', label: tr('隱藏') },
]
const pieLabel = computed(() => (st.value.dataLabels === true ? 'value' : st.value.dataLabels === false ? 'none' : 'percent'))
function setPieLabel(v: string) {
  set('dataLabels', v === 'value' ? true : v === 'none' ? false : undefined)
}
const smoothValue = computed(() => (st.value.smooth === true ? 'smooth' : st.value.smooth === false ? 'straight' : 'auto'))
</script>

<template>
  <div class="vstyle">
    <template v-if="section === 'frame'">
      <label class="check">
        <input type="checkbox" :checked="!!st.hideTitle" @change="set('hideTitle', ($event.target as HTMLInputElement).checked || undefined)" />
        {{ tr('隱藏標題列') }}
      </label>
      <div class="field">
        <span>{{ tr('卡片底色') }}</span>
        <div class="color-row">
          <input type="color" :value="isColor(st.background) ? st.background!.slice(0, 7) : '#FFFFFF'" @input="set('background', ($event.target as HTMLInputElement).value.toUpperCase())" />
          <span class="muted small">{{ st.background || tr('照報表主題') }}</span>
          <button v-if="st.background" class="btn sm" @click="set('background', undefined)">{{ tr('恢復') }}</button>
        </div>
      </div>
      <div class="field">
        <span>{{ tr('文字顏色') }}</span>
        <div v-for="t in TEXT_COLORS" :key="t.key" class="color-row text-color">
          <input type="color" :value="isColor(st[t.key]) ? st[t.key]!.slice(0, 7) : t.fallback" :aria-label="t.label" @input="set(t.key, ($event.target as HTMLInputElement).value.toUpperCase())" />
          <span class="tc-label">{{ t.label }}</span>
          <span class="muted small">{{ st[t.key] || tr('照報表主題') }}</span>
          <button v-if="st[t.key]" class="btn sm" @click="set(t.key, undefined)">{{ tr('恢復') }}</button>
        </div>
        <p class="muted small">{{ t2 }}</p>
      </div>
    </template>

    <template v-else>
      <div class="sec">
        <div class="sec-head">
          <h4>{{ tr('色彩') }}</h4>
          <button v-if="customColors" class="link small" @click="resetColors">{{ tr('恢復主題配色') }}</button>
        </div>
        <div v-if="seriesNames.length" class="colors">
          <label v-for="(n, i) in seriesNames" :key="n + i" class="swatch" :title="n">
            <input type="color" :value="colorAt(i)" @input="setColor(i, ($event.target as HTMLInputElement).value)" />
            <span>{{ n }}</span>
          </label>
        </div>
        <p v-else class="muted small">{{ tr('執行查詢後，這裡會列出每個{0}，可以個別設定顏色。', isPie ? tr('類別') : tr('系列')) }}</p>
        <p class="muted small">{{ tr('只影響這張圖；整份報表的配色請到上方「主題」。') }}</p>
      </div>

      <div v-if="hasLegend" class="sec">
        <h4>{{ tr('圖例') }}</h4>
        <div class="seg seg5">
          <button v-for="l in legends" :key="l.value" :class="{ on: (st.legend ?? 'auto') === l.value }" @click="set('legend', l.value === 'auto' ? undefined : l.value)">{{ l.label }}</button>
        </div>
      </div>

      <div class="sec">
        <h4>{{ tr('資料標籤') }}</h4>
        <select v-if="isPie" :value="pieLabel" @change="setPieLabel(($event.target as HTMLSelectElement).value)">
          <option value="percent">{{ tr('百分比（預設）') }}</option>
          <option value="value">{{ tr('數值與百分比') }}</option>
          <option value="none">{{ tr('不顯示') }}</option>
        </select>
        <label v-else class="check">
          <input type="checkbox" :checked="!!st.dataLabels" @change="set('dataLabels', ($event.target as HTMLInputElement).checked || undefined)" />
          {{ tr('在{0}上顯示數值', isLine || type === 'scatter' ? tr('資料點') : tr('長條')) }}
        </label>
      </div>

      <div v-if="hasAxes" class="sec">
        <h4>{{ tr('座標軸') }}</h4>
        <label class="field"><span>{{ tr('X 軸標題') }}</span>
          <input :value="st.xTitle ?? ''" maxlength="60" :placeholder="type === 'hbar' ? tr('例如：營收（萬元）') : tr('例如：月份')" @input="set('xTitle', ($event.target as HTMLInputElement).value || undefined)" />
        </label>
        <label class="field"><span>{{ tr('Y 軸標題') }}</span>
          <input :value="st.yTitle ?? ''" maxlength="60" :placeholder="type === 'hbar' ? tr('例如：產品') : tr('例如：營收（萬元）')" @input="set('yTitle', ($event.target as HTMLInputElement).value || undefined)" />
        </label>
        <label class="check">
          <input type="checkbox" :checked="st.gridLines !== false" @change="set('gridLines', ($event.target as HTMLInputElement).checked ? undefined : false)" />
          {{ tr('顯示格線') }}
        </label>
      </div>

      <div v-if="isLine" class="sec">
        <h4>{{ tr('線條') }}</h4>
        <div class="seg">
          <button :class="{ on: smoothValue === 'auto' }" :title="tr('依報表風格：精緻風格平滑、傳統風格直線')" @click="set('smooth', undefined)">{{ tr('自動') }}</button>
          <button :class="{ on: smoothValue === 'smooth' }" @click="set('smooth', true)"><Icon name="line" :size="12" /> {{ tr('平滑') }}</button>
          <button :class="{ on: smoothValue === 'straight' }" @click="set('smooth', false)">{{ tr('直線') }}</button>
        </div>
      </div>
    </template>
  </div>
</template>

<style scoped>
.vstyle { display: flex; flex-direction: column; gap: 6px; }
.sec { display: flex; flex-direction: column; gap: 5px; padding: 8px 0; border-top: 1px solid var(--line); }
.sec:first-child { border-top: 0; padding-top: 0; }
.sec-head { display: flex; align-items: center; justify-content: space-between; }
h4 { margin: 0; font-size: 12px; font-weight: 600; }
.field { display: flex; flex-direction: column; gap: 3px; font-size: 12px; }
.check { display: flex; align-items: center; gap: 6px; font-size: 12px; cursor: pointer; }
.check input { width: auto; margin: 0; }
.color-row { display: flex; align-items: center; gap: 6px; }
.text-color { margin-top: 2px; }
.tc-label { width: 42px; font-size: 12px; }
input[type='color'] { width: 28px; height: 22px; padding: 0; border: 1px solid var(--line); background: none; cursor: pointer; flex: none; }
.colors { display: grid; grid-template-columns: 1fr 1fr; gap: 4px 8px; }
.swatch { display: flex; align-items: center; gap: 6px; font-size: 12px; min-width: 0; cursor: pointer; }
.swatch span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.seg { display: grid; grid-template-columns: repeat(3, 1fr); border: 1px solid var(--line); border-radius: 2px; overflow: hidden; }
.seg5 { grid-template-columns: repeat(5, 1fr); }
.seg button { border: none; background: #fff; padding: 5px 2px; font-size: 12px; display: flex; align-items: center; justify-content: center; gap: 3px; cursor: pointer; }
.seg button + button { border-left: 1px solid var(--line); }
.seg button.on { background: #DEECF9; color: var(--accent); font-weight: 600; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0; }
.link:hover { text-decoration: underline; }
</style>
