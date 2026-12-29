<script setup lang="ts">
import { tr } from '@/i18n'
import { isDateParam, type ToolParam } from '@/utils/toolParams'

/** MCP tool 參數表單：每個參數一個輸入框（日期用日期選擇器、enum 用下拉選單） */
const props = defineProps<{ params: ToolParam[]; highlightMissing?: boolean }>()
const emit = defineEmits<{ submit: [] }>()

function inputType(p: ToolParam) {
  if (p.type === 'number' || p.type === 'integer') return 'number'
  if (p.type === 'string' && isDateParam(p)) return 'date'
  return 'text'
}
const missing = (p: ToolParam) => props.highlightMissing && p.required && !p.value.trim()
</script>

<template>
  <div class="tpf">
    <label v-for="p in params" :key="p.name" class="row" :class="{ missing: missing(p) }">
      <span class="name">
        <code>{{ p.name }}</code>
        <span v-if="p.required" class="req">{{ tr('必填') }}</span>
      </span>
      <select v-if="p.options?.length" v-model="p.value">
        <option value="">{{ p.required ? tr('請選擇') : tr('（不指定）') }}</option>
        <option v-for="o in p.options" :key="o" :value="o">{{ o }}</option>
      </select>
      <select v-else-if="p.type === 'boolean'" v-model="p.value">
        <option value="">{{ p.required ? tr('請選擇') : tr('（不指定）') }}</option>
        <option value="true">{{ tr('是（true）') }}</option>
        <option value="false">{{ tr('否（false）') }}</option>
      </select>
      <input v-else v-model="p.value" :type="inputType(p)" :placeholder="p.description || p.type" @keydown.enter.prevent="emit('submit')" />
      <span v-if="p.description" class="desc">{{ p.description }}</span>
    </label>
  </div>
</template>

<style scoped>
.tpf { display: grid; gap: 8px; }
.row { display: grid; grid-template-columns: minmax(120px, 30%) 1fr; gap: 2px 10px; align-items: center; font-size: 12px; }
.name { display: flex; align-items: center; gap: 6px; min-width: 0; }
.name code { overflow: hidden; text-overflow: ellipsis; }
.req { font-size: 10px; padding: 0 5px; background: #FFF4CE; color: #8A6100; border-radius: 2px; white-space: nowrap; }
.row input, .row select { width: 100%; box-sizing: border-box; }
.desc { grid-column: 2; color: var(--fg-3, #8A8886); font-size: 11px; }
.missing input, .missing select { border-color: #C19C00; background: #FFFBEA; }
</style>
