<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ReportCanvas from '@/components/report/ReportCanvas.vue'
import { useReportStore } from '@/stores/report'
import { api, errorMessage } from '@/api/client'

/**
 * 常駐顯示（Kiosk）：全螢幕、唯讀、定時自動更新。
 *   /view/{id}?refresh=300      即時模式：每 300 秒重新向 MCP 取資料
 *   /view/{id}?mode=snapshot     快照模式：顯示最後一次「發佈」保存的 JSON 結果
 */
const report = useReportStore()
const route = useRoute()
const router = useRouter()
const id = computed(() => route.params.id as string)
const snapshotMode = computed(() => route.query.mode === 'snapshot')
const interval = computed(() => Math.max(0, Number(route.query.refresh ?? 300)))
const error = ref<string>()
const countdown = ref(0)
let timer: number | undefined

async function load() {
  error.value = undefined
  try {
    if (snapshotMode.value) {
      report.loadSnapshot(await api.snapshot(id.value))
    } else {
      await report.open(id.value)
      report.mode = 'read'
    }
  } catch (e) {
    error.value = snapshotMode.value ? '找不到快照，請先在報表的「發佈」中發佈一次。' : errorMessage(e)
  }
}

onMounted(async () => {
  await load()
  countdown.value = interval.value
  if (!snapshotMode.value && interval.value > 0) {
    timer = window.setInterval(() => {
      countdown.value--
      if (countdown.value <= 0) {
        countdown.value = interval.value
        void report.run(true)
      }
    }, 1000)
  }
})

onBeforeUnmount(() => {
  window.clearInterval(timer)
  report.snapshot = undefined
})

function fullscreen() {
  if (document.fullscreenElement) void document.exitFullscreen()
  else void document.documentElement.requestFullscreen()
}

const updated = computed(() => {
  const t = snapshotMode.value ? report.snapshot?.publishedAt : report.result?.ranAt
  return t ? new Date(t).toLocaleString('zh-TW') : ''
})
</script>

<template>
  <div class="viewer">
    <header>
      <svg width="18" height="18" viewBox="0 0 16 16"><rect x="1" y="8" width="3.5" height="7" rx=".6" fill="#F2C811" /><rect x="6.2" y="4" width="3.5" height="11" rx=".6" fill="#F2C811" opacity=".85" /><rect x="11.4" y="1" width="3.5" height="14" rx=".6" fill="#F2C811" opacity=".7" /></svg>
      <h1>{{ report.spec?.title }}</h1>
      <nav v-if="(report.spec?.pages.length ?? 0) > 1">
        <button v-for="p in report.spec!.pages" :key="p.id" :class="{ on: report.page?.id === p.id }" @click="report.pageId = p.id">{{ p.name }}</button>
      </nav>
      <div class="spacer" />
      <span class="meta">
        <span class="badge" :class="snapshotMode ? 'snap' : 'live'">{{ snapshotMode ? '快照' : '即時' }}</span>
        {{ snapshotMode ? '發佈於' : '更新於' }} {{ updated }}
        <template v-if="!snapshotMode && interval > 0"> · {{ countdown }} 秒後更新</template>
        <span v-if="report.running" class="spinner sm light" />
      </span>
      <button class="hb" title="立即更新" :disabled="snapshotMode" @click="report.run(true)"><Icon name="refresh" /></button>
      <button class="hb" title="全螢幕" @click="fullscreen"><Icon name="focus" /></button>
      <button class="hb" title="編輯報表" @click="router.push({ name: 'report', params: { id } })"><Icon name="edit" /></button>
    </header>
    <div v-if="error" class="error"><Icon name="warning" /> {{ error }}</div>
    <ReportCanvas v-else-if="report.spec" />
  </div>
</template>

<style scoped>
.viewer { height: 100vh; display: flex; flex-direction: column; }
header { height: 44px; background: #252423; color: #fff; display: flex; align-items: center; gap: 14px; padding: 0 16px; flex-shrink: 0; }
h1 { margin: 0; font-size: 15px; font-weight: 600; white-space: nowrap; }
nav { display: flex; gap: 2px; }
nav button { border: none; background: none; color: #C8C6C4; padding: 6px 12px; font-size: 13px; cursor: pointer; border-bottom: 2px solid transparent; }
nav button.on { color: #fff; border-bottom-color: #F2C811; }
.spacer { flex: 1; }
.meta { font-size: 12px; color: #C8C6C4; display: flex; align-items: center; gap: 6px; white-space: nowrap; }
.badge { font-size: 10px; padding: 1px 6px; border-radius: 8px; font-weight: 600; }
.badge.live { background: #107C10; color: #fff; }
.badge.snap { background: #F2C811; color: #252423; }
.hb { border: none; background: none; color: #fff; padding: 6px; cursor: pointer; border-radius: 4px; display: flex; }
.hb:hover:not(:disabled) { background: #3B3A39; }
.hb:disabled { opacity: 0.4; }
.error { padding: 32px; color: var(--danger); display: flex; gap: 8px; }
</style>
