<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onBeforeUnmount, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'
import type { WidgetSpec } from '@/api/types'

/**
 * 請 Copilot 修改 HTML 區塊：輸入一句話，AI 改好範本後直接套用（畫布上馬上看到），
 * 不滿意可以按「復原」回到修改前，也可以接著再下一句。
 */
const props = defineProps<{ widget: WidgetSpec }>()
const app = useAppStore()
const report = useReportStore()

const configured = computed(() => !!app.status?.llm.configured)
const instruction = ref('')
const busy = ref(false)
const error = ref<string>()
const done = ref<{ summary?: string; warnings: string[]; before: string; after: string }>()
let controller: AbortController | undefined

const suggestions = [tr('改成三欄排列'), tr('數字放大、加上千分位'), tr('依數值高低加上紅綠燈號'), tr('改成深色卡片風格'), tr('加上標題和一句說明')]

async function send(text = instruction.value) {
  const ask = text.trim()
  if (!ask || busy.value) return
  const result = report.results[props.widget.id]
  busy.value = true
  error.value = undefined
  done.value = undefined
  controller = new AbortController()
  const before = props.widget.html ?? ''
  try {
    const r = await api.editHtml({
      html: before,
      instruction: ask,
      columns: result?.columns ?? [],
      rows: result?.rows ?? [],
      theme: report.spec?.theme ?? null,
      title: props.widget.title,
    }, controller.signal)
    props.widget.html = r.html
    done.value = { summary: r.summary, warnings: r.warnings, before, after: r.html }
    instruction.value = ''
  } catch (e) {
    if ((e as Error)?.name !== 'AbortError') error.value = errorMessage(e)
  } finally {
    busy.value = false
    controller = undefined
  }
}

function cancel() { controller?.abort() }

function undo() {
  if (!done.value) return
  props.widget.html = done.value.before
  done.value = undefined
}

function onKey(e: KeyboardEvent) {
  if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) { e.preventDefault(); void send() }
}
onBeforeUnmount(cancel)
</script>

<template>
  <div v-if="configured" class="copilot-bar">
    <div class="ask">
      <Icon name="sparkle" :size="14" class="spark" />
      <textarea
        v-model="instruction" rows="2" :disabled="busy"
        :placeholder="tr('請 Copilot 修改，例如：改成三欄、數字變大、加上漲跌顏色（⌘/Ctrl + Enter 送出）')"
        @keydown="onKey"
      />
      <button class="btn sm primary" :disabled="busy || !instruction.trim()" @click="send()">{{ tr('修改') }}</button>
    </div>
    <div v-if="!busy && !done" class="chips">
      <button v-for="s in suggestions" :key="s" class="chip" @click="send(s)">{{ s }}</button>
    </div>
    <div v-if="busy" class="status small"><span class="spinner sm" /> {{ tr('Copilot 修改中…') }} <button class="link" @click="cancel">{{ tr('取消') }}</button></div>
    <div v-if="done" class="status ok small">
      <span>✓ {{ done.summary || tr('已修改範本') }}</span>
      <button class="btn sm" :title="tr('回到修改前的範本')" @click="undo">{{ tr('復原') }}</button>
    </div>
    <ul v-if="done?.warnings.length" class="warn small"><li v-for="w in done.warnings" :key="w">{{ w }}</li></ul>
    <div v-if="error" class="err small">{{ error }}</div>
  </div>
</template>

<style scoped>
.copilot-bar { border: 1px solid #E1D6F2; background: #FAF7FD; padding: 6px; display: flex; flex-direction: column; gap: 6px; border-radius: 2px; }
.ask { display: grid; grid-template-columns: 16px 1fr auto; gap: 6px; align-items: start; }
.spark { color: #8764B8; margin-top: 4px; }
.ask textarea { font: inherit; font-size: 12px; resize: vertical; min-height: 36px; padding: 4px 6px; border: 1px solid var(--line); background: #fff; }
.chips { display: flex; flex-wrap: wrap; gap: 4px; }
.chip { font: inherit; font-size: 11px; border: 1px solid #D9CCEB; background: #fff; color: #5C2E91; padding: 1px 7px; cursor: pointer; border-radius: 10px; }
.chip:hover { background: #F1EAF9; }
.status { display: flex; align-items: center; gap: 8px; color: var(--fg-2); }
.status.ok { color: #0E700E; justify-content: space-between; }
.link { border: 0; background: none; color: var(--accent); cursor: pointer; font: inherit; padding: 0; }
.warn { color: #8A6100; margin: 0; padding-left: 16px; }
.err { color: var(--danger); white-space: pre-wrap; }
</style>
