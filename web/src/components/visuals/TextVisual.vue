<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, nextTick, ref } from 'vue'
import type { WidgetSpec } from '@/api/types'
import { useReportStore } from '@/stores/report'
import { isColor } from '@/utils/theme'

/** 文字區塊：純文字標籤 / 段落標題。編輯模式下雙擊可以直接改字。 */
const props = defineProps<{ widget: WidgetSpec; editable?: boolean }>()
const report = useReportStore()

/** {{參數}} 換成報表參數目前的值（例如「期間：{{start_date}} ~ {{end_date}}」） */
const display = computed(() =>
  (props.widget.text ?? '').replace(/\{\{\s*([\w.-]+)\s*\}\}/g, (m, k: string) => {
    const v = report.params?.[k]
    return v === undefined || v === null || v === '' ? m : String(v)
  }))

const style = computed(() => {
  const st = props.widget.textStyle ?? {}
  const size = typeof st.size === 'number' && st.size >= 10 && st.size <= 72 ? st.size : 16
  return {
    fontSize: `${size}px`,
    fontWeight: st.bold ? 600 : 400,
    fontStyle: st.italic ? 'italic' : 'normal',
    textAlign: st.align ?? 'left',
    color: isColor(st.color) ? st.color : undefined,
  } as Record<string, string | number | undefined>
})

const editing = ref(false)
const box = ref<HTMLTextAreaElement>()
async function startEdit() {
  if (!props.editable) return
  editing.value = true
  await nextTick()
  box.value?.focus()
  box.value?.select()
}
function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape' || (e.key === 'Enter' && (e.metaKey || e.ctrlKey))) editing.value = false
}
</script>

<template>
  <div class="text-visual" :class="['v-' + (widget.textStyle?.vAlign ?? 'middle')]" @dblclick="startEdit">
    <textarea
      v-if="editing"
      ref="box"
      v-model="widget.text"
      class="inline-edit"
      :style="style"
      :placeholder="tr('輸入文字…')"
      @blur="editing = false"
      @keydown="onKey"
      @mousedown.stop
    />
    <div v-else-if="display" class="txt-wrap" :style="{ textAlign: style.textAlign as any }">
      <div class="txt" :style="style">{{ display }}</div>
      <div v-if="widget.subtitle" class="sub">{{ widget.subtitle }}</div>
    </div>
    <div v-else class="txt empty" :style="style">{{ editable ? tr('雙擊輸入文字') : '' }}</div>
  </div>
</template>

<style scoped>
.text-visual { height: 100%; display: flex; flex-direction: column; min-height: 0; overflow: hidden; }
.v-top { justify-content: flex-start; }
.v-middle { justify-content: center; }
.v-bottom { justify-content: flex-end; }
.txt { white-space: pre-wrap; overflow-wrap: anywhere; line-height: 1.35; }
.txt.empty { color: #A19F9D; font-style: italic; }
.inline-edit { width: 100%; height: 100%; resize: none; border: 1px dashed var(--accent); background: rgba(255, 255, 255, 0.85); font-family: inherit; line-height: 1.35; padding: 2px 4px; box-sizing: border-box; color: #252423; }
.sub { font-size: 12.5px; color: var(--rt-text-2, #667085); margin-top: 3px; white-space: pre-wrap; }
</style>
