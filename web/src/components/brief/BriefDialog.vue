<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, reactive, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import LayoutThumb from './LayoutThumb.vue'
import { useLayouts } from '@/utils/layouts'
import { useAppStore } from '@/stores/app'
import type { ReportBrief } from '@/api/types'
import { imagesFrom, imageToDataUrl, MAX_IMAGES } from '@/utils/image'

/**
 * 建立報表 / 新增頁面的第一步：先問清楚報告對象、目的、說明，再挑版面風格（選填）。
 * 右邊即時顯示選到的版面縮圖。
 */
const props = defineProps<{ scope: 'report' | 'page'; initial?: ReportBrief | null; initialImages?: string[]; pageName?: string; hasData: boolean }>()
const emit = defineEmits<{ next: [brief: ReportBrief, images: string[]]; skip: []; close: [] }>()

const layouts = useLayouts()
const app = useAppStore()
const aiReady = computed(() => !!app.status?.llm.configured)
if (!app.status) void app.loadStatus()
const form = reactive<ReportBrief>({
  audience: props.initial?.audience ?? '',
  purpose: props.scope === 'page' ? '' : (props.initial?.purpose ?? ''),
  description: props.scope === 'page' ? '' : (props.initial?.description ?? ''),
  layoutId: props.scope === 'page' ? null : (props.initial?.layoutId ?? null),
})
const selected = computed(() => layouts.value?.find(l => l.id === form.layoutId))
// ── 參考圖片（選填）：喜歡的報表截圖，AI 學它的版面、配色與元件樣式 ──
const images = ref<string[]>([...(props.initialImages ?? [])])
const imageError = ref('')
const dragging = ref(false)
const fileInput = ref<HTMLInputElement>()
async function addImages(files: File[]) {
  imageError.value = ''
  for (const f of files) {
    if (images.value.length >= MAX_IMAGES) { imageError.value = tr('最多附 {0} 張圖片', MAX_IMAGES); break }
    try { images.value.push(await imageToDataUrl(f)) } catch (e) { imageError.value = (e as Error).message }
  }
}
function onPick(e: Event) {
  const input = e.target as HTMLInputElement
  void addImages([...(input.files ?? [])])
  input.value = ''
}
function onPaste(e: ClipboardEvent) {
  const files = imagesFrom(e.clipboardData)
  if (files.length) { e.preventDefault(); void addImages(files) }
}
function onDrop(e: DragEvent) {
  dragging.value = false
  const files = imagesFrom(e.dataTransfer)
  if (files.length) void addImages(files)
}
const ready = computed(() => !!(form.audience?.trim() || form.purpose?.trim() || form.description?.trim() || images.value.length))

const audiences = [tr('高階主管'), tr('部門主管'), tr('業務團隊'), tr('營運 / 分析人員'), tr('全體同仁'), tr('客戶或合作夥伴')]
const purposes = props.scope === 'page'
  ? [tr('深入分析某個面向'), tr('比較與排名'), tr('找出問題原因'), tr('追蹤趨勢'), tr('列出明細與待辦')]
  : [tr('掌握整體營運狀況'), tr('追蹤目標達成'), tr('找出問題與原因'), tr('比較與排名'), tr('定期例行報告')]
function pick(field: 'audience' | 'purpose', value: string) {
  form[field] = form[field] === value ? '' : value
}

/** AI 自由編排時會遵守的原則（給使用者看） */
const autoRules = [tr('最上方標題列用一句話說出結論'), tr('3–4 個關鍵指標放第一列'), tr('主圖最大、拆解圖其次、明細放最後'), tr('每一列排滿、同列等高，自動對齊'), tr('依資料選對圖表，排名一律由大到小')]

function next() {
  if (!ready.value) return
  emit('next', {
    audience: form.audience?.trim() || null,
    purpose: form.purpose?.trim() || null,
    description: form.description?.trim() || null,
    layoutId: form.layoutId || null,
  }, [...images.value])
}
</script>

