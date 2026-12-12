<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import FieldBuilder from './FieldBuilder.vue'
import FieldSelect from '@/components/common/FieldSelect.vue'
import { useReportStore } from '@/stores/report'
import type { WidgetType } from '@/api/types'

const report = useReportStore()
const tab = ref<'build' | 'format'>('build')
const editMode = ref<'fields' | 'sql'>('fields')

const types: { type: WidgetType; label: string }[] = [
  { type: 'bar', label: '群組直條圖' },
  { type: 'stacked', label: '堆疊直條圖' },
  { type: 'hbar', label: '橫條圖' },
  { type: 'line', label: '折線圖' },
  { type: 'area', label: '區域圖' },
  { type: 'pie', label: '圓形圖' },
  { type: 'donut', label: '環圈圖' },
  { type: 'scatter', label: '散佈圖' },
  { type: 'kpi', label: '卡片' },
  { type: 'table', label: '資料表' },
  { type: 'slicer', label: '交叉分析篩選器' },
]

const w = computed(() => report.selected)
// 有欄位模式設定、或是新建立的視覺效果 → 欄位模式；手寫 / AI 產生的 SQL → SQL 模式
watch(() => w.value?.id, () => {
  editMode.value = w.value && !w.value.query && w.value.sql && !/^SELECT \* FROM \w+ LIMIT 100$/.test(w.value.sql) ? 'sql' : 'fields'
}, { immediate: true })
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

const needsX = computed(() => w.value && !['kpi', 'table', 'slicer'].includes(w.value.type))
</script>

