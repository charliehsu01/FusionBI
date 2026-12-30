<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import BrandLogo from '@/components/common/BrandLogo.vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import ReportCanvas from '@/components/report/ReportCanvas.vue'
import FilterBar from '@/components/report/FilterBar.vue'
import PublishedCopilot from '@/components/copilot/PublishedCopilot.vue'
import { useReportStore } from '@/stores/report'
import { useAuthStore } from '@/stores/auth'
import { useAppStore } from '@/stores/app'
import { brand } from '@/utils/brand'
import { fillWatermark, snapshotMark, watermarkImage } from '@/utils/watermark'
import { api, ApiError, errorMessage } from '@/api/client'

/**
 * 常駐顯示（Kiosk）：全螢幕、唯讀、定時自動更新。
 *   /view/{id}?refresh=300      即時模式：每 300 秒重新向 MCP 取資料
 *   /view/{id}?mode=snapshot     快照模式：顯示最後一次「發佈」保存的 JSON 結果
 * 一律看 token，不看是否登入 FusionBI：網址帶 &token=…（用 API 金鑰換來、只能用一次），換成只能看這份報表的連線後
 * 從網址移除，之後重新整理、自動更新都能繼續看（連線沒過期的話）。
 */
const report = useReportStore()
const route = useRoute()
const router = useRouter()
const id = computed(() => route.params.id as string)
const snapshotMode = computed(() => route.query.mode === 'snapshot')

