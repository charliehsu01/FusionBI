<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { basicSetup } from 'codemirror'
import { EditorView, keymap, Decoration, MatchDecorator, ViewPlugin, type DecorationSet, type ViewUpdate } from '@codemirror/view'
import { EditorState } from '@codemirror/state'
import { indentWithTab } from '@codemirror/commands'
import { html } from '@codemirror/lang-html'

/**
 * 程式碼編輯器（CodeMirror 6）：行號、語法上色、自動縮排、括號 / 標籤自動補齊、
 * 摺疊、Ctrl/⌘+F 搜尋取代、Tab 縮排、復原。{{欄位}} 這類範本語法另外標色。
 */
const props = withDefaults(defineProps<{ modelValue?: string | null; language?: 'html'; minHeight?: number }>(), {
  modelValue: '',
  language: 'html',
  minHeight: 280,
})
const emit = defineEmits<{ 'update:modelValue': [value: string] }>()

const host = ref<HTMLDivElement>()
let view: EditorView | undefined

// {{ … }} 範本語法：紫色底，和 HTML 標籤區分
const templateMark = Decoration.mark({ class: 'cm-fb-template' })
const templateDecorator = new MatchDecorator({ regexp: /\{\{[^}]*\}\}/g, decoration: () => templateMark })
const templateHighlight = ViewPlugin.fromClass(class {
  decorations: DecorationSet
  constructor(v: EditorView) { this.decorations = templateDecorator.createDeco(v) }
  update(u: ViewUpdate) { this.decorations = templateDecorator.updateDeco(u, this.decorations) }
}, { decorations: v => v.decorations })

const theme = EditorView.theme({
  '&': { fontSize: '12px', height: '100%', backgroundColor: '#fff' },
  '.cm-scroller': { fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace', lineHeight: '1.55' },
  '.cm-gutters': { backgroundColor: '#FAF9F8', color: '#A19F9D', borderRight: '1px solid #EDEBE9' },
  '.cm-activeLineGutter': { backgroundColor: '#F3F2F1', color: '#323130' },
  '.cm-activeLine': { backgroundColor: 'rgba(0, 120, 212, 0.05)' },
  '&.cm-focused': { outline: 'none' },
  '.cm-fb-template': { backgroundColor: 'rgba(135, 100, 184, 0.12)', color: '#6B3FA0', borderRadius: '2px' },
})

onMounted(() => {
  view = new EditorView({
    parent: host.value!,
    state: EditorState.create({
      doc: props.modelValue ?? '',
      extensions: [
        basicSetup,
        keymap.of([indentWithTab]),
        html(),
        templateHighlight,
        theme,
        EditorState.tabSize.of(2),
        EditorView.lineWrapping,
        EditorView.updateListener.of(u => { if (u.docChanged) emit('update:modelValue', u.state.doc.toString()) }),
      ],
    }),
  })
})

// 外部改了內容（套用樣板、復原整份報表）時同步進編輯器；自己打字造成的更新不重設，游標才不會跳走
watch(() => props.modelValue, v => {
  if (!view) return
  const next = v ?? ''
  if (next !== view.state.doc.toString()) view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: next } })
})

onBeforeUnmount(() => view?.destroy())

/** 在游標位置插入文字（插入欄位用） */
function insert(text: string) {
  if (!view) return
  const { from, to } = view.state.selection.main
  view.dispatch({ changes: { from, to, insert: text }, selection: { anchor: from + text.length } })
  view.focus()
}
defineExpose({ insert })
</script>

<template>
  <div ref="host" class="code-editor" :style="{ height: minHeight + 'px' }" />
</template>

<style scoped>
.code-editor {
  border: 1px solid var(--line, #C8C6C4);
  border-radius: 2px;
  overflow: hidden;
  resize: vertical;
  min-height: 140px;
}
.code-editor:focus-within { border-color: var(--accent, #0F6CBD); }
</style>
