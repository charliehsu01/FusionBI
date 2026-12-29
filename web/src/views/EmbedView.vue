<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ReportCanvas from '@/components/report/ReportCanvas.vue'
import FilterBar from '@/components/report/FilterBar.vue'
import PublishedCopilot from '@/components/copilot/PublishedCopilot.vue'
import { useReportStore } from '@/stores/report'
import { api, ApiError, errorMessage } from '@/api/client'

/**
 * 嵌入畫面（給其他系統的 iframe）：
 *   /embed/{id}?token=…           其他系統的後端用 API 金鑰換來的短效 token（只能用一次）
 *   &refresh=300                   每 300 秒自動更新（0 = 不自動更新）
 *   &header=0                      不顯示上方的標題列（只剩報表）
 * token 換成嵌入連線後會從網址移除；之後重新整理也能繼續看（連線沒過期的話）。
 */
const report = useReportStore()
const route = useRoute()
const router = useRouter()
const id = computed(() => route.params.id as string)
const interval = computed(() => Math.max(0, Number(route.query.refresh ?? 300)))
const showHeader = computed(() => route.query.header !== '0')
/** &filters=0：不顯示篩選列（日期區間、參數、點圖表產生的篩選） */
const showFilters = computed(() => route.query.filters !== '0')
/** &copilot=0：不顯示 Copilot（預設會顯示，只能詢問這份報表的資料） */
const showCopilot = computed(() => route.query.copilot !== '0')
const error = ref<string>()
const loading = ref(true)
let timer: number | undefined

/** 連線失效（閒置太久、超過最長時間、系統被停用）：顯示說明，不再自動更新 */
function expired(e: unknown) {
  error.value = e instanceof ApiError && e.status === 401 ? errorMessage(e) : tr('無法顯示報表：{0}', errorMessage(e))
  window.clearInterval(timer)
}

onMounted(async () => {
  report.embed = true
  report.mode = 'read'
  try {
    const token = typeof route.query.token === 'string' ? route.query.token : ''
    if (token) {
      await api.embedSession(id.value, token)
      // token 用過就作廢：從網址拿掉（不會留在瀏覽紀錄）
      const { token: _used, ...rest } = route.query
      await router.replace({ query: rest })
    }
    await report.open(id.value)
    report.mode = 'read'
  } catch (e) {
    expired(e)
  } finally {
    loading.value = false
  }
  if (!error.value && interval.value > 0)
    timer = window.setInterval(() => { if (!report.running) void report.run(true) }, interval.value * 1000)
})

// 執行時發現連線失效（例如閒置太久）：改成顯示說明
watch(() => report.embedDenied, e => {
  if (e) {
    error.value = e
    window.clearInterval(timer)
  }
})

onBeforeUnmount(() => {
  window.clearInterval(timer)
  report.embed = false
})

const updated = computed(() => (report.result?.ranAt ? new Date(report.result.ranAt).toLocaleTimeString(dateLocale, { hour: '2-digit', minute: '2-digit' }) : ''))
</script>

<template>
  <div class="embed">
    <header v-if="showHeader && report.spec && !error">
      <h1>{{ report.spec.title }}</h1>
      <nav v-if="report.spec.pages.length > 1">
        <button v-for="p in report.spec.pages" :key="p.id" :class="{ on: report.page?.id === p.id }" @click="report.pageId = p.id">{{ p.name }}</button>
      </nav>
      <div class="spacer" />
      <span class="meta">
        <span v-if="report.running" class="spinner sm" />
        <template v-else-if="updated">{{ tr('更新於 {0}', updated) }}</template>
      </span>
      <button class="hb" :title="tr('立即更新')" :disabled="report.running" @click="report.run(true)"><Icon name="refresh" :size="14" /></button>
    </header>
    <FilterBar v-if="showFilters && !error && report.spec" viewer />
    <div v-if="error" class="message">
      <Icon name="warning" :size="28" />
      <p>{{ error }}</p>
    </div>
    <div v-else-if="loading" class="message"><span class="spinner" /></div>
    <ReportCanvas v-else-if="report.spec" />
    <PublishedCopilot v-if="showCopilot && !error && report.spec" />
  </div>
</template>

<style scoped>
.embed { height: calc(100 * var(--vh, 1vh)); display: flex; flex-direction: column; background: #F3F2F1; }
header { height: 38px; background: #fff; border-bottom: 1px solid var(--line); display: flex; align-items: center; gap: 12px; padding: 0 12px; flex-shrink: 0; }
h1 { margin: 0; font-size: 14px; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
nav { display: flex; gap: 2px; }
nav button { border: none; background: none; color: var(--fg-2); padding: 5px 10px; font-size: 12.5px; cursor: pointer; border-bottom: 2px solid transparent; }
nav button.on { color: var(--fg-1); border-bottom-color: #F2C811; font-weight: 600; }
.spacer { flex: 1; }
.meta { font-size: 12px; color: var(--fg-3); white-space: nowrap; display: flex; align-items: center; }
.hb { border: none; background: none; padding: 5px; cursor: pointer; border-radius: 4px; display: flex; color: var(--fg-2); }
.hb:hover:not(:disabled) { background: #F3F2F1; }
.hb:disabled { opacity: 0.4; }
.message { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 10px; color: var(--fg-2); padding: 24px; text-align: center; }
.message p { margin: 0; max-width: 460px; line-height: 1.7; font-size: 14px; }
</style>
