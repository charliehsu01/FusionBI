<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import FieldSelect from '@/components/common/FieldSelect.vue'
import HtmlBlockEditor from './HtmlBlockEditor.vue'
import TextBlockEditor from './TextBlockEditor.vue'
import ComponentRoles from './ComponentRoles.vue'
import ComponentOptions from './ComponentOptions.vue'
import TableStyleEditor from './TableStyleEditor.vue'
import VisualStyleEditor from './VisualStyleEditor.vue'
import { isComponent, useComponents } from '@/utils/components'
import { useReportStore } from '@/stores/report'
import type { KpiIcon, WidgetSpec, WidgetType } from '@/api/types'
import { visualTypeGroups } from '@/utils/visualTypes'

const report = useReportStore()
const tab = ref<'data' | 'style'>('data')

// 依用途分類，HTML 自由排版放最後

const w = computed(() => report.selected)

// ── 交叉分析篩選器的排列方式 ──
const slicerLayouts = [
  { value: 'vertical', label: tr('直式'), icon: 'slicer', hint: tr('一個值一行的清單，選項多時可以捲動、搜尋') },
  { value: 'horizontal', label: tr('橫向'), icon: 'tiles', hint: tr('橫向排成按鈕，適合放在報表上方一整排（高度 1 就夠）') },
  { value: 'dropdown', label: tr('下拉'), icon: 'dropdown', hint: tr('收成下拉選單，最省空間') },
] as const
function setSlicer(key: 'layout' | 'sort' | 'single', value: string | boolean) {
  const cur = { ...(w.value!.slicerStyle ?? {}) } as Record<string, unknown>
  const isDefault = (key === 'layout' && value === 'vertical') || (key === 'sort' && value === 'data') || (key === 'single' && value === false)
  if (isDefault) delete cur[key]
  else cur[key] = value
  w.value!.slicerStyle = Object.keys(cur).length ? cur : null
  // 改成橫向或下拉時高度通常 1 格就夠
  if (key === 'layout' && value !== 'vertical' && w.value!.height > 2) w.value!.height = 1
}
const components = useComponents()
/** 內建組件（熱力圖、甘特圖）的定義：有自己的欄位角色與設定 */
const comp = computed(() => (isComponent(w.value?.type) ? components.find(w.value!.type) : undefined))
const isComp = computed(() => isComponent(w.value?.type))
const columns = computed(() => (w.value ? report.results[w.value.id]?.columns.map(c => c.name) ?? [] : []))

function pickType(t: WidgetType) {
  if (w.value) report.changeType(w.value, t)
  else report.addWidget(t)
}

function toggleY(c: string) {
  if (!w.value) return
  const y = w.value.y ?? []
  w.value.y = y.includes(c) ? y.filter(x => x !== c) : [...y, c]
}

/** 一般圖表（ECharts）：有「圖表」樣式區（配色、圖例、資料標籤、座標軸） */
const isChartType = computed(() => !!w.value && ['bar', 'hbar', 'stacked', 'line', 'area', 'pie', 'donut', 'scatter'].includes(w.value.type))
/** 這種視覺效果專屬的樣式區（卡片、表格、組件、篩選器） */
const hasTypeStyle = computed(() => !!w.value && (['kpi', 'table', 'slicer'].includes(w.value.type) || !!comp.value))
const typeStyleTitle = computed(() => {
  const t = w.value?.type
  return t === 'kpi' ? tr('卡片') : t === 'table' ? tr('表格') : t === 'slicer' ? tr('篩選器') : comp.value ? tr('{0}設定', comp.value.label) : tr('樣式')
})

const needsX = computed(() => w.value && !isComp.value && !['kpi', 'table', 'slicer', 'html', 'text'].includes(w.value.type))

