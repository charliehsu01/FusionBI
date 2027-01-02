<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { OpenDataResult, OpenDataSourceInfo } from '@/api/types'

/**
 * 從政府資料開放平臺與國際組織（IMF、世界銀行、歐洲央行）下載內建清單裡的資料，存成公開資料集（要在可以上網的環境操作）。
 * 下載過的再按一次就是更新；離線的正式機用「匯入離線包」。
 */
const emit = defineEmits<{ close: []; done: [] }>()

const sources = ref<OpenDataSourceInfo[]>([])
const picked = ref<string[]>([])
const loading = ref(true)
const busy = ref(false)
const error = ref<string>()
const results = ref<OpenDataResult[]>()

onMounted(async () => {
  try {
    sources.value = await api.openDataSources()
    picked.value = sources.value.map(s => s.key)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
})

const groups = computed(() => {
  const map = new Map<string, OpenDataSourceInfo[]>()
  for (const s of sources.value) map.set(s.category, [...(map.get(s.category) ?? []), s])
  return [...map.entries()]
})
const allPicked = computed(() => sources.value.length > 0 && picked.value.length === sources.value.length)
const toggleAll = () => { picked.value = allPicked.value ? [] : sources.value.map(s => s.key) }
const when = (s?: string | null) => (s ? new Date(s).toLocaleString(dateLocale, { dateStyle: 'short', timeStyle: 'short' }) : '')
const resultOf = (key: string) => results.value?.find(r => r.key === key)
const okCount = computed(() => results.value?.filter(r => r.ok).length ?? 0)

// ── 下載失敗時的備援：用瀏覽器下載檔案再上傳 ──
const manualKey = ref<string>()
const manualLinks = ref<{ label: string; url: string }[]>([])
const manualFiles = ref<File[]>([])
const manualBusy = ref(false)
const manualError = ref<string>()
async function openManual(key: string) {
  if (manualKey.value === key) { manualKey.value = undefined; return }
  manualKey.value = key
  manualLinks.value = []
  manualFiles.value = []
  manualError.value = undefined
  try { manualLinks.value = await api.openDataLinks(key) } catch (e) { manualError.value = errorMessage(e) }
}
async function uploadManual(key: string) {
  manualBusy.value = true
  manualError.value = undefined
  try {
    const r = await api.openDataUploadFiles(key, manualFiles.value)
    results.value = [...(results.value ?? []).filter(x => x.key !== key), r]
    manualKey.value = undefined
    sources.value = await api.openDataSources()
    emit('done')
  } catch (e) {
    manualError.value = errorMessage(e)
  } finally {
    manualBusy.value = false
  }
}

async function download() {
  busy.value = true
  error.value = undefined
  try {
    results.value = await api.openDataDownload(picked.value)
    sources.value = await api.openDataSources()
    if (okCount.value > 0) emit('done')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Modal :title="tr('下載公開資料')" width="860px" @close="emit('close')">
    <p class="intro muted">{{ tr('從臺灣政府資料開放平臺、IMF、世界銀行與歐洲央行下載常用的統計資料，存成公開資料集，所有人都能拿來做報表。這台伺服器要能上網；離線的正式機請在這裡下載後按「匯出離線包」，再到正式機「匯入離線包」。已經下載過的，再下載一次就是更新。') }}</p>

    <div v-if="loading" class="muted"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
    <template v-else>
      <label class="all"><input type="checkbox" :checked="allPicked" @change="toggleAll" /> {{ tr('全選（{0} / {1}）', picked.length, sources.length) }}</label>
      <section v-for="[cat, list] in groups" :key="cat">
        <h4>{{ cat }}</h4>
        <template v-for="s in list" :key="s.key">
        <label class="src" :class="{ off: !picked.includes(s.key) }">
          <input v-model="picked" type="checkbox" :value="s.key" :disabled="busy" />
          <div class="info">
            <div class="name"><b>{{ s.name }}</b> <span class="muted small">{{ s.provider }}</span>
              <a class="small" :href="s.pageUrl" target="_blank" rel="noopener" @click.stop>{{ tr('來源頁面') }}</a></div>
            <div class="muted small">{{ s.description }}</div>
            <div class="lic small">{{ tr('授權：{0}', s.license) }}</div>
            <div v-if="resultOf(s.key)" class="small" :class="resultOf(s.key)!.ok ? 'ok' : 'bad'">
              <template v-if="resultOf(s.key)!.ok"><Icon name="check" :size="11" /> {{ resultOf(s.key)!.created ? tr('已建立，{0} 列', resultOf(s.key)!.rowCount.toLocaleString()) : tr('已更新，{0} 列', resultOf(s.key)!.rowCount.toLocaleString()) }}</template>
              <template v-else>{{ resultOf(s.key)!.error }}</template>
            </div>
            <div v-else-if="s.downloadedAt" class="muted small">{{ tr('已下載：{0} 列 · 來源資料更新於 {1} · 下載於 {2}', (s.rowCount ?? 0).toLocaleString(), s.modifiedDate ?? '—', when(s.downloadedAt)) }}</div>
            <div class="manual-row">
              <button type="button" class="link" :class="{ strong: resultOf(s.key) && !resultOf(s.key)!.ok }" @click.stop="openManual(s.key)">
                <Icon :name="manualKey === s.key ? 'chevronDown' : 'chevronRight'" :size="11" /> {{ tr('改用瀏覽器下載的檔案') }}
              </button>
            </div>
          </div>
        </label>
        <div v-if="manualKey === s.key" class="manual">
          <p class="small">{{ tr('有些網站會擋伺服器程式的連線，但用瀏覽器可以下載。請點下面的連結，在瀏覽器存成檔案（打開後按「另存新檔」），再把檔案都選進來上傳。') }}</p>
          <ol class="small">
            <li v-for="l in manualLinks" :key="l.url"><a :href="l.url" target="_blank" rel="noopener">{{ l.label }}</a></li>
          </ol>
          <div class="manual-pick">
            <label class="btn sm"><Icon name="folder" :size="11" /> {{ tr('選擇檔案') }}
              <input type="file" multiple hidden @change="manualFiles = [...(($event.target as HTMLInputElement).files ?? [])]" /></label>
            <span class="muted small">{{ manualFiles.length ? manualFiles.map(f => f.name).join('、') : tr('還沒有選擇檔案') }}</span>
            <button type="button" class="btn sm primary" :disabled="manualBusy || !manualFiles.length" @click="uploadManual(s.key)">
              <span v-if="manualBusy" class="spinner sm" /><Icon v-else name="upload" :size="11" /> {{ tr('上傳') }}
            </button>
          </div>
          <div v-if="manualError" class="bad small">{{ manualError }}</div>
        </div>
        </template>
      </section>
    </template>
    <div v-if="error" class="bad-box">{{ error }}</div>
    <p v-if="results" class="summary">{{ tr('完成：{0} 份成功，{1} 份失敗。', okCount, results.length - okCount) }}</p>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ results ? tr('關閉') : tr('取消') }}</button>
      <button class="btn primary" :disabled="busy || !picked.length" @click="download">
        <span v-if="busy" class="spinner sm" /><Icon v-else name="download" :size="12" /> {{ busy ? tr('下載中…') : tr('下載 {0} 份', picked.length) }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.intro { margin: 0 0 12px; line-height: 1.65; font-size: 13px; }
.all { display: flex; gap: 6px; align-items: center; font-size: 12.5px; margin-bottom: 6px; cursor: pointer; }
section { margin-top: 10px; }
h4 { margin: 0 0 4px; font-size: 12.5px; color: var(--fg-2); font-weight: 600; }
.src { display: flex; gap: 10px; align-items: flex-start; padding: 8px 10px; border: 1px solid var(--line); border-radius: 6px; margin-bottom: 6px; cursor: pointer; background: #fff; }
.src input { margin-top: 3px; }
.src.off { background: #FAF9F8; }
.info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; line-height: 1.55; }
.name { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; }
.lic { color: #8A8886; }
.manual-row { margin-top: 2px; }
.link { background: none; border: 0; padding: 0; color: var(--fg-2); font-size: 12px; display: inline-flex; gap: 3px; align-items: center; cursor: pointer; }
.link.strong { color: #0F6CBD; font-weight: 600; }
.manual { margin: -2px 0 8px 28px; padding: 8px 10px; border: 1px dashed var(--line); border-radius: 6px; background: #FAF9F8; cursor: default; }
.manual p { margin: 0 0 4px; line-height: 1.6; }
.manual ol { margin: 0 0 8px; padding-left: 20px; line-height: 1.8; }
.manual-pick { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
.manual-pick label.btn { cursor: pointer; }
.ok { color: #107C10; }
.bad { color: #B42318; }
.summary { margin: 10px 0 0; font-size: 13px; font-weight: 600; }
.bad-box { background: #FEF3F2; color: #B42318; border-radius: 6px; padding: 8px 10px; font-size: 12.5px; margin-top: 10px; }
</style>
