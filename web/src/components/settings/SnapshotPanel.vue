<script setup lang="ts">
import { dateLocale, tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import BrandLogo from '@/components/common/BrandLogo.vue'
import MockBrowser from './MockBrowser.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { brand } from '@/utils/brand'
import { absoluteUrl } from '@/utils/base'
import { applySnapshotMark, DEFAULT_WATERMARK, DEFAULT_WATERMARK_SIZE, fillWatermark, WATERMARK_SIZE, watermarkImage } from '@/utils/watermark'

/** 「設定 → 快照」：快照畫面的浮水印（文字與字的大小），存檔後立即生效。 */
const app = useAppStore()
const auth = useAuthStore()
const loaded = ref(false)
const saving = ref(false)
/** 浮水印文字；空白 = 不加 */
const watermark = ref(DEFAULT_WATERMARK)
/** 浮水印字的大小（px） */
const markSize = ref(DEFAULT_WATERMARK_SIZE)
const MAX_LEN = 80

onMounted(async () => {
  try {
    const s = (await api.settings()).snapshot
    watermark.value = s?.watermark ?? DEFAULT_WATERMARK
    markSize.value = s?.watermarkSize ?? DEFAULT_WATERMARK_SIZE
  } catch (e) {
    app.notify('error', tr('讀取快照設定失敗：') + errorMessage(e), 8000)
  } finally {
    loaded.value = true
  }
})

const me = computed(() => auth.user?.displayName || auth.user?.username || 'admin')
const isDefault = computed(() => watermark.value === DEFAULT_WATERMARK && markSize.value === DEFAULT_WATERMARK_SIZE)
/** 浮水印文字套上範例的網站名稱、時間與使用者 */
const sampleMark = computed(() => {
  if (!watermark.value.trim()) return ''
  const when = new Date().toLocaleString(dateLocale, { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
  return fillWatermark(watermark.value, { site: brand.name, time: when, user: me.value, report: tr('銷售總覽') })
})
/** 和實際快照用同一個畫法；預覽畫面比較小，字級等比縮小、顏色稍深一點才看得出來 */
const PREVIEW_SCALE = 0.75
const markBg = computed(() => (sampleMark.value ? watermarkImage(sampleMark.value, markSize.value * PREVIEW_SCALE, 0.14) : 'none'))
const address = computed(() => absoluteUrl('view/sales-overview?mode=snapshot').replace(/^https?:\/\//, ''))

function insert(tag: string) {
  const next = (watermark.value.trim() ? watermark.value.trimEnd() + ' · ' : '') + tag
  if (next.length <= MAX_LEN) watermark.value = next
}

async function save() {
  if (watermark.value.length > MAX_LEN) return app.notify('error', tr('浮水印文字最多 80 個字。'))
  markSize.value = Math.min(WATERMARK_SIZE.max, Math.max(WATERMARK_SIZE.min, Math.round(markSize.value || DEFAULT_WATERMARK_SIZE)))
  saving.value = true
  try {
    const r = await api.saveSnapshotSettings({ watermark: watermark.value.trim(), watermarkSize: markSize.value })
    watermark.value = r.watermark ?? DEFAULT_WATERMARK
    markSize.value = r.watermarkSize ?? DEFAULT_WATERMARK_SIZE
    applySnapshotMark({ watermark: watermark.value, watermarkSize: markSize.value })
    app.notify('success', tr('已更新快照設定'))
  } catch (e) {
    app.notify('error', tr('儲存失敗：') + errorMessage(e), 8000)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section v-if="loaded" class="narrow">
    <h2>{{ tr('快照') }}</h2>
    <p class="muted">{{ tr('快照是報表在發佈當下的固定結果，在報表的「發佈」裡發佈，可保存 1、3 或 7 天，登入後才看得到。這裡設定快照畫面上的浮水印，存檔後立即生效。') }}</p>

    <h3>{{ tr('浮水印') }}</h3>
    <label class="field">
      <span class="sr-only">{{ tr('浮水印文字') }}</span>
      <input v-model="watermark" :maxlength="MAX_LEN" :placeholder="tr('留空 = 不加浮水印')" />
      <small class="muted">
        {{ tr('顯示在快照畫面上，截圖或翻拍出去也看得出是哪一份、誰看的。可以插入：') }}
        <button class="chip" type="button" @click="insert('{site}')">{{ tr('{site} 網站名稱') }}</button>
        <button class="chip" type="button" @click="insert('{time}')">{{ tr('{time} 快照時間') }}</button>
        <button class="chip" type="button" @click="insert('{user}')">{{ tr('{user} 看的人') }}</button>
        <button class="chip" type="button" @click="insert('{report}')">{{ tr('{report} 報表名稱') }}</button>
        <button v-if="!isDefault" class="link" type="button" @click="watermark = DEFAULT_WATERMARK; markSize = DEFAULT_WATERMARK_SIZE">{{ tr('還原預設') }}</button>
      </small>
    </label>
    <div class="size-row">
      <label for="mark-size">{{ tr('字的大小') }}</label>
      <input id="mark-size" v-model.number="markSize" type="range" :min="WATERMARK_SIZE.min" :max="WATERMARK_SIZE.max" step="1" :disabled="!watermark.trim()" />
      <input v-model.number="markSize" type="number" class="size-num" :min="WATERMARK_SIZE.min" :max="WATERMARK_SIZE.max" :disabled="!watermark.trim()" :aria-label="tr('字的大小')" />
      <span class="muted small">px</span>
    </div>

    <h3>{{ tr('預覽') }}</h3>
    <MockBrowser :tab-title="tr('銷售總覽 · {0}', brand.name)" :address="address">
      <template #icon><BrandLogo :size="13" :value="brand" /></template>
      <div class="snap">
        <div class="s-bar">
          <BrandLogo :size="13" :value="brand" /><b>{{ tr('銷售總覽') }}</b>
          <span class="s-badge">{{ tr('快照') }}</span>
        </div>
        <div class="s-body">
          <div class="kpis"><span v-for="n in 3" :key="n"><i /><b /></span></div>
          <div class="chart"><i v-for="n in 9" :key="n" :style="{ height: [40, 62, 48, 80, 66, 90, 58, 74, 86][n - 1] + '%' }" /></div>
        </div>
        <div class="mark" :style="{ backgroundImage: markBg }" />
        <p v-if="!sampleMark" class="no-mark">{{ tr('不加浮水印') }}</p>
      </div>
    </MockBrowser>

    <div class="foot">
      <button class="btn primary" :disabled="saving" @click="save">{{ saving ? tr('儲存中…') : tr('儲存') }}</button>
    </div>
  </section>
</template>

<style scoped>
.narrow { max-width: 820px; }
.narrow > p { line-height: 1.7; }
h3 { font-size: 15px; margin: 22px 0 8px; }
.field { display: flex; flex-direction: column; gap: 4px; max-width: 560px; }
.field input { padding: 6px 8px; border: 1px solid var(--line); font-size: 14px; }
.field small { line-height: 1.9; }
.chip { border: 1px solid var(--line); background: #fff; padding: 0 6px; margin: 0 2px; font: inherit; font-size: 12px; cursor: pointer; color: var(--fg-2); }
.chip:hover { border-color: #0F6CBD; color: #0F6CBD; }
.link { border: none; background: none; color: #0F6CBD; cursor: pointer; font-size: 12px; padding: 0 4px; }
.link:hover { text-decoration: underline; }
.size-row { display: flex; align-items: center; gap: 10px; margin-top: 10px; font-size: 13px; }
.size-row label { font-weight: 600; }
.size-row input[type=range] { width: 200px; accent-color: #0F6CBD; }
.size-num { width: 60px; padding: 3px 6px; border: 1px solid var(--line); font-size: 13px; }
.sr-only { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); }
.snap { position: relative; height: 100%; background: #fff; }
.s-bar { height: 32px; display: flex; align-items: center; gap: 7px; padding: 0 12px; border-bottom: 1px solid var(--line); font-size: 12.5px; }
.s-badge { font-size: 10.5px; padding: 0 6px; border-radius: 8px; background: #F2C811; color: #252423; font-weight: 600; }
.s-body { padding: 14px 18px; }
.kpis { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
.kpis span { border: 1px solid var(--line); padding: 8px 10px; display: flex; flex-direction: column; gap: 6px; }
.kpis i { height: 6px; width: 50%; background: #E1DFDD; }
.kpis b { height: 14px; width: 70%; background: #252423; opacity: 0.8; }
.chart { margin-top: 14px; height: 140px; display: flex; align-items: flex-end; gap: 8px; border-bottom: 1px solid var(--line); padding: 0 6px; }
.chart i { flex: 1; background: #118DFF; opacity: 0.8; }
.mark { position: absolute; inset: 32px 0 0 0; z-index: 1; pointer-events: none; }
.no-mark { position: absolute; right: 12px; bottom: 8px; margin: 0; font-size: 12px; color: var(--fg-3); }
.foot { margin-top: 24px; }
</style>
