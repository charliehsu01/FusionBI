<script setup lang="ts">
import { computed, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { absoluteUrl, withBase } from '@/utils/base'
import { useAppStore } from '@/stores/app'

const props = defineProps<{ id: string; canPublish: boolean }>()
const emit = defineEmits<{ close: [] }>()
const app = useAppStore()
const busy = ref(false)
const published = ref<string>()
const minutes = ref(5)

const liveUrl = computed(() => absoluteUrl(`view/${props.id}?refresh=${minutes.value * 60}`))
const snapUrl = computed(() => absoluteUrl(`view/${props.id}?mode=snapshot`))

async function publish() {
  busy.value = true
  try {
    const r = await api.publish(props.id)
    published.value = new Date(r.publishedAt).toLocaleString('zh-TW')
    app.notify('success', '已發佈快照')
  } catch (e) {
    app.notify('error', '發佈失敗：' + errorMessage(e), 8000)
  } finally {
    busy.value = false
  }
}

async function copy(text: string) {
  await navigator.clipboard.writeText(text)
  app.notify('success', '已複製連結')
}
</script>

<template>
  <Modal title="發佈與常駐顯示" width="680px" @close="emit('close')">
    <div v-if="!canPublish" class="warn"><Icon name="warning" /> 請先儲存報表，再進行發佈。</div>
    <template v-else>
      <p class="muted">報表規格已存成 JSON（<code>data/reports/{{ id }}.json</code>），每次開啟都依規格固定產生。以下是常駐顯示的三種方式：</p>

      <section class="opt">
        <h3><span class="badge live">即時</span> 常駐儀表板（自動更新）</h3>
        <p class="muted small">全螢幕唯讀畫面，定時重新向 MCP 資料來源取資料。適合電視牆、值班螢幕。</p>
        <div class="row">
          <label class="small">每 <input v-model.number="minutes" type="number" min="1" class="num" /> 分鐘更新</label>
        </div>
        <div class="url"><code>{{ liveUrl }}</code>
          <button class="btn sm" @click="copy(liveUrl)"><Icon name="copy" :size="12" /> 複製</button>
          <a class="btn sm" :href="liveUrl" target="_blank"><Icon name="right" :size="12" /> 開啟</a>
        </div>
      </section>

      <section class="opt">
        <h3><span class="badge snap">快照</span> 固定結果（JSON）</h3>
        <p class="muted small">把目前所有頁面的查詢結果存成 <code>data/snapshots/{{ id }}.json</code>。常駐畫面顯示這份固定結果，不再查詢資料來源。</p>
        <div class="row">
          <button class="btn primary sm" :disabled="busy" @click="publish"><span v-if="busy" class="spinner sm light" /> 發佈快照</button>
          <span v-if="published" class="small ok">✓ 已於 {{ published }} 發佈</span>
        </div>
        <div class="url"><code>{{ snapUrl }}</code>
          <button class="btn sm" @click="copy(snapUrl)"><Icon name="copy" :size="12" /> 複製</button>
          <a class="btn sm" :href="snapUrl" target="_blank"><Icon name="right" :size="12" /> 開啟</a>
          <a class="btn sm" :href="withBase(`api/reports/${id}/snapshot`)" target="_blank">JSON</a>
        </div>
      </section>

      <section class="opt">
        <h3><Icon name="download" /> 獨立 HTML 檔</h3>
        <p class="muted small">單一 HTML 檔，資料以 JSON 內嵌，不需要後端即可開啟（圖表需能連到 CDN）。可放到內部網站或寄給同事。</p>
        <div class="row">
          <a class="btn sm" :href="api.exportHtmlUrl(id)" download><Icon name="download" :size="12" /> 下載（使用最新快照）</a>
          <a class="btn sm" :href="api.exportHtmlUrl(id, true)" download><Icon name="refresh" :size="12" /> 重新查詢後下載</a>
        </div>
      </section>
    </template>
  </Modal>
</template>

<style scoped>
.warn { background: #FFF4CE; padding: 12px; display: flex; gap: 8px; }
.opt { border: 1px solid var(--line); padding: 12px 14px; margin-bottom: 10px; }
.opt h3 { margin: 0 0 4px; font-size: 14px; display: flex; align-items: center; gap: 8px; }
.opt p { margin: 0 0 8px; line-height: 1.6; }
.row { display: flex; gap: 8px; align-items: center; margin-bottom: 8px; }
.num { width: 60px; }
.url { display: flex; gap: 6px; align-items: center; }
.url code { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; padding: 4px 8px; }
.btn { text-decoration: none; }
.badge { font-size: 10px; padding: 1px 6px; border-radius: 8px; font-weight: 600; }
.badge.live { background: #107C10; color: #fff; }
.badge.snap { background: #F2C811; color: #252423; }
.ok { color: #107C10; }
</style>
