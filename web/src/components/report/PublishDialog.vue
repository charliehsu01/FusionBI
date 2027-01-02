<script setup lang="ts">
import { tr, dateLocale, LOCALES } from '@/i18n'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { EmbedApp, SnapshotStatus } from '@/api/types'
import { absoluteUrl } from '@/utils/base'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'

/** canManage：擁有者或系統管理員才能發佈快照（被分享的人只能複製、開啟已發佈的快照） */
const props = defineProps<{ id: string; canPublish: boolean; canManage?: boolean }>()
const emit = defineEmits<{ close: [] }>()
const app = useAppStore()
const auth = useAuthStore()
const busy = ref(false)

// ---- 快照保存期限：過期後快照畫面不能看，要重新發佈（網址不變） ----
// 快照是固定的資料副本，最多保存 7 天，過期要重新發佈
const KEEP = [{ days: 1, label: tr('1 天') }, { days: 3, label: tr('3 天') }, { days: 7, label: tr('7 天') }]
const keepDays = ref(7)
const status = ref<SnapshotStatus>()
const fmt = (s: string) => new Date(s).toLocaleString(dateLocale, { dateStyle: 'medium', timeStyle: 'short' })
const expired = computed(() => !!status.value?.expiresAt && new Date(status.value.expiresAt).getTime() <= now.value)
async function loadStatus() {
  try { status.value = await api.snapshotStatus(props.id) } catch { status.value = undefined }
}
onMounted(loadStatus)
const minutes = ref(5)

// 畫面語言：留空 = 跟著看的人的瀏覽器；指定時網址加上 &lang=（電視牆、嵌入給固定語言的系統用）
const viewLang = ref('')
const langQs = computed(() => (viewLang.value ? `lang=${viewLang.value}` : ''))
const liveUrl = computed(() => absoluteUrl(`view/${props.id}?refresh=${minutes.value * 60}${langQs.value ? '&' + langQs.value : ''}`))
const snapUrl = computed(() => absoluteUrl(`view/${props.id}?mode=snapshot${langQs.value ? '&' + langQs.value : ''}`))
const iframeOf = (src: string) => `<iframe src="${src}" style="width:100%;height:800px;border:0"></iframe>`

// ---- 自動取得 token（管理員）：選一個系統，按「開啟 / 複製」時自動換一個 token 接到網址上 ----
const apps = ref<EmbedApp[]>([])
const appsLoaded = ref(false)
const appId = ref('')
const PUBLISH = 'publish'
/** 內建「發佈視窗」系統（不用先新增、第一次用時自動建立）＋ 其他啟用中的系統 */
const choices = computed(() => {
  const builtin = apps.value.find(a => a.id === PUBLISH)
  const list = [{ id: PUBLISH, name: tr('發佈視窗（內建，不用設定）'), seconds: builtin?.tokenSeconds ?? 60, enabled: builtin?.enabled ?? true }]
  for (const a of apps.value) if (a.id !== PUBLISH && a.enabled) list.push({ id: a.id, name: a.name, seconds: a.tokenSeconds, enabled: true })
  return list
})
const chosen = computed(() => choices.value.find(a => a.id === appId.value))
const auto = computed(() => auth.isAdmin && appsLoaded.value && !!chosen.value)

onMounted(async () => {
  if (!auth.isAdmin) return
  try {
    apps.value = (await api.settings()).embed?.apps ?? []
  } catch { /* 讀不到系統清單也能用內建的 */ } finally {
    appId.value = PUBLISH
    appsLoaded.value = true
  }
})

/** 最後一次產生的網址（複製失敗時可以手動選取；顯示剩下幾秒） */
const last = ref<{ label: string; text: string; until: number }>()
const now = ref(Date.now())
const tick = window.setInterval(() => (now.value = Date.now()), 1000)
onBeforeUnmount(() => window.clearInterval(tick))
const lastLeft = computed(() => (last.value ? Math.max(0, Math.round((last.value.until - now.value) / 1000)) : 0))

async function withToken(base: string) {
  const t = await api.issueEmbedToken(appId.value, props.id)
  return { url: `${base}${base.includes('?') ? '&' : '?'}token=${encodeURIComponent(t.token)}`, seconds: t.seconds, until: new Date(t.expiresAt).getTime() }
}