// ── KPI 卡片樣式 ──
const kpiIcons = [
  { value: 'money', label: tr('金額') }, { value: 'cart', label: tr('購物車') }, { value: 'users', label: tr('人群') }, { value: 'user', label: tr('人') },
  { value: 'chart', label: tr('長條') }, { value: 'trend', label: tr('成長') }, { value: 'target', label: tr('目標') }, { value: 'box', label: tr('商品') },
  { value: 'clock', label: tr('時間') }, { value: 'star', label: tr('星星') }, { value: 'globe', label: tr('地球') }, { value: 'percent', label: tr('百分比') },
  { value: 'check', label: tr('完成') }, { value: 'alert', label: tr('警示') }, { value: 'file', label: tr('文件') }, { value: 'spark', label: tr('亮點') },
] as const
function setKpi<K extends keyof NonNullable<WidgetSpec['kpiStyle']>>(key: K, value: NonNullable<WidgetSpec['kpiStyle']>[K] | undefined) {
  const w = report.selected
  if (!w) return
  const next = { ...(w.kpiStyle ?? {}), [key]: value }
  for (const k of Object.keys(next) as (keyof typeof next)[]) if (next[k] === undefined) delete next[k]
  w.kpiStyle = Object.keys(next).length ? next : undefined
}
</script>

