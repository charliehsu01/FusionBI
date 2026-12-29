<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onBeforeUnmount } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import type { ReportTheme } from '@/api/types'
import { isColor, THEME_PRESETS } from '@/utils/theme'
import { PALETTE } from '@/utils/format'

/** 報表主題：改了立刻套用到畫面（跟著報表一起儲存）。 */
const emit = defineEmits<{ close: [] }>()
const report = useReportStore()
const editable = computed(() => report.mode === 'edit')
const theme = computed(() => report.spec?.theme ?? null)

type ColorKey = 'background' | 'card' | 'text' | 'accent'
const fields: { key: ColorKey; label: string; fallback: string; hint: string }[] = [
  { key: 'background', label: tr('頁面背景'), fallback: '#FFFFFF', hint: tr('報表頁面底色') },
  { key: 'card', label: tr('卡片背景'), fallback: '#FFFFFF', hint: tr('每個視覺效果的底色') },
  { key: 'text', label: tr('文字'), fallback: '#252423', hint: tr('標題、座標軸、表格文字') },
  { key: 'accent', label: tr('強調色'), fallback: '#252423', hint: tr('KPI 數值、選取狀態') },
]

// HTML 區塊的樣式在伺服器套用，主題變更後稍等一下再重新執行（只有用到 HTML 區塊時）
let timer: number | undefined
function refreshHtml() {
  if (!report.spec?.pages.some(p => p.widgets.some(w => w.type === 'html'))) return
  window.clearTimeout(timer)
  timer = window.setTimeout(() => void report.run(), 700)
}
onBeforeUnmount(() => window.clearTimeout(timer))

function update(patch: Partial<ReportTheme>) {
  if (!report.spec) return
  const next: ReportTheme = { ...(report.spec.theme ?? {}), ...patch }
  for (const k of Object.keys(next) as (keyof ReportTheme)[]) if (next[k] === undefined || next[k] === null) delete next[k]
  if (next.palette && !next.palette.length) delete next.palette
  report.spec.theme = Object.keys(next).length ? next : null
  refreshHtml()
}

function applyPreset(t: ReportTheme | null) {
  if (!report.spec) return
  // 套用配色時保留目前的整體風格（精緻 / 經典）
  const look = report.spec.theme?.look
  const next = t ? JSON.parse(JSON.stringify(t)) as ReportTheme : null
  report.spec.theme = look ? { ...(next ?? {}), look } : next
  refreshHtml()
}

const presetKey = (t: ReportTheme | null) => JSON.stringify(t ?? null)
const currentKey = computed(() => presetKey(theme.value))

function setColor(key: ColorKey, value: string) {
  update({ [key]: value })
}
function setHex(key: ColorKey, e: Event) {
  const v = (e.target as HTMLInputElement).value.trim()
  if (v === '') update({ [key]: undefined })
  else if (isColor(v)) update({ [key]: v.toUpperCase() })
}

const palette = computed(() => theme.value?.palette?.length ? theme.value.palette : null)
function setPaletteColor(i: number, value: string) {
  const p = [...(palette.value ?? PALETTE)]
  p[i] = value.toUpperCase()
  update({ palette: p })
}
function addPaletteColor() {
  const p = [...(palette.value ?? PALETTE.slice(0, 6))]
  if (p.length < 12) p.push(PALETTE[p.length % PALETTE.length])
  update({ palette: p })
}
function removePaletteColor(i: number) {
  const p = [...(palette.value ?? PALETTE)]
  p.splice(i, 1)
  update({ palette: p })
}

/** <input type="color"> 只接受 #RRGGBB */
const six = (c?: string | null) => {
  if (!isColor(c)) return '#000000'
  return c.length === 4 ? '#' + c.slice(1).split('').map(x => x + x).join('') : c.slice(0, 7)
}
</script>

