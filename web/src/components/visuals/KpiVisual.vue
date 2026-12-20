<script setup lang="ts">
import { computed } from 'vue'
import type { VisualResult, WidgetSpec } from '@/api/types'
import { formatValue } from '@/utils/format'

const props = defineProps<{ widget: WidgetSpec; result: VisualResult }>()

const items = computed(() => {
  const row = props.result.rows[0]
  if (!row) return []
  const cols = props.widget.y?.length ? props.widget.y : props.result.columns.map(c => c.name).slice(0, 1)
  return cols.map(c => ({ label: c, value: formatValue(row[c], props.widget.format) }))
})
</script>

<template>
  <div class="kpi">
    <div v-for="(it, i) in items" :key="it.label" class="item">
      <div class="value" :class="{ secondary: i > 0 }">{{ it.value }}</div>
      <div v-if="items.length > 1" class="label">{{ it.label }}</div>
    </div>
    <div v-if="!items.length" class="value muted">—</div>
  </div>
</template>

<style scoped>
.kpi { flex: 1; display: flex; align-items: center; justify-content: center; gap: 24px; }
.item { text-align: center; }
.value { font-size: 34px; font-weight: 600; color: var(--rt-accent, #252423); font-variant-numeric: tabular-nums; letter-spacing: -0.5px; line-height: 1.1; }
.value.secondary { font-size: 22px; }
.label { font-size: 12px; color: var(--rt-text-2, var(--fg-2)); margin-top: 2px; }
</style>
