<script setup lang="ts">
import { tr } from '@/i18n'
import { onMounted, watch } from 'vue'
import { useReportStore } from '@/stores/report'

/** 欄位下拉選單：依資料表分組列出報表中所有 dataset 的實際欄位（值為 "dataset.欄位"）。 */
const props = withDefaults(defineProps<{ modelValue?: string | null; placeholder?: string; allowEmpty?: boolean; disabled?: boolean }>(), {
  placeholder: tr('選擇欄位…'),
  allowEmpty: true,
})
const emit = defineEmits<{ 'update:modelValue': [value: string | undefined] }>()
const report = useReportStore()

onMounted(() => void report.loadDatasetFields())
watch(() => report.spec?.datasets.length, () => void report.loadDatasetFields())

function onChange(e: Event) {
  const v = (e.target as HTMLSelectElement).value
  emit('update:modelValue', v || undefined)
}
</script>

<template>
  <select :value="modelValue ?? ''" :disabled="disabled" @change="onChange">
    <option v-if="allowEmpty" value="">{{ report.fieldsLoading ? tr('讀取欄位中…') : placeholder }}</option>
    <optgroup v-for="ds in report.spec?.datasets ?? []" :key="ds.name" :label="ds.name">
      <option v-for="c in report.datasetFields[ds.name] ?? []" :key="c" :value="`${ds.name}.${c}`">{{ ds.name }}.{{ c }}</option>
    </optgroup>
    <!-- 目前的值不在清單中時（例如欄位尚未載入）仍保留顯示 -->
    <option v-if="modelValue && !report.spec?.datasets.some(d => (report.datasetFields[d.name] ?? []).some(c => `${d.name}.${c}` === modelValue))" :value="modelValue">
      {{ modelValue }}
    </option>
  </select>
</template>