<template>
  <div class="pane">
    <div class="pane-head">
      <h2>視覺效果</h2>
      <button class="btn-icon" title="關閉" @click="report.pane = null"><Icon name="right" /></button>
    </div>
    <div class="pane-body">
      <div class="types">
        <button
          v-for="t in types"
          :key="t.type"
          class="type"
          :class="{ on: w?.type === t.type }"
          :title="(w ? '變更為' : '新增') + t.label"
          @click="pickType(t.type)"
        >
          <Icon :name="t.type" :size="20" />
        </button>
      </div>

      <template v-if="w">
        <div class="subtabs">
          <button :class="{ on: tab === 'build' }" @click="tab = 'build'">建置視覺效果</button>
          <button :class="{ on: tab === 'format' }" @click="tab = 'format'">格式</button>
        </div>

        <template v-if="tab === 'build'">
          <label class="field">
            <span>標題</span>
            <input v-model="w.title" />
          </label>

          <div v-if="w.type !== 'slicer'" class="modes">
            <button :class="{ on: editMode === 'fields' }" @click="editMode = 'fields'">欄位模式</button>
            <button :class="{ on: editMode === 'sql' }" @click="editMode = 'sql'">SQL 模式</button>
          </div>

          <FieldBuilder v-if="editMode === 'fields' && w.type !== 'slicer'" :key="w.id" :widget="w" />

          <template v-else-if="w.type !== 'slicer' || w.sql">
            <label class="field">
              <span>查詢（DuckDB SQL，可 JOIN 任意資料表）</span>
              <textarea v-model="w.sql" class="code" rows="7" spellcheck="false" @input="w.query = null" />
            </label>
            <div class="row">
              <button class="btn sm primary" :disabled="report.running" @click="report.run()"><Icon name="play" :size="12" /> 執行</button>
              <span class="muted small">可用資料表：{{ report.tableNames.join('、') || '（尚無，請到「資料」窗格新增）' }}</span>
            </div>
          </template>

          <div v-if="needsX && editMode === 'sql'" class="well">
            <h4>X 軸 / 類別</h4>
            <select v-model="w.x">
              <option :value="undefined">（自動）</option>
              <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
            </select>
          </div>

          <div v-if="w.type !== 'table' && w.type !== 'slicer' && editMode === 'sql'" class="well">
            <h4>{{ w.type === 'kpi' ? '欄位' : 'Y 軸 / 值' }}</h4>
            <div v-if="!columns.length" class="muted small">先執行查詢以取得欄位</div>
            <label v-for="c in columns.filter(c => c !== w!.x && c !== w!.series)" :key="c" class="check">
              <input type="checkbox" :checked="w.y?.includes(c)" @change="toggleY(c)" /> {{ c }}
            </label>
          </div>

          <div v-if="needsX && editMode === 'sql' && !['pie', 'donut', 'scatter'].includes(w.type)" class="well">
            <h4>圖例（拆分系列）</h4>
            <select v-model="w.series">
              <option :value="undefined">（無）</option>
              <option v-for="c in columns.filter(c => c !== w!.x)" :key="c" :value="c">{{ c }}</option>
            </select>
          </div>

          <div class="well">
            <h4>{{ w.type === 'slicer' ? '篩選欄位' : '交叉篩選欄位' }}</h4>
            <FieldSelect :model-value="w.field" :placeholder="w.type === 'slicer' ? '選擇要篩選的欄位…' : '（不啟用交叉篩選）'" @update:model-value="v => (w!.field = v)" />
            <p class="muted small">{{ w.type === 'slicer' ? '交叉分析篩選器會列出此欄位的值。' : '設定後，點選此視覺效果中的類別即可篩選整份報表（會依模型關聯傳遞）。' }}</p>
          </div>
        </template>

        <template v-else>
          <label class="field">
            <span>數值格式</span>
            <select v-model="w.format">
              <option :value="undefined">自動</option>
              <option value="number">數字</option>
              <option value="currency">貨幣</option>
              <option value="percent">百分比</option>
            </select>
          </label>
          <label class="field">
            <span>寬度：{{ w.width }} / 12</span>
            <input v-model.number="w.width" type="range" min="1" max="12" />
          </label>
          <label class="field">
            <span>高度：{{ w.height }}</span>
            <input v-model.number="w.height" type="range" min="1" max="10" />
          </label>
          <div class="field">
            <span>排列順序</span>
            <div class="row">
              <button class="btn sm" @click="report.moveWidget(w.id, -1)"><Icon name="left" :size="12" /> 往前</button>
              <button class="btn sm" @click="report.moveWidget(w.id, 1)">往後 <Icon name="right" :size="12" /></button>
            </div>
          </div>
          <label class="field">
            <span>識別碼</span>
            <input :value="w.id" disabled />
          </label>
        </template>
      </template>

      <div v-else class="hint">
        <p class="muted small">選取畫布上的視覺效果即可編輯；或點上方圖示新增。</p>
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
.types { display: grid; grid-template-columns: repeat(6, 1fr); gap: 2px; margin-bottom: 12px; }
.type { aspect-ratio: 1; border: 1px solid transparent; background: none; cursor: pointer; display: flex; align-items: center; justify-content: center; color: #252423; border-radius: 2px; }
.type:hover { background: #F3F2F1; border-color: #C8C6C4; }
.type.on { background: #DEECF9; border-color: var(--accent); color: var(--accent); }
.modes { display: flex; border: 1px solid var(--line); margin-bottom: 8px; }
.modes button { flex: 1; border: none; background: #fff; padding: 4px; font-size: 12px; cursor: pointer; }
.modes button.on { background: #252423; color: #fff; }
.subtabs { display: flex; border-bottom: 1px solid var(--line); margin-bottom: 10px; }
.subtabs button { flex: 1; border: none; background: none; padding: 6px 0; font-size: 12px; cursor: pointer; border-bottom: 2px solid transparent; color: var(--fg-2); }
.subtabs button.on { border-bottom-color: var(--brand); color: var(--fg-1); font-weight: 600; }
.well { border-top: 1px solid var(--line); padding: 8px 0; display: flex; flex-direction: column; gap: 4px; }
.well h4 { margin: 0 0 2px; font-size: 12px; font-weight: 600; }
.check { display: flex; align-items: center; gap: 6px; font-size: 12px; padding: 1px 0; }
.row { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; margin: 4px 0 8px; }
.list { list-style: none; padding: 0; margin: 8px 0; }
.list li { display: flex; align-items: center; gap: 8px; padding: 5px 6px; font-size: 12px; cursor: pointer; }
.list li:hover { background: #F3F2F1; }
</style>