// 快照浮水印：斜向重複「網站名稱 · 發佈時間 · 看的人」，截圖或翻拍出去也看得出是哪一份、誰看的
const auth = useAuthStore()
const app = useAppStore()
const watermark = computed(() => {
  if (!snapshotMode.value || !report.snapshot) return ''
  const when = new Date(report.snapshot.publishedAt).toLocaleString(dateLocale, { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
  const who = auth.user ? (auth.user.displayName || auth.user.username) : tr('唯讀')
  // 文字與字級由管理員在「設定 → 快照」設定；空白 = 不加浮水印
  const tpl = snapshotMark.watermark
  if (!tpl.trim()) return ''
  const text = fillWatermark(tpl, { site: brand.name, time: when, user: who, report: report.spec?.title ?? '' })
  return text ? watermarkImage(text, snapshotMark.size) : ''
})
const interval = computed(() => Math.max(0, Number(route.query.refresh ?? 300)))
const error = ref<string>()
const countdown = ref(0)
let timer: number | undefined


async function load() {
  error.value = undefined
  try {
    const token = typeof route.query.token === 'string' ? route.query.token : ''
    // 快照：登入就能看（依報表的檢視權限），不用 token；帶 token 開的（例如舊網址）照舊
    if (snapshotMode.value && !token) {
      await auth.ensureLoaded()
      if (!auth.user) {
        await router.replace({ name: 'login', query: { redirect: route.fullPath } })
        return
      }
      report.embed = false
      void app.loadStatus()
      const snap = await api.snapshot(id.value)
      report.loadSnapshot(snap)
      watchExpiry(snap.expiresAt)
      return
    }
    report.embed = true
    if (token) {
      await api.embedSession(id.value, token)
      // token 用過就作廢：從網址拿掉（不會留在瀏覽紀錄）
      const { token: _used, ...rest } = route.query
      await router.replace({ query: rest })
    }
    if (snapshotMode.value) {
      const snap = await api.embedSnapshot(id.value)
      report.loadSnapshot(snap)
      watchExpiry(snap.expiresAt)
    } else {
      await report.open(id.value)
      report.mode = 'read'
    }
  } catch (e) {
    if (e instanceof ApiError && e.status === 401 && !route.query.token)
      error.value = tr('這個畫面要用 token 開啟：請在網址加上 &token=…（用 API 金鑰換來）。')
    else if (snapshotMode.value && e instanceof ApiError && e.status === 404) error.value = tr('找不到快照，請先在報表的「發佈」中發佈一次。')
    else if (snapshotMode.value && e instanceof ApiError && e.status === 403) error.value = tr('你沒有這份報表的檢視權限，請報表擁有者分享給你。')
    else error.value = errorMessage(e)
  }
}

/** 畫面開著時快照到期：改顯示過期說明（不再顯示舊資料） */
let expiryTimer: number | undefined
function watchExpiry(expiresAt?: string | null) {
  window.clearTimeout(expiryTimer)
  if (!expiresAt) return
  const ms = new Date(expiresAt).getTime() - Date.now()
  const show = () => { error.value = tr('這份快照已在 {0} 到期，請報表擁有者到報表的「發佈」重新發佈快照。', new Date(expiresAt).toLocaleString(dateLocale, { dateStyle: 'medium', timeStyle: 'short' })); report.pane = null }
  if (ms <= 0) show()
  else if (ms < 2_147_000_000) expiryTimer = window.setTimeout(show, ms)
}

function stop() {
  window.clearTimeout(expiryTimer)
  window.clearInterval(timer)
  timer = undefined
}

onMounted(async () => {
  await load()
  countdown.value = interval.value
  if (!error.value && !snapshotMode.value && interval.value > 0) {
    timer = window.setInterval(() => {
      countdown.value--
      if (countdown.value <= 0) {
        countdown.value = interval.value
        if (!report.running) void report.run(true)
      }
    }, 1000)
  }
})

// 用 token 開的畫面：連線失效（閒置太久、系統被停用）就顯示說明，不再自動更新
watch(() => report.embedDenied, e => {
  if (e) {
    error.value = e
    stop()
  }
})

onBeforeUnmount(() => {
  stop()
  report.snapshot = undefined
  report.embed = false
})

function fullscreen() {
  if (document.fullscreenElement) void document.exitFullscreen()
  else void document.documentElement.requestFullscreen()
}

const updated = computed(() => {
  const t = snapshotMode.value ? report.snapshot?.publishedAt : report.result?.ranAt
  return t ? new Date(t).toLocaleString(dateLocale) : ''
})
</script>

<template>
  <div class="viewer">
    <header v-if="report.spec">
      <BrandLogo :size="18" />
      <h1>{{ report.spec?.title }}</h1>
      <nav v-if="(report.spec?.pages.length ?? 0) > 1">
        <button v-for="p in report.spec!.pages" :key="p.id" :class="{ on: report.page?.id === p.id }" @click="report.pageId = p.id">{{ p.name }}</button>
      </nav>
      <div class="spacer" />
      <span class="meta">
        <span class="badge" :class="snapshotMode ? 'snap' : 'live'">{{ snapshotMode ? tr('快照') : tr('即時') }}</span>
        {{ snapshotMode ? tr('發佈於') : tr('更新於') }} {{ updated }}
        <template v-if="!snapshotMode && interval > 0"> {{ tr('· {0} 秒後更新', countdown) }}</template>
        <span v-if="report.running" class="spinner sm light" />
      </span>
      <button class="hb" :title="tr('立即更新')" :disabled="snapshotMode" @click="report.run(true)"><Icon name="refresh" /></button>
      <button class="hb" :title="tr('全螢幕')" @click="fullscreen"><Icon name="focus" /></button>
          </header>
    <FilterBar v-if="!error && report.spec && !snapshotMode" viewer />
    <div v-if="error" class="error"><Icon name="warning" /> {{ error }}</div>
    <ReportCanvas v-else-if="report.spec" />
    <div v-if="watermark && !error" class="watermark" :style="{ backgroundImage: watermark }" aria-hidden="true" />
    <PublishedCopilot v-if="!error && report.spec" />
  </div>
</template>

<style scoped>
.viewer { height: calc(100 * var(--vh, 1vh)); display: flex; flex-direction: column; }
header { height: 44px; background: #252423; color: #fff; display: flex; align-items: center; gap: 14px; padding: 0 16px; flex-shrink: 0; }
h1 { margin: 0; font-size: 15px; font-weight: 600; white-space: nowrap; }
nav { display: flex; gap: 2px; }
nav button { border: none; background: none; color: #C8C6C4; padding: 6px 12px; font-size: 13px; cursor: pointer; border-bottom: 2px solid transparent; }
nav button.on { color: #fff; border-bottom-color: #F2C811; }
.spacer { flex: 1; }
.meta { font-size: 12px; color: #C8C6C4; display: flex; align-items: center; gap: 6px; white-space: nowrap; }
.badge { font-size: 11px; padding: 1px 6px; border-radius: 8px; font-weight: 600; }
.badge.live { background: #107C10; color: #fff; }
.badge.snap { background: #F2C811; color: #252423; }
.hb { border: none; background: none; color: #fff; padding: 6px; cursor: pointer; border-radius: 4px; display: flex; }
.hb:hover:not(:disabled) { background: #3B3A39; }
.hb:disabled { opacity: 0.4; }
.viewer { position: relative; }
/* 浮水印蓋在報表上，但不擋滑鼠（還是可以點圖、看提示） */
.watermark { position: absolute; inset: 44px 0 0 0; pointer-events: none; z-index: 20; background-repeat: repeat; }
@media print { .watermark { -webkit-print-color-adjust: exact; print-color-adjust: exact; } }
.error { padding: 32px; color: var(--danger); display: flex; gap: 8px; }
</style>
