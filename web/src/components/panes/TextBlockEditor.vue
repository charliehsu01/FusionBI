<script setup lang="ts">
import { tr } from '@/i18n'
import { computed } from 'vue'
import Icon from '@/components/common/Icon.vue'
import type { TextStyle, WidgetSpec } from '@/api/types'
import { useReportStore } from '@/stores/report'
import { isColor } from '@/utils/theme'

/** 文字區塊：part = content 只顯示文字內容（資料欄位頁）；style 只顯示字級、對齊、顏色與背景（樣式頁）；省略 = 全部 */
const props = defineProps<{ widget: WidgetSpec; part?: 'content' | 'style' }>()
const report = useReportStore()
const st = computed<TextStyle>(() => props.widget.textStyle ?? {})

function assign(next: TextStyle) {
  for (const k of Object.keys(next) as (keyof TextStyle)[]) if (next[k] === undefined || next[k] === null || next[k] === false) delete next[k]
  props.widget.textStyle = Object.keys(next).length ? next : undefined
}
function set<K extends keyof TextStyle>(key: K, value: TextStyle[K] | undefined) {
  assign({ ...(props.widget.textStyle ?? {}), [key]: value })
}

/** 常用的字級組合 */
const presets: { label: string; style: TextStyle }[] = [
  { label: tr('大標題'), style: { size: 28, bold: true } },
  { label: tr('段落標題'), style: { size: 20, bold: true } },
  { label: tr('內文'), style: { size: 14 } },
  { label: tr('註解'), style: { size: 12, italic: true, color: '#605E5C' } },
]
function applyPreset(p: TextStyle) {
  assign({ ...(props.widget.textStyle ?? {}), size: p.size, bold: p.bold, italic: p.italic, color: p.color })
}

const sizes = [10, 11, 12, 13, 14, 16, 18, 20, 24, 28, 32, 40, 48, 56, 64, 72]
const bgMode = computed(() => !st.value.background ? 'none' : st.value.background === 'card' || st.value.background === 'accent' ? st.value.background : 'custom')
function setBg(mode: string) {
  if (mode === 'none') set('background', undefined)
  else if (mode === 'custom') set('background', isColor(st.value.background) ? st.value.background : '#FFF4CE')
  else set('background', mode)
}

const paramNames = computed(() => report.spec?.parameters.map(p => p.name) ?? [])
function insertParam(name: string) {
  props.widget.text = (props.widget.text ?? '') + `{{${name}}}`
}
</script>

<template>
  <div class="text-editor">
    <template v-if="part !== 'style'">
    <label class="field">
      <span>{{ tr('文字內容') }}</span>
      <textarea v-model="widget.text" rows="4" :placeholder="tr('輸入要顯示的文字，可以換行')" />
    </label>
    <div v-if="paramNames.length" class="params">
      <span class="muted small">{{ tr('插入參數：') }}</span>
      <button v-for="p in paramNames" :key="p" class="chip" :title="tr('插入 {{{0}}}，顯示報表參數目前的值', p)" @click="insertParam(p)">{{ p }}</button>
    </div>
    <p class="muted small tip">{{ tr('也可以在畫布上雙擊文字直接修改（Esc 或 ⌘/Ctrl + Enter 結束）。') }}</p>
    </template>

    <template v-if="part !== 'content'">

    <div class="presets">
      <button v-for="p in presets" :key="p.label" class="btn sm" @click="applyPreset(p.style)">{{ p.label }}</button>
    </div>

    <div class="grid2">
      <label class="field"><span>{{ tr('字級') }}</span>
        <select :value="st.size ?? 16" @change="set('size', Number(($event.target as HTMLSelectElement).value))">
          <option v-for="s in sizes" :key="s" :value="s">{{ s }} px</option>
        </select>
      </label>
      <div class="field"><span>{{ tr('樣式') }}</span>
        <div class="toggles">
          <button class="tg" :class="{ on: st.bold }" :title="tr('粗體')" @click="set('bold', !st.bold)"><b>B</b></button>
          <button class="tg" :class="{ on: st.italic }" :title="tr('斜體')" @click="set('italic', !st.italic)"><i>I</i></button>
        </div>
      </div>
    </div>

    <div class="grid2">
      <div class="field"><span>{{ tr('水平對齊') }}</span>
        <div class="toggles">
          <button v-for="a in (['left', 'center', 'right'] as const)" :key="a" class="tg" :class="{ on: (st.align ?? 'left') === a }"
                  :title="{ left: tr('靠左'), center: tr('置中'), right: tr('靠右') }[a]" @click="set('align', a === 'left' ? undefined : a)">
            <Icon :name="'align-' + a" :size="14" />
          </button>
        </div>
      </div>
      <div class="field"><span>{{ tr('垂直對齊') }}</span>
        <div class="toggles">
          <button v-for="a in (['top', 'middle', 'bottom'] as const)" :key="a" class="tg" :class="{ on: (st.vAlign ?? 'middle') === a }"
                  @click="set('vAlign', a === 'middle' ? undefined : a)">{{ { top: tr('上'), middle: tr('中'), bottom: tr('下') }[a] }}</button>
        </div>
      </div>
    </div>

    <div class="grid2">
      <div class="field"><span>{{ tr('文字顏色') }}</span>
        <div class="color">
          <input type="color" :value="isColor(st.color) ? st.color.slice(0, 7) : '#252423'" @input="set('color', ($event.target as HTMLInputElement).value.toUpperCase())" />
          <button v-if="st.color" class="link small" @click="set('color', undefined)">{{ tr('跟隨主題') }}</button>
          <span v-else class="muted small">{{ tr('跟隨主題') }}</span>
        </div>
      </div>
      <label class="field"><span>{{ tr('背景') }}</span>
        <select :value="bgMode" @change="setBg(($event.target as HTMLSelectElement).value)">
          <option value="none">{{ tr('透明') }}</option>
          <option value="card">{{ tr('卡片底色') }}</option>
          <option value="accent">{{ tr('強調色（白字）') }}</option>
          <option value="custom">{{ tr('自訂顏色…') }}</option>
        </select>
      </label>
    </div>
    <div v-if="bgMode === 'custom'" class="color">
      <input type="color" :value="isColor(st.background) ? st.background.slice(0, 7) : '#FFF4CE'" @input="set('background', ($event.target as HTMLInputElement).value.toUpperCase())" />
      <span class="muted small">{{ st.background }}</span>
    </div>
    </template>
  </div>
</template>

<style scoped>
.text-editor { display: grid; gap: 8px; margin-bottom: 12px; }
.text-editor textarea { width: 100%; box-sizing: border-box; font: inherit; font-size: 13px; resize: vertical; }
.params { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.chip { font: inherit; font-size: 11px; border: 1px solid var(--line); background: #fff; padding: 1px 6px; cursor: pointer; border-radius: 2px; }
.tip { margin: -4px 0 0; }
.presets { display: flex; flex-wrap: wrap; gap: 4px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.toggles { display: flex; border: 1px solid var(--line); width: fit-content; }
.tg { border: none; background: #fff; min-width: 28px; height: 26px; cursor: pointer; font: inherit; font-size: 12px; display: inline-flex; align-items: center; justify-content: center; }
.tg + .tg { border-left: 1px solid var(--line); }
.tg.on { background: #252423; color: #fff; }
.color { display: flex; align-items: center; gap: 8px; }
.color input[type=color] { width: 36px; height: 24px; padding: 0; border: 1px solid var(--line); background: none; cursor: pointer; }
.link { border: none; background: none; color: var(--accent); padding: 0; cursor: pointer; }
</style>
