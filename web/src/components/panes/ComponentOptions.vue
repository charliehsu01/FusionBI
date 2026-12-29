<script setup lang="ts">
import { tr } from '@/i18n'
import { computed } from 'vue'
import type { Json, VisualComponentDef, VisualOptionDef, WidgetSpec } from '@/api/types'
import { optionValue, optionVisible, setOption } from '@/utils/components'

/** 組件專屬設定：依組件定義自動產生（新增組件不用另外寫畫面）。 */
const props = defineProps<{ widget: WidgetSpec; def: VisualComponentDef }>()

const groups = computed(() => {
  const m = new Map<string, VisualOptionDef[]>()
  for (const o of props.def.options) {
    if (!optionVisible(props.widget, props.def, o.visibleWhen)) continue
    if (!m.has(o.group)) m.set(o.group, [])
    m.get(o.group)!.push(o)
  }
  return [...m.entries()]
})

const value = (o: VisualOptionDef) => optionValue(props.widget, props.def, o.name)
const set = (o: VisualOptionDef, v: Json | undefined) => setOption(props.widget, props.def, o.name, v)
function setNumber(o: VisualOptionDef, raw: string) {
  if (raw.trim() === '') return set(o, undefined)
  let n = Number(raw)
  if (!Number.isFinite(n)) return
  if (o.min != null) n = Math.max(o.min, n)
  if (o.max != null) n = Math.min(o.max, n)
  set(o, n)
}
const custom = (o: VisualOptionDef) => props.widget.options?.[o.name] !== undefined && props.widget.options?.[o.name] !== null
</script>

<template>
  <div class="opts">
    <section v-for="[g, list] in groups" :key="g">
      <h4>{{ g }}</h4>
      <div v-for="o in list" :key="o.name" class="opt" :title="o.help">
        <label v-if="o.kind === 'bool'" class="check">
          <input type="checkbox" :checked="value(o) === true" @change="set(o, ($event.target as HTMLInputElement).checked)" /> {{ o.label }}
        </label>
        <template v-else>
          <span class="lbl">{{ o.label }}</span>
          <select v-if="o.kind === 'enum'" :value="String(value(o) ?? '')" @change="set(o, ($event.target as HTMLSelectElement).value)">
            <option v-for="(v, i) in o.values ?? []" :key="v" :value="v">{{ o.valueLabels?.[i] ?? v }}</option>
          </select>
          <input v-else-if="o.kind === 'number'" type="number" :min="o.min ?? undefined" :max="o.max ?? undefined"
            :value="value(o) ?? ''" :placeholder="tr('自動')" @change="setNumber(o, ($event.target as HTMLInputElement).value)" />
          <div v-else class="color">
            <input type="color" :value="String(value(o) ?? '#118DFF').slice(0, 7)" @input="set(o, ($event.target as HTMLInputElement).value.toUpperCase())" />
            <span class="muted small">{{ custom(o) ? value(o) : tr('自動') }}</span>
            <button v-if="custom(o)" class="btn sm" @click="set(o, undefined)">{{ tr('還原') }}</button>
          </div>
        </template>
        <div v-if="o.help && o.kind !== 'bool'" class="muted small help">{{ o.help }}</div>
      </div>
    </section>
  </div>
</template>

<style scoped>
.opts { display: flex; flex-direction: column; }
section { border-top: 1px solid var(--line); padding: 8px 0 4px; }
h4 { margin: 0 0 6px; font-size: 12px; font-weight: 600; }
.opt { display: flex; flex-direction: column; gap: 3px; margin-bottom: 8px; }
.lbl { font-size: 12px; color: var(--fg-2); }
.opt select, .opt input[type='number'] { font-size: 12px; padding: 3px 4px; }
.check { display: flex; align-items: center; gap: 6px; font-size: 12px; }
.color { display: flex; align-items: center; gap: 8px; }
.color input[type='color'] { width: 32px; height: 22px; padding: 0; border: 1px solid var(--line); background: none; }
.help { font-size: 11px; }
</style>