<template>
  <div class="pane">
    <div class="pane-head">
      <h2>{{ tr('視覺效果') }}</h2>
      <button class="btn-icon" :title="tr('關閉')" @click="report.pane = null"><Icon name="right" /></button>
    </div>
    <div class="pane-body">
      <div class="type-groups">
        <div v-for="g in visualTypeGroups" :key="g.name" class="tg">
          <span class="tg-name">{{ g.name }}</span>
          <div class="tg-items">
            <button
              v-for="t in g.types"
              :key="t.type"
              class="type"
              :class="{ on: w?.type === t.type }"
              :title="(w ? tr('變更為') : tr('新增')) + t.label"
              @click="pickType(t.type)"
            >
              <Icon :name="t.type" :size="20" />
            </button>
          </div>
        </div>
      </div>

      <template v-if="w">
        <div class="subtabs">
          <button :class="{ on: tab === 'data' }" @click="tab = 'data'">{{ tr('資料欄位') }}</button>
          <button :class="{ on: tab === 'style' }" @click="tab = 'style'">{{ tr('樣式') }}</button>
        </div>

        <!-- 資料欄位：要顯示哪些資料（欄位、查詢、交叉篩選）。跟「怎麼顯示」有關的都在「樣式」 -->
        <template v-if="tab === 'data'">
          <TextBlockEditor v-if="w.type === 'text'" :key="w.id" :widget="w" part="content" />
          <template v-else>
          <HtmlBlockEditor v-if="w.type === 'html'" :key="w.id" :widget="w" />
          <div v-if="w.type === 'html'" class="muted small data-hint">{{ tr('資料來源（範本中的') }} <code v-pre>{{欄位}}</code> {{ tr('取自這個查詢的結果，純文字說明可以清空查詢）：') }}</div>
          <template v-if="w.type !== 'slicer' || w.sql">
            <label class="field">
              <span>{{ tr('查詢（DuckDB SQL，可 JOIN 任意資料表）') }}</span>
              <textarea v-model="w.sql" class="code" rows="7" spellcheck="false" @input="w.query = null" />
            </label>
            <div class="row">
              <button class="btn sm primary" :disabled="report.running" @click="report.run()"><Icon name="play" :size="12" /> {{ tr('執行') }}</button>
              <span class="muted small">{{ tr('可用資料表：{0}', report.tableNames.join('、') || tr('（尚無，請到「資料」窗格新增）')) }}</span>
            </div>
          </template>

          <ComponentRoles v-if="comp" :widget="w" :def="comp" :columns="columns" />
          <template v-else-if="isComp">
            <div v-if="components.error.value" class="comp-err small">
              {{ components.error.value }}
              <button class="btn sm" @click="components.reload()">{{ tr('重試') }}</button>
            </div>
            <div v-else class="muted small"><span class="spinner sm" /> {{ tr('讀取組件定義…') }}</div>
          </template>

          <div v-if="needsX" class="well">
            <h4>{{ tr('X 軸 / 類別') }}</h4>
            <select v-model="w.x">
              <option :value="undefined">{{ tr('（自動）') }}</option>
              <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
            </select>
          </div>

          <div v-if="!isComp && w.type !== 'table' && w.type !== 'slicer' && w.type !== 'html'" class="well">
            <h4>{{ w.type === 'kpi' ? tr('欄位') : tr('Y 軸 / 值') }}</h4>
            <div v-if="!columns.length" class="muted small">{{ tr('先執行查詢以取得欄位') }}</div>
            <label v-for="c in columns.filter(c => c !== w!.x && c !== w!.series)" :key="c" class="check">
              <input type="checkbox" :checked="w.y?.includes(c)" @change="toggleY(c)" /> {{ c }}
            </label>
          </div>

          <div v-if="needsX && !['pie', 'donut', 'scatter'].includes(w.type)" class="well">
            <h4>{{ tr('圖例（拆分系列）') }}</h4>
            <select v-model="w.series">
              <option :value="undefined">{{ tr('（無）') }}</option>
              <option v-for="c in columns.filter(c => c !== w!.x)" :key="c" :value="c">{{ c }}</option>
            </select>
          </div>

          <div v-if="w.type !== 'html'" class="well">
            <h4>{{ w.type === 'slicer' ? tr('篩選欄位') : tr('交叉篩選欄位') }}</h4>
            <FieldSelect :model-value="w.field" :placeholder="w.type === 'slicer' ? tr('選擇要篩選的欄位…') : tr('（不啟用交叉篩選）')" @update:model-value="v => (w!.field = v)" />
            <p class="muted small">{{ w.type === 'slicer' ? tr('交叉分析篩選器會列出此欄位的值。') : tr('設定後，點選此視覺效果中的類別即可篩選整份報表（會依模型關聯傳遞）。') }}</p>
          </div>
          </template>
        </template>

        <!-- 樣式：標題、外框、配色、圖例、座標軸、資料標籤、數值格式、大小與順序 -->
        <template v-else>
          <details class="sec" open>
            <summary>{{ tr('標題') }}</summary>
            <label class="field">
              <span>{{ w.type === 'text' ? tr('名稱（只在清單中顯示）') : tr('標題') }}</span>
              <input v-model="w.title" />
            </label>
            <label class="field">
              <span>{{ w.type === 'text' ? tr('副標題（主文字下方的小字）') : tr('副標題（標題下方的灰色說明）') }}</span>
              <input :value="w.subtitle ?? ''" maxlength="200" :placeholder="tr('例如：依月統計，單位：萬元')" @input="w.subtitle = ($event.target as HTMLInputElement).value || undefined" />
            </label>
            <VisualStyleEditor v-if="w.type !== 'text'" :widget="w" section="frame" />
          </details>

          <details v-if="w.type === 'text'" class="sec" open>
            <summary>{{ tr('文字樣式') }}</summary>
            <TextBlockEditor :key="w.id" :widget="w" part="style" />
          </details>

          <details v-if="isChartType" class="sec" open>
            <summary>{{ tr('圖表') }}</summary>
            <VisualStyleEditor :key="w.id" :widget="w" section="chart" />
          </details>

          <details v-if="hasTypeStyle" class="sec" open>
            <summary>{{ typeStyleTitle }}</summary>
          <div v-if="w.type === 'kpi'" class="kpi-style">
            <label class="field"><span>{{ tr('圖示') }}</span>
              <select :value="w.kpiStyle?.icon ?? ''" @change="setKpi('icon', ((($event.target as HTMLSelectElement).value || undefined) as KpiIcon | undefined))">
                <option value="">{{ tr('不顯示') }}</option>
                <option v-for="i in kpiIcons" :key="i.value" :value="i.value">{{ i.label }}</option>
              </select>
            </label>
            <label class="field"><span>{{ tr('比較說明') }}</span>
              <input :value="w.kpiStyle?.compareLabel ?? ''" maxlength="30" :placeholder="tr('較前期、較上月、YoY…')" @input="setKpi('compareLabel', ($event.target as HTMLInputElement).value || undefined)" />
            </label>
            <label class="field"><span>{{ tr('趨勢小圖') }}</span>
              <select :value="w.kpiStyle?.sparkline ?? 'line'" @change="setKpi('sparkline', ($event.target as HTMLSelectElement).value as 'line' | 'bar' | 'none')">
                <option value="line">{{ tr('折線') }}</option>
                <option value="bar">{{ tr('長條') }}</option>
                <option value="none">{{ tr('不顯示') }}</option>
              </select>
            </label>
            <label class="check"><input type="checkbox" :checked="!!w.kpiStyle?.invert" @change="setKpi('invert', ($event.target as HTMLInputElement).checked || undefined)" /> {{ tr('數字越小越好（下降顯示綠色）') }}</label>
            <p class="muted small">{{ tr('漲跌與趨勢小圖：在「資料欄位」填 x（時間欄位），SQL 依時間排序回傳多列，最後一列是目前的值。也可以讓 y 有兩個欄位，第二個當比較基準。') }}</p>
          </div>
          <TableStyleEditor v-if="w.type === 'table'" :widget="w" :columns="columns" />
          <p v-if="comp" class="muted small comp-desc">{{ comp.description }}</p>
          <ComponentOptions v-if="comp" :widget="w" :def="comp" />
          <div v-if="w.type === 'slicer'" class="slicer-opts">
            <span class="opt-label">{{ tr('排列方式') }}</span>
            <div class="seg">
              <button v-for="o in slicerLayouts" :key="o.value" :class="{ on: (w.slicerStyle?.layout ?? 'vertical') === o.value }" :title="o.hint" @click="setSlicer('layout', o.value)">
                <Icon :name="o.icon" :size="14" /> {{ o.label }}
              </button>
            </div>
            <p class="muted small">{{ slicerLayouts.find(o => o.value === (w!.slicerStyle?.layout ?? 'vertical'))?.hint }}</p>
            <label class="field"><span>{{ tr('值的順序') }}</span>
              <select :value="w.slicerStyle?.sort ?? 'data'" @change="setSlicer('sort', ($event.target as HTMLSelectElement).value)">
                <option value="data">{{ tr('照查詢結果') }}</option>
                <option value="asc">{{ tr('由小到大（A → Z）') }}</option>
                <option value="desc">{{ tr('由大到小（Z → A）') }}</option>
              </select>
            </label>
            <label class="check"><input type="checkbox" :checked="!!w.slicerStyle?.single" @change="setSlicer('single', ($event.target as HTMLInputElement).checked)" /> {{ tr('一次只能選一個') }}</label>
          </div>
          </details>

          <details v-if="w.type !== 'text' && w.type !== 'gantt'" class="sec" open>
            <summary>{{ tr('數值') }}</summary>
          <label class="field">
            <span>{{ tr('數值格式') }}</span>
            <select v-model="w.format">
              <option :value="undefined">{{ tr('自動') }}</option>
              <option value="number">{{ tr('數字') }}</option>
              <option value="currency">{{ tr('貨幣') }}</option>
              <option value="percent">{{ tr('百分比') }}</option>
            </select>
          </label>
          </details>

          <details class="sec">
            <summary>{{ tr('版面') }}</summary>
          <label class="field">
            <span>{{ tr('寬度：{0} / 12', w.width) }}</span>
            <input v-model.number="w.width" type="range" min="1" max="12" />
          </label>
          <label class="field">
            <span>{{ tr('高度：{0}', w.height) }}</span>
            <input v-model.number="w.height" type="range" min="1" max="10" />
          </label>
          <div class="field">
            <span>{{ tr('排列順序') }}</span>
            <div class="row">
              <button class="btn sm" @click="report.moveWidget(w.id, -1)"><Icon name="left" :size="12" /> {{ tr('往前') }}</button>
              <button class="btn sm" @click="report.moveWidget(w.id, 1)">{{ tr('往後') }} <Icon name="right" :size="12" /></button>
            </div>
          </div>
          <label class="field">
            <span>{{ tr('識別碼') }}</span>
            <input :value="w.id" disabled />
          </label>
          </details>
        </template>
      </template>

      <div v-else class="hint">
        <p class="muted small">{{ tr('選取畫布上的視覺效果即可編輯；或點上方圖示新增。') }}</p>
        <ul class="list">
          <li v-for="x in report.page?.widgets ?? []" :key="x.id" @click="report.selectedId = x.id">
            <Icon :name="x.type" :size="14" /> {{ x.title }}
          </li>
        </ul>
      </div>
    </div>
  </div>
