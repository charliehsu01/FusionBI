<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { LOCALES, locale, setLocale, tr, type Locale } from '@/i18n'
import { useReportStore } from '@/stores/report'

/** 切換語系：記在這個瀏覽器並重新載入頁面 */
const props = withDefaults(defineProps<{ dark?: boolean }>(), { dark: false })
const open = ref(false)
const report = useReportStore()
const current = LOCALES.find(l => l.id === locale) ?? LOCALES[0]
const root = ref<HTMLElement>()

// 點一下打開、再點一下或點外面才關（不用滑鼠移開就關，選單不會一移動就消失）
function onDocClick(e: MouseEvent) {
  if (open.value && root.value && !root.value.contains(e.target as Node)) open.value = false
}
function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape') open.value = false
}
onMounted(() => { document.addEventListener('mousedown', onDocClick); document.addEventListener('keydown', onKey) })
onBeforeUnmount(() => { document.removeEventListener('mousedown', onDocClick); document.removeEventListener('keydown', onKey) })

function pick(id: Locale) {
  open.value = false
  if (id === locale) return
  if (report.dirty && !confirm(tr('切換語言會重新載入頁面，報表還沒儲存的修改會不見。確定要切換嗎？'))) return
  setLocale(id)
}
</script>

<template>
  <div ref="root" class="lang" :class="{ dark: props.dark, open }">
    <button class="lang-btn" :title="tr('切換語言')" :aria-label="tr('切換語言')" :aria-expanded="open" @click="open = !open">
      <Icon name="globe" :size="14" /> <span>{{ current.short }}</span>
    </button>
    <div v-if="open" class="lang-menu" role="menu">
      <button v-for="l in LOCALES" :key="l.id" role="menuitemradio" :aria-checked="l.id === locale" :class="{ on: l.id === locale }" @click="pick(l.id)">
        <span class="check"><Icon v-if="l.id === locale" name="check" :size="12" /></span>{{ l.label }}
      </button>
    </div>
  </div>
</template>

<style scoped>
.lang { position: relative; }
.lang-btn { display: inline-flex; align-items: center; gap: 5px; min-height: 28px; background: none; border: 1px solid transparent; border-radius: 4px; color: inherit; font: inherit; font-size: 12px; cursor: pointer; padding: 4px 9px; }
.lang-btn:hover, .open .lang-btn { border-color: rgba(127, 127, 127, .4); background: rgba(127, 127, 127, .15); }
.lang-btn:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; }
.dark .lang-btn { color: #fff; }
.lang-menu { position: absolute; right: 0; top: calc(100% + 6px); z-index: 60; background: #fff; color: var(--fg-1); border: 1px solid var(--line); border-radius: 6px; box-shadow: 0 6px 18px rgba(0, 0, 0, .12); padding: 4px; min-width: 160px; }
.lang-menu button { display: flex; align-items: center; gap: 6px; width: 100%; border: none; background: none; font: inherit; font-size: 13px; padding: 9px 12px; border-radius: 4px; cursor: pointer; text-align: left; color: var(--fg-1); }
.lang-menu button:hover { background: #F3F2F1; }
.lang-menu button.on { font-weight: 600; }
.check { width: 14px; display: inline-flex; color: var(--accent); }
</style>
