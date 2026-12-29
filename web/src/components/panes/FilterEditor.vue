<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import FieldSelect from '@/components/common/FieldSelect.vue'
import { useReportStore } from '@/stores/report'
import { errorMessage } from '@/api/client'
import type { FilterOperator, FilterSpec, Scalar } from '@/api/types'

/** 一個報表層級篩選：欄位、條件、值都用下拉選單挑選。 */
const props = defineProps<{ filter: FilterSpec; editable: boolean }>()
const emit = defineEmits<{ remove: [] }>()
const report = useReportStore()

const values = ref<Scalar[]>([])
const loading = ref(false)
const error = ref<string>()
const search = ref('')

const opLabels: Record<FilterOperator, string> = {
  in: tr('等於（可複選）'), notIn: tr('不等於（可複選）'), between: tr('介於'), gte: tr('大於等於'), lte: tr('小於等於'), contains: tr('包含文字'),
}

const isList = computed(() => props.filter.operator === 'in' || props.filter.operator === 'notIn')
const shown = computed(() => values.value.filter(v => !search.value || String(v).toLowerCase().includes(search.value.toLowerCase())))

async function loadValues() {
  if (!props.filter.field) { values.value = []; return }
  loading.value = true
  error.value = undefined
  try {
    values.value = await report.distinctValues(props.filter.field)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

watch(() => props.filter.field, (n, o) => {
  if (o !== undefined && n !== o) props.filter.values = []
  void loadValues()
}, { immediate: true })

watch(() => props.filter.operator, op => {
  if (op === 'between') props.filter.values = props.filter.values.slice(0, 2)
  else if (op === 'gte' || op === 'lte' || op === 'contains') props.filter.values = props.filter.values.slice(0, 1)
})

function toggle(v: Scalar) {
  const cur = props.filter.values
  props.filter.values = cur.some(x => x === v) ? cur.filter(x => x !== v) : [...cur, v]
}

function setAt(i: number, v: string) {
  const arr = [...props.filter.values]
  const sample = values.value.find(x => x !== null)
  arr[i] = typeof sample === 'number' && v !== '' && !isNaN(Number(v)) ? Number(v) : v
  props.filter.values = arr
}

function setField(v: string | undefined) {
  props.filter.field = v ?? ''
}
</script>

<template>
  <div class="card">
    <div class="head">
      <FieldSelect :model-value="filter.field" class="grow" :disabled="!editable" @update:model-value="setField" />
      <button v-if="editable" class="btn-icon sm" :title="tr('移除')" @click="emit('remove')"><Icon name="close" :size="12" /></button>
    </div>

    <select v-model="filter.operator" :disabled="!editable">
      <option v-for="(label, op) in opLabels" :key="op" :value="op">{{ label }}</option>
    </select>

    <div v-if="loading" class="muted small"><span class="spinner sm" /> {{ tr('讀取值…') }}</div>
    <div v-else-if="error" class="err small">{{ error }}</div>

    <template v-else-if="filter.field">
      <!-- 等於 / 不等於：勾選清單 -->
      <div v-if="isList" class="values">
        <input v-if="values.length > 8" v-model="search" :placeholder="tr('搜尋值')" class="search" />
        <ul>
          <li v-for="v in shown" :key="String(v)" :class="{ on: filter.values.includes(v) }" @click="editable && toggle(v)">
            <span class="box" />{{ v }}
          </li>
        </ul>
        <div class="muted small">{{ tr('已選 {0} / {1}', filter.values.length, values.length) }}<span v-if="values.length >= 500">{{ tr('（只列出前 500 個值）') }}</span></div>
      </div>

      <!-- 範圍 / 單一值：下拉（也可自行輸入） -->
      <template v-else>
        <div v-for="i in (filter.operator === 'between' ? 2 : 1)" :key="i" class="one">
          <span v-if="filter.operator === 'between'" class="muted small">{{ i === 1 ? tr('從') : tr('到') }}</span>
          <input :value="filter.values[i - 1] ?? ''" :list="`vals-${filter.field}`" :disabled="!editable"
                 :placeholder="filter.operator === 'contains' ? tr('輸入文字') : tr('選擇或輸入值')"
                 @change="e => setAt(i - 1, (e.target as HTMLInputElement).value)" />
        </div>
        <datalist :id="`vals-${filter.field}`"><option v-for="v in values" :key="String(v)" :value="String(v)" /></datalist>
      </template>
    </template>
  </div>
</template>

<style scoped>
.card { border: 1px solid var(--line); background: #fff; padding: 8px; display: flex; flex-direction: column; gap: 6px; margin-bottom: 6px; font-size: 12px; }
.head { display: flex; align-items: center; gap: 4px; }
.grow { flex: 1; min-width: 0; }
.values ul { list-style: none; margin: 0; padding: 0; max-height: 180px; overflow: auto; border: 1px solid #F3F2F1; }
.values li { display: flex; align-items: center; gap: 6px; padding: 3px 6px; cursor: pointer; }
.values li:hover { background: #F3F2F1; }
.box { width: 12px; height: 12px; border: 1px solid #605E5C; border-radius: 2px; flex-shrink: 0; }
li.on .box { background: #252423; border-color: #252423; box-shadow: inset 0 0 0 2px #fff; }
.search { width: 100%; margin-bottom: 4px; font-size: 12px; }
.one { display: flex; align-items: center; gap: 6px; }
.one input { flex: 1; }
.err { color: var(--danger); white-space: pre-wrap; }
</style>