<template>
  <Modal :title="scope === 'report' ? tr('建立報表：先說說這份報表') : tr('新頁面「{0}」要呈現什麼？', pageName ?? '')" width="1100px" @close="emit('close')">
    <div class="brief" @paste="onPaste">
      <div class="form">
        <p class="muted small lead">
          {{ tr('回答幾個問題，AI 會先把需求整理成具體的製作指示，再依你選的版面直接產生{0}（整理好的指示可以在 Copilot 裡展開查看）。', scope === 'report' ? tr('報表') : tr('這一頁')) }}
        </p>

        <label class="field">
          <span>{{ tr('報告對象') }}</span>
          <input v-model="form.audience" maxlength="200" :placeholder="tr('誰會看這份報表？例如：業務部主管')" />
        </label>
        <div class="chips">
          <button v-for="a in audiences" :key="a" type="button" :class="{ on: form.audience === a }" @click="pick('audience', a)">{{ a }}</button>
        </div>

        <label class="field">
          <span>{{ scope === 'report' ? tr('報告目的') : tr('這一頁的目的') }}</span>
          <input v-model="form.purpose" maxlength="300" :placeholder="tr('看完要能做什麼決定？例如：找出業績落後的區域並調整資源')" />
        </label>
        <div class="chips">
          <button v-for="p in purposes" :key="p" type="button" :class="{ on: form.purpose === p }" @click="pick('purpose', p)">{{ p }}</button>
        </div>

        <label class="field">
          <span>{{ scope === 'report' ? tr('報告說明') : tr('這一頁的說明') }} <em class="muted">{{ tr('（重點、範圍、想特別看的東西）') }}</em></span>
          <textarea v-model="form.description" rows="3" maxlength="2000"
                    :placeholder="scope === 'report' ? tr('例如：以月為單位看今年各區域營收與毛利，特別注意毛利率低於 20% 的產品；需要能篩選日期區間') : tr('例如：拆解各通路的營收、訂單數與客單價，列出成長最快的前 10 個產品')" />
        </label>

        <div class="style-head">
          <b>{{ tr('版面風格') }}</b> <span class="muted small">{{ tr('（選填）挑一種預先排好的版面，AI 會把資料填進每個位置') }}</span>
        </div>
        <div class="gallery">
          <button type="button" class="card auto" :class="{ on: !form.layoutId }" @click="form.layoutId = null">
            <div class="auto-art">
              <!-- 線框版面 + 星芒：代表「AI 依資料自己排版」 -->
              <svg viewBox="0 0 120 84" class="wire" aria-hidden="true">
                <rect x="6" y="6" width="108" height="10" rx="2" />
                <rect x="6" y="20" width="25" height="14" rx="2" /><rect x="33.7" y="20" width="25" height="14" rx="2" />
                <rect x="61.3" y="20" width="25" height="14" rx="2" /><rect x="89" y="20" width="25" height="14" rx="2" />
                <rect x="6" y="38" width="70" height="40" rx="2" /><rect x="80" y="38" width="34" height="40" rx="2" />
                <path class="spark" d="M60 44l3.2 9.8 9.8 3.2-9.8 3.2L60 70l-3.2-9.8-9.8-3.2 9.8-3.2z" />
                <path class="spark sm" d="M97 46l1.6 4.4 4.4 1.6-4.4 1.6L97 58l-1.6-4.4-4.4-1.6 4.4-1.6z" />
              </svg>
            </div>
            <b>{{ tr('AI 自動編排') }}</b>
          </button>
          <button v-for="l in layouts ?? []" :key="l.id" type="button" class="card" :class="{ on: form.layoutId === l.id }" :title="l.bestFor" @click="form.layoutId = l.id">
            <LayoutThumb :slots="l.slots" :theme="l.theme" :height="84" :gap="2" />
            <b>{{ l.name }}</b>
          </button>
          <div v-if="!layouts" class="muted small"><span class="spinner sm" /> {{ tr('讀取版面…') }}</div>
        </div>

        <div class="style-head">
          <b>{{ tr('參考圖片') }}</b> <span class="muted small">{{ tr('（選填）附上喜歡的報表截圖，AI 會學它的{0}，數字一律用你的資料', form.layoutId ? tr('配色與元件樣式（版面照下面選的版面風格）') : tr('版面、配色與元件樣式')) }}</span>
        </div>
        <div class="refs" :class="{ dragging }" @dragover.prevent="dragging = true" @dragleave="dragging = false" @drop.prevent="onDrop">
          <span v-for="(src, i) in images" :key="i" class="ref">
            <img :src="src" :alt="tr('參考圖片 {0}', i + 1)" />
            <button type="button" :title="tr('移除')" @click="images.splice(i, 1)">×</button>
          </span>
          <button v-if="images.length < MAX_IMAGES" type="button" class="ref add" @click="fileInput?.click()">
            <Icon name="image" :size="16" />
            <span>{{ images.length ? tr('再加一張') : tr('選擇圖片') }}</span>
            <small>{{ tr('也可貼上或拖曳') }}</small>
          </button>
          <input ref="fileInput" type="file" accept="image/png,image/jpeg,image/webp,image/gif" multiple hidden @change="onPick" />
        </div>
        <div v-if="imageError" class="err small">{{ imageError }}</div>
      </div>

      <aside class="preview">
        <template v-if="selected">
          <LayoutThumb :slots="selected.slots" :theme="selected.theme" :row-height="15" :gap="5" show-purpose />
          <h3>{{ selected.name }}</h3>
          <div class="best"><Icon name="target" :size="12" /> {{ tr('適合：{0}', selected.bestFor) }}</div>
          <p>{{ selected.description }}</p>
          <p class="muted small">{{ tr('滑鼠移到縮圖上的位置，可以看到每一格要放什麼。產生後每個視覺效果都可以再編輯、移動或刪除。') }}</p>
        </template>
        <template v-else-if="images.length">
          <div class="ref-preview">
            <img :src="images[0]" :alt="tr('參考圖片')" />
            <div v-if="images.length > 1" class="more">
              <img v-for="(src, i) in images.slice(1)" :key="i" :src="src" :alt="tr('參考圖片')" />
            </div>
          </div>
          <h3>{{ tr('依參考圖片編排') }}</h3>
          <p>{{ tr('AI 會照圖片的版面排列、配色與元件樣式（KPI 卡、排行條、儀表、甜甜圈等）設計，並套用到你的資料上。') }}</p>
          <p class="muted small">{{ tr('想固定版面的話，可以在左邊另外挑一種版面風格；這時圖片只參考配色與樣式。') }}</p>
        </template>
        <template v-else>
          <div class="auto-preview">
            <div class="auto-art big"><svg viewBox="0 0 120 84" class="wire" aria-hidden="true">
                <rect x="6" y="6" width="108" height="10" rx="2" />
                <rect x="6" y="20" width="25" height="14" rx="2" /><rect x="33.7" y="20" width="25" height="14" rx="2" />
                <rect x="61.3" y="20" width="25" height="14" rx="2" /><rect x="89" y="20" width="25" height="14" rx="2" />
                <rect x="6" y="38" width="70" height="40" rx="2" /><rect x="80" y="38" width="34" height="40" rx="2" />
                <path class="spark" d="M60 44l3.2 9.8 9.8 3.2-9.8 3.2L60 70l-3.2-9.8-9.8-3.2 9.8-3.2z" />
                <path class="spark sm" d="M97 46l1.6 4.4 4.4 1.6-4.4 1.6L97 58l-1.6-4.4-4.4-1.6 4.4-1.6z" />
              </svg></div>
            <h3>{{ tr('AI 自動編排') }}</h3>
            <p>{{ tr('依你的需求與資料自由設計版面，並遵守報表設計規範：') }}</p>
            <ul>
              <li v-for="r in autoRules" :key="r"><Icon name="check" :size="12" /> {{ r }}</li>
            </ul>
            <p class="muted small">{{ tr('管理員可以在「設定 → AI 模型 → 報表設計規範」改成公司自己的規範。') }}</p>
          </div>
        </template>
      </aside>
    </div>
    <template #footer>
      <button class="btn skip" @click="emit('skip')">{{ scope === 'page' ? tr('先保留空白頁面') : hasData ? tr('略過，自己動手建立') : tr('跳過，直接選資料手動建立') }}</button>
      <span class="hint muted small">{{ !aiReady ? tr('AI 模型尚未設定，請先跳過並手動建立') : ready ? (images.length ? tr('需要能看圖的 AI 模型') : '') : tr('至少填寫對象、目的、說明其中一項，或附上參考圖片') }}</span>
      <button class="btn primary" :disabled="!ready || !aiReady" @click="next">
        <template v-if="hasData"><Icon name="sparkle" :size="12" /> {{ tr('產生{0}', scope === 'report' ? tr('報表') : tr('這一頁')) }}</template>
        <template v-else>{{ tr('下一步：選擇資料') }} <Icon name="right" :size="12" /></template>
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.brief { display: grid; grid-template-columns: minmax(0, 1fr) 380px; gap: 20px; min-height: 0; }
.form { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
.lead { margin: 0 0 6px; line-height: 1.6; }
.field { display: flex; flex-direction: column; gap: 4px; margin-top: 6px; }
.field > span { font-size: 13px; font-weight: 600; }
.field em { font-style: normal; font-weight: 400; font-size: 12px; }
.field input, .field textarea { font: inherit; font-size: 13px; padding: 7px 9px; }
.field textarea { resize: vertical; }
.chips { display: flex; flex-wrap: wrap; gap: 4px; }
.chips button { font: inherit; font-size: 12px; border: 1px solid var(--line); background: #fff; padding: 2px 10px; border-radius: 12px; cursor: pointer; color: var(--fg-2); }
.chips button:hover { border-color: #8A8886; }
.chips button.on { border-color: var(--accent); background: #EFF6FC; color: #005A9E; }
.style-head { margin-top: 12px; font-size: 13px; }
.gallery { display: grid; grid-template-columns: repeat(auto-fill, minmax(118px, 1fr)); gap: 8px; }
.card { border: 1px solid var(--line); background: #fff; border-radius: 6px; padding: 6px; cursor: pointer; display: flex; flex-direction: column; gap: 5px; text-align: left; font: inherit; font-size: 12px; }
.card:hover { border-color: #8A8886; }
.card.on { border-color: var(--accent); box-shadow: 0 0 0 2px #C7E0F4; }
.card b { font-weight: 600; padding: 0 2px; }
.auto-art { height: 84px; border-radius: 4px; background: #F7F7FB; display: flex; align-items: center; justify-content: center; }
.wire { width: 100%; height: 100%; }
.wire rect { fill: #fff; stroke: #C9C6D9; stroke-width: 1; stroke-dasharray: 3 2; }
.wire .spark { fill: #7C5CD6; }
.wire .spark.sm { fill: #B5A3EC; }
.preview { border-left: 1px solid var(--line); padding-left: 20px; display: flex; flex-direction: column; gap: 8px; min-width: 0; }
.preview h3 { margin: 6px 0 0; font-size: 16px; }
.preview p { margin: 0; font-size: 13px; line-height: 1.6; }
.best { font-size: 12px; color: #005A9E; display: flex; gap: 4px; align-items: center; }
.auto-preview { display: flex; flex-direction: column; gap: 8px; color: var(--fg-1); }
.auto-art.big { height: 200px; padding: 10px; }
.auto-preview ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 6px; font-size: 13px; }
.auto-preview li { display: flex; gap: 6px; align-items: center; }
.auto-preview li :deep(svg) { color: #107C10; flex: none; }
.skip { margin-right: auto; }
.hint { align-self: center; }
.refs { display: flex; flex-wrap: wrap; gap: 8px; padding: 8px; border: 1px dashed var(--line); border-radius: 10px; margin-bottom: 4px; transition: background .15s, border-color .15s; }
.refs.dragging { background: #F4F3FF; border-color: #7A5AF8; }
.ref { position: relative; width: 112px; height: 68px; border-radius: 8px; overflow: hidden; border: 1px solid var(--line); background: #fff; flex: none; }
.ref img { width: 100%; height: 100%; object-fit: cover; display: block; }
.ref button { position: absolute; top: 4px; right: 4px; width: 20px; height: 20px; border-radius: 50%; border: 0; background: rgba(16, 24, 40, .7); color: #fff; font-size: 13px; line-height: 20px; padding: 0; cursor: pointer; }
.ref.add { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px; cursor: pointer; color: var(--fg-2); font-size: 12px; border-style: dashed; }
.ref.add:hover { border-color: #7A5AF8; color: #5925DC; }
.ref.add small { font-size: 10.5px; color: var(--fg-3, #98A2B3); }
.err { color: #B42318; margin-bottom: 4px; }
.ref-preview img { width: 100%; border-radius: 10px; border: 1px solid var(--line); display: block; max-height: 260px; object-fit: contain; background: #F9FAFB; }
.ref-preview .more { display: flex; gap: 6px; margin-top: 6px; }
.ref-preview .more img { width: calc((100% - 12px) / 3); height: 56px; object-fit: cover; }
@media (max-width: 900px) { .brief { grid-template-columns: 1fr; } .preview { border-left: 0; padding-left: 0; } }
</style>
