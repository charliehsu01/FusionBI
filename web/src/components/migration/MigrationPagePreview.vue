<script setup lang="ts">
import { tr } from '@/i18n'
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { api, errorMessage } from '@/api/client'
import ReportCanvas from '@/components/report/ReportCanvas.vue'
import { useReportStore } from '@/stores/report'

/**
 * 並排比對用：在轉移精靈裡以唯讀方式顯示產生的報表的某一頁。
 * 版面照一般報表的寬度（1200px）排，再依可用寬度縮小，看起來才會和真的報表一樣。
 */
const props = defineProps<{ reportId: string; pageId: string; reloadKey: number }>()
const report = useReportStore()
const error = ref<string>()
const loading = ref(false)
const box = ref<HTMLElement>()
const scale = ref(0.5)
const WIDTH = 1200

async function load() {
  loading.value = true
  error.value = undefined
  try {
    report.embed = false
    report.mode = 'read'
    report.load(await api.report(props.reportId), false, false, props.pageId)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

let ro: ResizeObserver | undefined
onMounted(() => {
  void load()
  ro = new ResizeObserver(() => { if (box.value) scale.value = Math.min(1, box.value.clientWidth / WIDTH) })
  if (box.value) ro.observe(box.value)
})
onBeforeUnmount(() => ro?.disconnect())
watch(() => [props.reportId, props.pageId, props.reloadKey], load)
</script>

<template>
  <div ref="box" class="preview">
    <div v-if="error" class="err small">{{ error }}</div>
    <div v-else-if="loading && !report.spec" class="muted small pad"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
    <div v-else class="frame" :style="{ width: WIDTH + 'px', transform: `scale(${scale})` }">
      <ReportCanvas v-if="report.spec" />
    </div>
  </div>
</template>

<style scoped>
.preview { border: 1px solid var(--line); border-radius: 4px; background: var(--canvas, #F3F2F1); height: 620px; overflow: hidden auto; position: relative; }
.frame { transform-origin: top left; pointer-events: none; }
.err { color: #A4262C; padding: 12px; }
.pad { padding: 12px; }
</style>