</template>

<style scoped>
/* 兩欄對齊的格子：每格一個分類，標題在上、圖示在下，大小一致 */
.type-groups { display: grid; grid-template-columns: 1fr 1fr; gap: 8px 12px; margin-bottom: 12px; padding-bottom: 12px; border-bottom: 1px solid var(--line); }
.tg { display: flex; flex-direction: column; gap: 3px; min-width: 0; }
.tg-name { font-size: 11px; color: var(--fg-3); line-height: 1; }
.tg-items { display: grid; grid-template-columns: repeat(3, 32px); gap: 2px; }
.tg-items .type { width: 32px; height: 32px; aspect-ratio: auto; }
.type { aspect-ratio: 1; border: 1px solid transparent; background: none; cursor: pointer; display: flex; align-items: center; justify-content: center; color: #252423; border-radius: 2px; }
.type:hover { background: #F3F2F1; border-color: #C8C6C4; }
.type.on { background: #DEECF9; border-color: var(--accent); color: var(--accent); }
.sec { border-top: 1px solid var(--line); padding: 2px 0 8px; }
.sec > summary { cursor: pointer; font-size: 12px; font-weight: 600; padding: 7px 0 5px; list-style: none; display: flex; align-items: center; gap: 6px; user-select: none; }
.sec > summary::-webkit-details-marker { display: none; }
.sec > summary::before { content: '▸'; color: var(--fg-3); font-size: 10px; transition: transform 0.12s; }
.sec[open] > summary::before { transform: rotate(90deg); }
.subtabs { display: flex; border-bottom: 1px solid var(--line); margin-bottom: 10px; }
.subtabs button { flex: 1; border: none; background: none; padding: 6px 0; font-size: 12px; cursor: pointer; border-bottom: 2px solid transparent; color: var(--fg-2); }
.subtabs button.on { border-bottom-color: var(--brand); color: var(--fg-1); font-weight: 600; }
.well { border-top: 1px solid var(--line); padding: 8px 0; display: flex; flex-direction: column; gap: 4px; }
.well h4 { margin: 0 0 2px; font-size: 12px; font-weight: 600; }
.check { display: flex; align-items: center; gap: 6px; font-size: 12px; padding: 1px 0; }
.comp-desc { margin: 0 0 6px; }
.slicer-opts { display: flex; flex-direction: column; gap: 6px; margin-bottom: 10px; }
.opt-label { font-size: 12px; color: var(--fg-2); }
.seg { display: grid; grid-template-columns: repeat(3, 1fr); border: 1px solid var(--line); border-radius: 2px; overflow: hidden; }
.seg button { border: none; background: #fff; padding: 5px 4px; font-size: 12px; display: flex; align-items: center; justify-content: center; gap: 4px; cursor: pointer; }
.seg button + button { border-left: 1px solid var(--line); }
.seg button.on { background: #DEECF9; color: var(--accent); font-weight: 600; }
.check { display: flex; align-items: center; gap: 6px; font-size: 12px; }
.check input { width: auto; margin: 0; }
.comp-err { color: var(--danger); display: flex; flex-direction: column; align-items: flex-start; gap: 6px; padding: 6px 0; }
.row { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; margin: 4px 0 8px; }
.list { list-style: none; padding: 0; margin: 8px 0; }
.list li { display: flex; align-items: center; gap: 8px; padding: 5px 6px; font-size: 12px; cursor: pointer; }
.list li:hover { background: #F3F2F1; }
</style>