<template>
  <div class="pane theme-pane">
    <div class="pane-head">
      <h2><Icon name="palette" /> {{ tr('報表主題') }}</h2>
      <button class="btn-icon" :title="tr('關閉')" @click="emit('close')"><Icon name="close" /></button>
    </div>
    <div class="pane-body">
      <p v-if="!editable" class="muted small note">{{ tr('切換到「編輯」模式才能修改主題。') }}</p>
      <p class="muted small">{{ tr('改了會立刻套用到畫面，跟著報表一起儲存。也可以在 Copilot 貼上參考圖片，讓 AI 照圖片的版面與配色設計。') }}</p>

      <h3>{{ tr('整體風格') }}</h3>
      <div class="looks">
        <button :class="{ on: theme?.look !== 'classic' }" :disabled="!editable" @click="update({ look: undefined })">
          <b>{{ tr('精緻') }}</b><span>{{ tr('柔和陰影、圓角卡片、平滑曲線與漸層') }}</span>
        </button>
        <button :class="{ on: theme?.look === 'classic' }" :disabled="!editable" @click="update({ look: 'classic' })">
          <b>{{ tr('經典') }}</b><span>{{ tr('樸素的商業報表樣式') }}</span>
        </button>
      </div>

      <h3>{{ tr('快速套用') }}</h3>
      <div class="presets">
        <button v-for="p in THEME_PRESETS" :key="p.name" class="preset" :class="{ on: currentKey === presetKey(p.theme) }"
                :disabled="!editable" @click="applyPreset(p.theme)">
          <span class="sample" :style="{ background: p.theme?.background ?? '#EAEAEA' }">
            <span class="card" :style="{ background: p.theme?.card ?? '#FFFFFF', borderRadius: (p.theme?.radius ?? 0) / 2 + 'px' }">
              <i v-for="(c, i) in (p.theme?.palette ?? PALETTE).slice(0, 4)" :key="i" :style="{ background: c, height: 30 + ((i * 37) % 60) + '%' }" />
            </span>
          </span>
          <span class="name">{{ p.name }}</span>
        </button>
      </div>

      <h3>{{ tr('顏色') }}</h3>
      <div v-for="f in fields" :key="f.key" class="color-row" :title="f.hint">
        <span class="label">{{ f.label }}</span>
        <input type="color" :value="six(theme?.[f.key] ?? f.fallback)" :disabled="!editable" @input="setColor(f.key, ($event.target as HTMLInputElement).value.toUpperCase())" />
        <input class="hex" :value="theme?.[f.key] ?? ''" :placeholder="tr('預設 ') + f.fallback" :disabled="!editable" spellcheck="false" @change="setHex(f.key, $event)" />
        <button v-if="theme?.[f.key]" class="btn-icon sm" :title="tr('改回預設')" :disabled="!editable" @click="update({ [f.key]: undefined })"><Icon name="close" :size="12" /></button>
      </div>

      <h3>{{ tr('圖表配色') }} <span v-if="!palette" class="muted small">{{ tr('（預設）') }}</span></h3>
      <div class="palette">
        <span v-for="(c, i) in (palette ?? PALETTE)" :key="i" class="swatch">
          <input type="color" :value="six(c)" :disabled="!editable" :title="c" @input="setPaletteColor(i, ($event.target as HTMLInputElement).value)" />
          <button v-if="palette && palette.length > 2" class="rm" :title="tr('移除')" :disabled="!editable" @click="removePaletteColor(i)">×</button>
        </span>
        <button class="btn-icon add" :title="tr('新增顏色')" :disabled="!editable || (palette?.length ?? 0) >= 12" @click="addPaletteColor"><Icon name="plus" :size="12" /></button>
      </div>
      <button v-if="palette" class="link small" :disabled="!editable" @click="update({ palette: undefined })">{{ tr('改回預設配色') }}</button>

      <h3>{{ tr('卡片圓角') }} <span class="muted small">{{ theme?.radius ?? (theme?.look === 'classic' ? 0 : 12) }} px</span></h3>
      <input type="range" min="0" max="24" :value="theme?.radius ?? (theme?.look === 'classic' ? 0 : 12)" :disabled="!editable" class="range"
             @input="update({ radius: Number(($event.target as HTMLInputElement).value) || undefined })" />

      <button class="btn sm reset" :disabled="!editable || !theme" @click="applyPreset(null)"><Icon name="refresh" :size="12" /> {{ tr('清除主題（恢復預設樣式）') }}</button>
    </div>
  </div>
</template>

<style scoped>
h3 { font-size: 12px; font-weight: 600; margin: 16px 0 8px; display: flex; gap: 6px; align-items: baseline; }
.note { background: #FFF4CE; color: #8A6100; padding: 6px 8px; }
.looks { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; }
.looks button { border: 1px solid var(--line); background: #fff; padding: 6px 8px; text-align: left; cursor: pointer; font: inherit; display: flex; flex-direction: column; gap: 2px; border-radius: 6px; }
.looks button b { font-size: 12px; }
.looks button span { font-size: 11px; color: var(--fg-2); line-height: 1.4; }
.looks button.on { border-color: var(--accent); box-shadow: 0 0 0 1px var(--accent); }
.presets { display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; }
.preset { border: 1px solid var(--line); background: #fff; padding: 4px; cursor: pointer; display: flex; flex-direction: column; gap: 4px; font: inherit; font-size: 11px; }
.preset.on { border-color: #252423; box-shadow: 0 0 0 1px #252423; }
.preset:disabled { cursor: default; opacity: 0.6; }
.sample { height: 44px; display: flex; padding: 6px; }
.sample .card { flex: 1; display: flex; align-items: flex-end; gap: 3px; padding: 4px 6px; box-shadow: 0 1px 2px rgba(0,0,0,.12); }
.sample i { flex: 1; display: block; }
.color-row { display: grid; grid-template-columns: 64px 32px 1fr 22px; align-items: center; gap: 6px; margin-bottom: 6px; font-size: 12px; }
.color-row input[type=color], .swatch input { width: 32px; height: 24px; padding: 0; border: 1px solid var(--line); background: none; cursor: pointer; }
.hex { font-family: ui-monospace, monospace; font-size: 12px; padding: 3px 6px; min-width: 0; }
.palette { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.swatch { position: relative; }
.swatch .rm { position: absolute; top: -6px; right: -6px; width: 14px; height: 14px; border-radius: 50%; border: none; background: #605E5C; color: #fff; font-size: 10px; line-height: 14px; padding: 0; cursor: pointer; display: none; }
.swatch:hover .rm { display: block; }
.add { border: 1px dashed var(--line); width: 32px; height: 24px; }
.link { border: none; background: none; color: var(--accent); padding: 0; margin-top: 6px; cursor: pointer; }
.range { width: 100%; }
.reset { margin-top: 18px; }
</style>