/** 開新分頁：先開空白頁（避免被擋彈出視窗），拿到 token 後再導過去 */
async function openWithToken(base: string) {
  const w = window.open('about:blank', '_blank')
  try {
    const { url } = await withToken(base)
    if (w) w.location.href = url
    else window.open(url, '_blank')
  } catch (e) {
    w?.close()
    app.notify('error', tr('取得 token 失敗：') + errorMessage(e), 8000)
  }
}

async function copyWithToken(label: string, base: string, asIframe = false) {
  try {
    const { url, seconds, until } = await withToken(base)
    const text = asIframe ? iframeOf(url) : url
    last.value = { label, text, until }
    try {
      await navigator.clipboard.writeText(text)
      app.notify('success', tr('已複製（含 token）：請在 {0} 秒內打開，只能用一次', seconds))
    } catch {
      app.notify('info', tr('瀏覽器不允許自動複製，請從下方選取複製'))
    }
  } catch (e) {
    app.notify('error', tr('取得 token 失敗：') + errorMessage(e), 8000)
  }
}

async function publish() {
  busy.value = true
  try {
    const r = await api.publish(props.id, keepDays.value)
    status.value = { exists: true, publishedAt: r.publishedAt, expiresAt: r.expiresAt ?? null, expired: false }
    app.notify('success', tr('已發佈快照，{0} 到期', fmt(r.expiresAt!)))
  } catch (e) {
    app.notify('error', tr('發佈失敗：') + errorMessage(e), 8000)
  } finally {
    busy.value = false
  }
}

async function copy(text: string) {
  await navigator.clipboard.writeText(text)
  app.notify('success', tr('已複製'))
}
</script>

