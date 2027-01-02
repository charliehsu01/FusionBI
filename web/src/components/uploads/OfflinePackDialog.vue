<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { OpenDataResult, UploadedDataset } from '@/api/types'

/**
 * 離線包：
 * - export：把選好的公開資料集打包成 zip（名稱、說明、欄位、政府資料的來源都會帶著）。
 * - import：在正式機上傳 zip，建立或更新公開資料集。
 */
const props = defineProps<{ mode: 'export' | 'import'; datasets: UploadedDataset[] }>()
const emit = defineEmits<{ close: []; done: [] }>()

const exportable = computed(() => props.datasets.filter(d => d.visibility === 'everyone' && !d.database))
const picked = ref<string[]>(exportable.value.map(d => d.id))
const busy = ref(false)
const error = ref<string>()
const results = ref<OpenDataResult[]>()
const file = ref<File>()
const fileInput = ref<HTMLInputElement>()
const okCount = computed(() => results.value?.filter(r => r.ok).length ?? 0)
const mb = (b: number) => (b < 1024 * 1024 ? Math.max(1, Math.round(b / 1024)) + ' KB' : (b / 1024 / 1024).toFixed(1) + ' MB')

async function doExport() {
  busy.value = true
  error.value = undefined
  try {
    const { blob, fileName } = await api.offlinePackExport(picked.value)
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = fileName
    a.click()
    setTimeout(() => URL.revokeObjectURL(url), 10_000)
    emit('close')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

async function doImport() {
  if (!file.value) return
  busy.value = true
  error.value = undefined
  try {
    results.value = await api.offlinePackImport(file.value)
    if (okCount.value > 0) emit('done')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Modal :title="mode === 'export' ? tr('匯出離線包') : tr('匯入離線包')" width="680px" @close="emit('close')">
    <template v-if="mode === 'export'">
      <p class="intro muted">{{ tr('把公開資料集打包成一個 zip 檔，帶到不能上網的正式機，用「匯入離線包」匯入。名稱、說明、欄位型別與公開資料的來源、授權都會一起帶過去。') }}</p>
      <p v-if="!exportable.length" class="muted">{{ tr('還沒有可以匯出的公開資料集。') }}</p>
      <label v-for="d in exportable" :key="d.id" class="item">
        <input v-model="picked" type="checkbox" :value="d.id" />
        <span class="nm"><b>{{ d.name }}</b> <code>{{ d.tableName }}</code></span>
        <span class="muted small">{{ tr('{0} 列', d.rowCount.toLocaleString()) }}<template v-if="d.openData"> · {{ d.openData.provider }}</template></span>
      </label>
    </template>
    <template v-else>
      <p class="intro muted">{{ tr('選擇在可以上網的環境用「匯出離線包」產生的 zip 檔。同一份資料已經存在時會直接更新（保留這台伺服器上改過的名稱與說明），沒有的會建立成新的公開資料集。') }}</p>
      <div class="pick">
        <input ref="fileInput" type="file" accept=".zip" hidden @change="file = ($event.target as HTMLInputElement).files?.[0]; results = undefined" />
        <button class="btn" :disabled="busy" @click="fileInput?.click()"><Icon name="folder" :size="12" /> {{ tr('選擇檔案') }}</button>
        <span v-if="file" class="small"><b>{{ file.name }}</b> <span class="muted">{{ mb(file.size) }}</span></span>
        <span v-else class="muted small">{{ tr('還沒有選擇檔案') }}</span>
      </div>
      <div v-if="results" class="results">
        <p class="summary">{{ tr('完成：{0} 份成功，{1} 份失敗。', okCount, results.length - okCount) }}</p>
        <div v-for="r in results" :key="r.key" class="res small" :class="r.ok ? 'ok' : 'bad'">
          <Icon :name="r.ok ? 'check' : 'close'" :size="11" /> <b>{{ r.name }}</b>
          {{ r.ok ? (r.created ? tr('已建立，{0} 列', r.rowCount.toLocaleString()) : tr('已更新，{0} 列', r.rowCount.toLocaleString())) : r.error }}
        </div>
      </div>
    </template>
    <div v-if="error" class="bad-box">{{ error }}</div>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ results ? tr('關閉') : tr('取消') }}</button>
      <button v-if="mode === 'export'" class="btn primary" :disabled="busy || !picked.length" @click="doExport">
        <span v-if="busy" class="spinner sm" /><Icon v-else name="download" :size="12" /> {{ tr('匯出 {0} 份', picked.length) }}
      </button>
      <button v-else-if="!results" class="btn primary" :disabled="busy || !file" @click="doImport">
        <span v-if="busy" class="spinner sm" /><Icon v-else name="upload" :size="12" /> {{ busy ? tr('匯入中…') : tr('匯入') }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.intro { margin: 0 0 12px; line-height: 1.65; font-size: 13px; }
.item { display: flex; gap: 10px; align-items: center; padding: 7px 10px; border: 1px solid var(--line); border-radius: 6px; margin-bottom: 6px; cursor: pointer; background: #fff; font-size: 13px; }
.item .nm { flex: 1; min-width: 0; }
.item code { font-size: 12px; color: var(--fg-2); background: #F3F2F1; padding: 0 6px; border-radius: 4px; }
.pick { display: flex; gap: 10px; align-items: center; }
.results { margin-top: 12px; display: flex; flex-direction: column; gap: 4px; }
.summary { margin: 0 0 4px; font-size: 13px; font-weight: 600; }
.res.ok { color: #107C10; }
.res.bad { color: #B42318; }
.bad-box { background: #FEF3F2; color: #B42318; border-radius: 6px; padding: 8px 10px; font-size: 12.5px; margin-top: 10px; }
</style>
