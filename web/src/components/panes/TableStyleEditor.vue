<script setup lang="ts">
import { tr } from '@/i18n'
import { computed } from 'vue'
import type { TableColumnDisplay, TableColumnStyle, TableStyle, WidgetSpec } from '@/api/types'

/** 表格樣式：分組合併、轉置、每個欄位的顯示方式（長條、增減、燈號）、欄標題分組 */
const props = defineProps<{ widget: WidgetSpec; columns: string[] }>()

const style = computed<TableStyle>(() => props.widget.tableStyle ?? {})
const displays: { value: TableColumnDisplay; label: string }[] = [
  { value: 'text', label: tr('一般') },
  { value: 'bar', label: tr('數字 + 長條') },
  { value: 'diverging', label: tr('增減長條（減少往左、增加往右）') },
  { value: 'status', label: tr('燈號') },
]

/** 寫回：空的設定拿掉，整個樣式都空了就移除 tableStyle */
function save(next: TableStyle) {
  const cols = (next.columns ?? []).filter(c => Object.entries(c).some(([k, v]) => k !== 'name' && v !== undefined && v !== null && v !== '' && v !== false))
  const clean: TableStyle = {}
  if (next.merge?.length) clean.merge = next.merge
  if (next.transpose) clean.transpose = true
  if (next.totals !== undefined && next.totals !== null) clean.totals = next.totals
  if (cols.length) clean.columns = cols
  props.widget.tableStyle = Object.keys(clean).length ? clean : null
}

function col(name: string): TableColumnStyle {
  return style.value.columns?.find(c => c.name === name) ?? { name }
}

function setCol<K extends keyof TableColumnStyle>(name: string, key: K, value: TableColumnStyle[K] | undefined) {
  const list = [...(style.value.columns ?? [])]
  const i = list.findIndex(c => c.name === name)
  const cur: TableColumnStyle = { ...(i >= 0 ? list[i]! : { name }) }
  if (value === undefined || value === '' || value === false || (key === 'display' && value === 'text')) delete cur[key]
  else cur[key] = value
  if (key === 'display' && value !== 'status') delete cur.target
  if (i >= 0) list[i] = cur
  else list.push(cur)
  save({ ...style.value, columns: list })
}

function toggleMerge(name: string, on: boolean) {
  const cur = new Set(style.value.merge ?? [])
  if (on) cur.add(name)
  else cur.delete(name)
  // 依欄位順序（合併欄應該放在最左邊）
  save({ ...style.value, merge: props.columns.filter(c => cur.has(c)), transpose: on ? undefined : style.value.transpose })
}

const unknown = computed(() => (style.value.columns ?? []).map(c => c.name).filter(n => !props.columns.includes(n)))
</script>

<template>
  <div class="well table-style">
    <h4>{{ tr('表格樣式') }}</h4>
    <p v-if="!columns.length" class="muted small">{{ tr('先在「資料欄位」執行查詢，就能設定每個欄位的顯示方式。') }}</p>
    <template v-else>
      <label class="check">
        <input type="checkbox" :checked="!!style.transpose" :disabled="!!style.merge?.length" @change="save({ ...style, transpose: ($event.target as HTMLInputElement).checked || undefined })" />
        {{ tr('轉置（第一欄的值變成欄標題，其餘欄位各成一列）') }}
      </label>
      <label class="check">
        <input type="checkbox" :checked="style.totals ?? !widget.tableStyle" @change="save({ ...style, totals: ($event.target as HTMLInputElement).checked })" />
        {{ tr('顯示總計列') }}
      </label>
      <p class="muted small">{{ tr('分組合併：勾選的欄位相同的值會跨列合併（放在 SQL 最左邊、並依它排序）。') }}</p>
      <div v-for="c in columns" :key="c" class="col">
        <div class="col-head">
          <b :title="c">{{ c }}</b>
          <label class="check sm"><input type="checkbox" :checked="style.merge?.includes(c)" :disabled="!!style.transpose" @change="toggleMerge(c, ($event.target as HTMLInputElement).checked)" /> {{ tr('分組合併') }}</label>
          <label class="check sm"><input type="checkbox" :checked="!!col(c).hidden" @change="setCol(c, 'hidden', ($event.target as HTMLInputElement).checked || undefined)" /> {{ tr('隱藏') }}</label>
        </div>
        <template v-if="!col(c).hidden && !style.merge?.includes(c)">
          <div class="row2">
            <label class="field"><span>{{ tr('顯示') }}</span>
              <select :value="col(c).display ?? 'text'" @change="setCol(c, 'display', ($event.target as HTMLSelectElement).value as TableColumnDisplay)">
                <option v-for="d in displays" :key="d.value" :value="d.value">{{ d.label }}</option>
              </select>
            </label>
            <label v-if="col(c).display === 'status'" class="field"><span>{{ tr('目標欄位') }}</span>
              <select :value="col(c).target ?? ''" @change="setCol(c, 'target', ($event.target as HTMLSelectElement).value || undefined)">
                <option value="">{{ tr('（看值本身：正數紅燈）') }}</option>
                <option v-for="o in columns.filter(x => x !== c)" :key="o" :value="o">{{ o }}</option>
              </select>
            </label>
          </div>
          <div class="row2">
            <label class="field"><span>{{ tr('欄標題') }}</span><input :value="col(c).label ?? ''" maxlength="60" :placeholder="c" @input="setCol(c, 'label', ($event.target as HTMLInputElement).value || undefined)" /></label>
            <label class="field"><span>{{ tr('上方分組標題') }}</span><input :value="col(c).group ?? ''" maxlength="60" :placeholder="tr('例如：庫存')" @input="setCol(c, 'group', ($event.target as HTMLInputElement).value || undefined)" /></label>
          </div>
          <label v-if="col(c).display === 'status' || col(c).display === 'diverging'" class="check sm">
            <input type="checkbox" :checked="!!col(c).invert" @change="setCol(c, 'invert', ($event.target as HTMLInputElement).checked || undefined)" />
            {{ col(c).display === 'status' ? tr('越大越好（超過目標為綠燈）') : tr('越大越好（增加為藍色）') }}
          </label>
        </template>
      </div>
      <p v-if="unknown.length" class="warn small">{{ tr('查詢結果沒有這些欄位，樣式不會套用：{0}', unknown.join('、')) }}</p>
    </template>
  </div>
</template>

<style scoped>
.table-style { display: flex; flex-direction: column; gap: 6px; }
.col { border-top: 1px solid var(--line); padding-top: 6px; display: flex; flex-direction: column; gap: 4px; }
.col-head { display: flex; align-items: center; gap: 10px; }
.col-head b { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 12.5px; }
.row2 { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; }
.row2 .field { margin: 0; }
.check.sm { font-size: 12px; }
.warn { color: #B54708; margin: 0; }
</style>
