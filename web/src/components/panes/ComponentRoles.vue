<script setup lang="ts">
import { tr } from '@/i18n'
import type { VisualComponentDef, WidgetSpec } from '@/api/types'

/** SQL 模式：把查詢結果的欄位對應到組件的角色（roles）。 */
const props = defineProps<{ widget: WidgetSpec; def: VisualComponentDef; columns: string[] }>()

function set(role: string, value: string) {
  const next = { ...(props.widget.roles ?? {}) }
  if (value) next[role] = value
  else delete next[role]
  props.widget.roles = Object.keys(next).length ? next : null
}
</script>

<template>
  <div class="well">
    <h4>{{ tr('欄位對應') }}</h4>
    <div v-if="!columns.length" class="muted small">{{ tr('先執行查詢以取得欄位') }}</div>
    <label v-for="r in def.roles" :key="r.name" class="map" :title="r.help">
      <span>{{ r.label }}<b v-if="r.required" class="req">*</b></span>
      <select :value="widget.roles?.[r.name] ?? ''" @change="set(r.name, ($event.target as HTMLSelectElement).value)">
        <option value="">{{ r.required ? tr('（自動）') : tr('（不使用）') }}</option>
        <option v-for="c in columns" :key="c" :value="c">{{ c }}</option>
        <option v-if="widget.roles?.[r.name] && !columns.includes(widget.roles[r.name])" :value="widget.roles[r.name]">{{ tr('{0}（找不到）', widget.roles[r.name]) }}</option>
      </select>
    </label>
  </div>
</template>

<style scoped>
.well { border-top: 1px solid var(--line); padding: 8px 0; display: flex; flex-direction: column; gap: 4px; }
.well h4 { margin: 0 0 2px; font-size: 12px; font-weight: 600; }
.map { display: grid; grid-template-columns: 88px 1fr; gap: 6px; align-items: center; font-size: 12px; }
.map select { font-size: 12px; padding: 3px 4px; min-width: 0; }
.req { color: var(--danger); margin-left: 2px; }
</style>