<template>
  <Modal :title="tr('發佈與常駐顯示')" width="640px" @close="emit('close')">
    <div v-if="!canPublish" class="warn"><Icon name="warning" /> {{ tr('請先儲存報表，再進行發佈。') }}</div>
    <template v-else>
      <div class="row lang-row">
        <label class="small" for="pub-lang">{{ tr('畫面語言') }}</label>
        <select id="pub-lang" v-model="viewLang" class="sel">
          <option value="">{{ tr('跟著看的人的瀏覽器') }}</option>
          <option v-for="l in LOCALES" :key="l.id" :value="l.id">{{ l.label }}</option>
        </select>
      </div>

      <section class="opt">
        <h3><span class="badge live">{{ tr('即時') }}</span> {{ tr('常駐儀表板（自動更新）') }}</h3>
        <p class="muted small">{{ tr('全螢幕唯讀畫面，定時重新向 MCP 資料來源取資料。適合電視牆、值班螢幕。') }}</p>
        <div class="row">
          <label class="small">{{ tr('每') }} <input v-model.number="minutes" type="number" min="1" class="num" /> {{ tr('分鐘更新') }}</label>
        </div>
        <div class="url"><code>{{ liveUrl }}<span class="tk">&amp;token=…</span></code>
          <template v-if="auto">
            <button class="btn sm" :disabled="!chosen?.enabled" @click="copyWithToken(tr('常駐儀表板網址'), liveUrl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
            <button class="btn sm" :disabled="!chosen?.enabled" @click="openWithToken(liveUrl)"><Icon name="right" :size="12" /> {{ tr('開啟') }}</button>
          </template>
        </div>
        <p v-if="auto && chosen && !chosen.enabled" class="small warn-text">{{ tr('內建的「發佈視窗」系統已在「設定 → 嵌入」停用，請先啟用。') }}</p>
        <p v-else-if="!auth.isAdmin" class="muted small hint">{{ tr('常駐畫面的網址要帶 token，請系統管理員開啟這個視窗複製。') }}</p>
        <p v-else class="muted small hint">{{ tr('「複製」「開啟」會自動帶上一次性的 token，不用登入就能看；畫面開著會一直更新。') }}</p>
        <div v-if="last" class="last">
          <div class="small"><b>{{ last.label }}</b>{{ tr('（含 token，') }}<span :class="{ gone: lastLeft === 0 }">{{ lastLeft > 0 ? tr('{0} 秒內有效', lastLeft) : tr('已過期，請重新產生') }}</span>）</div>
          <textarea readonly rows="2" :value="last.text" @focus="e => (e.target as HTMLTextAreaElement).select()" />
        </div>
      </section>

      <section class="opt">
        <h3><span class="badge snap">{{ tr('快照') }}</span> {{ tr('固定結果') }}</h3>
        <p class="muted small">{{ tr('把目前所有頁面的查詢結果存起來，快照畫面只顯示這份固定結果，不再查詢資料來源。最多保存 7 天，過期就不能再看，要重新發佈（網址不變）。畫面會加上浮水印。') }}</p>
        <div class="row">
          <label class="small keep">{{ tr('保存') }}
            <select v-model.number="keepDays" class="input sm">
              <option v-for="k in KEEP" :key="k.days" :value="k.days">{{ k.label }}</option>
            </select>
          </label>
          <button class="btn primary sm" :disabled="busy || canManage === false" :title="canManage === false ? tr('只有報表的擁有者或系統管理員可以發佈快照') : undefined" @click="publish"><span v-if="busy" class="spinner sm light" /> {{ status?.exists ? tr('重新發佈快照') : tr('發佈快照') }}</button>
        </div>
        <p v-if="status?.exists" class="small snap-status" :class="{ bad: expired }">
          <template v-if="expired"><Icon name="warning" :size="12" /> {{ tr('已過期：{0} 到期，快照畫面目前看不到，請重新發佈。', fmt(status.expiresAt!)) }}</template>
          <template v-else>{{ tr('✓ 目前的快照：{0} 發佈，{1}', fmt(status.publishedAt!), tr('{0} 到期', fmt(status.expiresAt!))) }}</template>
        </p>
        <p v-else-if="status" class="small muted">{{ tr('還沒有發佈過快照。') }}</p>
        <div class="url"><code>{{ snapUrl }}</code>
          <button class="btn sm" @click="copy(snapUrl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
          <a class="btn sm" :href="snapUrl" target="_blank" rel="noopener"><Icon name="right" :size="12" /> {{ tr('開啟') }}</a>
        </div>
        <p v-if="canManage === false" class="muted small hint">{{ tr('這份報表是別人分享給你的：只有擁有者或系統管理員可以發佈快照，你可以複製、開啟已經發佈的快照。') }}</p>
        <p class="muted small hint">{{ tr('快照要登入才看得到，只有能檢視這份報表的人看得到。') }}</p>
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
.lang-row { margin: 4px 0 12px; }
.hint { margin: 6px 0 0 !important; }
.num { width: 60px; }
.url { display: flex; gap: 6px; align-items: center; }
.url code { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; padding: 4px 8px; }
.btn { text-decoration: none; }
.badge { font-size: 11px; padding: 1px 6px; border-radius: 8px; font-weight: 600; }
.badge.live { background: #107C10; color: #fff; }
.badge.snap { background: #F2C811; color: #252423; }
.ok { color: #107C10; }
.keep { display: inline-flex; align-items: center; gap: 6px; color: var(--fg-2); }
.keep select { width: auto; }
.snap-status { margin: 0 0 8px; color: #107C10; display: flex; align-items: center; gap: 4px; }
.snap-status.bad { color: var(--danger); }
.steps { margin: 0 0 8px; padding-left: 20px; line-height: 1.8; }
.steps code { font-size: 12.5px; }
.code { position: relative; background: #252423; color: #F3F2F1; padding: 8px 10px; margin: 4px 0; }
.code pre { margin: 0; font-size: 12.5px; white-space: pre-wrap; word-break: break-all; }
.code .btn { position: absolute; top: 4px; right: 4px; }
.tk { color: var(--fg-3); }
.sel { min-width: 160px; }
.manual { margin-top: 4px; }
.manual summary { cursor: pointer; color: var(--fg-2); }
.manual[open] summary { margin-bottom: 6px; }
.last { margin-top: 10px; background: #F3F9F1; border: 1px solid #C7E3C0; padding: 8px 10px; }
.last textarea { width: 100%; font-family: var(--mono, monospace); font-size: 12.5px; margin-top: 4px; resize: none; }
.gone { color: var(--danger); }
.warn-text { color: var(--danger); margin: 0 0 6px; }
.preview { margin-top: 8px; }
.preview iframe { width: 100%; height: 380px; border: 1px solid var(--line); background: #F3F2F1; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0 0 0 4px; font-size: 12px; }
.link:hover { text-decoration: underline; }
</style>
