<script setup lang="ts">
import { tr, dateLocale, LOCALES } from '@/i18n'
import { brand } from '@/utils/brand'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { EmbedApp, SnapshotStatus } from '@/api/types'
import { absoluteUrl, withBase } from '@/utils/base'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { useRouter } from 'vue-router'

const props = defineProps<{ id: string; canPublish: boolean }>()
const emit = defineEmits<{ close: [] }>()
const app = useAppStore()
const auth = useAuthStore()
const router = useRouter()
const busy = ref(false)

// ---- 快照保存期限：過期後快照畫面不能看，要重新發佈（網址不變） ----
const KEEP = [{ days: 1, label: tr('1 天') }, { days: 7, label: tr('7 天') }, { days: 30, label: tr('30 天') }, { days: 90, label: tr('90 天') }, { days: 0, label: tr('不過期') }]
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
const embedUrl = computed(() => absoluteUrl(`embed/${props.id}${langQs.value ? '?' + langQs.value : ''}`))
const tokenUrl = computed(() => absoluteUrl('api/embed/token'))
const curl = computed(() => `curl -X POST ${tokenUrl.value} -H "X-Api-Key: <API 金鑰>"`)
const iframeOf = (src: string) => `<iframe src="${src}" style="width:100%;height:800px;border:0"></iframe>`
const iframe = computed(() => iframeOf(tr('{0}?token=（換到的 token）', embedUrl.value).replace(/\?lang=([\w-]+)\?token=/, '?lang=$1&token=')))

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

// iframe 預覽：在視窗裡實際跑一次「換 token → iframe 打開」的流程
const preview = ref<string>()
async function togglePreview() {
  if (preview.value) { preview.value = undefined; return }
  try {
    preview.value = (await withToken(embedUrl.value)).url
  } catch (e) {
    app.notify('error', tr('取得 token 失敗：') + errorMessage(e), 8000)
  }
}

function toEmbedSettings() {
  emit('close')
  void router.push({ name: 'settings', query: { tab: 'embed' } })
}

async function publish() {
  busy.value = true
  try {
    const r = await api.publish(props.id, keepDays.value)
    status.value = { exists: true, publishedAt: r.publishedAt, expiresAt: r.expiresAt ?? null, expired: false }
    app.notify('success', r.expiresAt ? tr('已發佈快照，{0} 到期', fmt(r.expiresAt)) : tr('已發佈快照（不過期）'))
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
  <Modal :title="tr('發佈與常駐顯示')" width="680px" @close="emit('close')">
    <div v-if="!canPublish" class="warn"><Icon name="warning" /> {{ tr('請先儲存報表，再進行發佈。') }}</div>
    <template v-else>
      <p class="muted">{{ tr('以下的常駐畫面和嵌入網址') }}<b>{{ tr('都要帶 token 才看得到，不用登入 {0}', brand.name) }}</b>{{ tr('；沒有 token 的人（包括已登入的人）直接打開網址都看不到報表。') }}</p>

      <div class="row lang-row">
        <label class="small" for="pub-lang">{{ tr('畫面語言') }}</label>
        <select id="pub-lang" v-model="viewLang" class="sel">
          <option value="">{{ tr('跟著看的人的瀏覽器') }}</option>
          <option v-for="l in LOCALES" :key="l.id" :value="l.id">{{ l.label }}</option>
        </select>
        <span class="muted small">{{ tr('指定後，下面的網址會加上 &lang=') }}</span>
      </div>

      <section class="opt token">
        <h3><Icon name="key" /> token</h3>
        <template v-if="auth.isAdmin && appsLoaded">
          <div class="row">
            <label class="small">{{ tr('用哪個系統的身分產生 token') }}</label>
            <select v-model="appId" class="sel">
              <option v-for="a in choices" :key="a.id" :value="a.id">{{ a.name }}</option>
            </select>
            <span v-if="chosen" class="muted small">{{ tr('每個 token {0} 秒內有效、只能用一次', chosen.seconds) }}</span>
          </div>
          <p v-if="chosen && !chosen.enabled" class="small warn-text">{{ tr('內建的「發佈視窗」系統已在「設定 → 嵌入」停用，請先啟用或改選其他系統。') }}</p>
          <p class="muted small">{{ tr('下面的「開啟」「複製」會') }}<b>{{ tr('自動換一個 token 接到網址上') }}</b>{{ tr('，不用金鑰。到「設定 → 嵌入」停用或刪除這個系統，用它開的畫面（例如電視牆）會立即失效。') }}</p>
        </template>
        <p v-else-if="!auth.isAdmin" class="muted small">{{ tr('要自動產生帶 token 的網址，請系統管理員開啟這個視窗；或用下面「給對方系統串接」的方式取得 token。') }}</p>
        <details class="manual">
          <summary class="small">{{ tr('給對方系統串接（用 API 金鑰換 token）') }}</summary>
          <ol class="steps small">
            <li>{{ tr('管理員在') }} <b>{{ tr('設定 → 嵌入') }}</b> {{ tr('新增系統，產生 API 金鑰交給對方。') }}<button v-if="auth.isAdmin" class="link" @click="toEmbedSettings">{{ tr('前往設定 →') }}</button></li>
            <li>{{ tr('對方的後端用金鑰換 token（不用帶任何內容）：') }}
              <div class="code"><pre>{{ curl }}</pre><button class="btn sm" @click="copy(curl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button></div>
            </li>
            <li>{{ tr('把 token 接在網址後面（') }}<code>&amp;token=…</code>{{ tr('）。打開後 token 會從網址移除，畫面可以一直開著。') }}</li>
          </ol>
          <p class="muted small">{{ tr('API 金鑰只能放在後端，不能寫在網頁裡。') }}</p>
        </details>
        <div v-if="last" class="last">
          <div class="small"><b>{{ last.label }}</b>{{ tr('（含 token，') }}<span :class="{ gone: lastLeft === 0 }">{{ lastLeft > 0 ? tr('{0} 秒內有效', lastLeft) : tr('已過期，請重新產生') }}</span>）</div>
          <textarea readonly rows="2" :value="last.text" @focus="e => (e.target as HTMLTextAreaElement).select()" />
        </div>
      </section>

      <section class="opt">
        <h3><span class="badge live">{{ tr('即時') }}</span> {{ tr('常駐儀表板（自動更新）') }}</h3>
        <p class="muted small">{{ tr('全螢幕唯讀畫面，定時重新向 MCP 資料來源取資料。適合電視牆、值班螢幕。') }}</p>
        <div class="row">
          <label class="small">{{ tr('每') }} <input v-model.number="minutes" type="number" min="1" class="num" /> {{ tr('分鐘更新') }}</label>
        </div>
        <div class="url"><code>{{ liveUrl }}<span class="tk">&amp;token=…</span></code>
          <template v-if="auto">
            <button class="btn sm" @click="copyWithToken(tr('常駐儀表板網址'), liveUrl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
            <button class="btn sm" @click="openWithToken(liveUrl)"><Icon name="right" :size="12" /> {{ tr('開啟') }}</button>
          </template>
          <button v-else class="btn sm" @click="copy(liveUrl + '&token=')"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
        </div>
      </section>

      <section class="opt">
        <h3><span class="badge snap">{{ tr('快照') }}</span> {{ tr('固定結果（JSON）') }}</h3>
        <p class="muted small">{{ tr('把目前所有頁面的查詢結果存起來，快照畫面只顯示這份固定結果，不再查詢資料來源。超過保存期限就不能再看，要重新發佈（網址不變）。') }}</p>
        <div class="row">
          <label class="small keep">{{ tr('保存') }}
            <select v-model.number="keepDays" class="input sm">
              <option v-for="k in KEEP" :key="k.days" :value="k.days">{{ k.label }}</option>
            </select>
          </label>
          <button class="btn primary sm" :disabled="busy" @click="publish"><span v-if="busy" class="spinner sm light" /> {{ status?.exists ? tr('重新發佈快照') : tr('發佈快照') }}</button>
        </div>
        <p v-if="status?.exists" class="small snap-status" :class="{ bad: expired }">
          <template v-if="expired"><Icon name="warning" :size="12" /> {{ tr('已過期：{0} 到期，快照畫面目前看不到，請重新發佈。', fmt(status.expiresAt!)) }}</template>
          <template v-else>{{ tr('✓ 目前的快照：{0} 發佈，{1}', fmt(status.publishedAt!), status.expiresAt ? tr('{0} 到期', fmt(status.expiresAt)) : tr('不過期')) }}</template>
        </p>
        <p v-else-if="status" class="small muted">{{ tr('還沒有發佈過快照。') }}</p>
        <div class="url"><code>{{ snapUrl }}<span class="tk">&amp;token=…</span></code>
          <template v-if="auto">
            <button class="btn sm" @click="copyWithToken(tr('快照網址'), snapUrl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
            <button class="btn sm" @click="openWithToken(snapUrl)"><Icon name="right" :size="12" /> {{ tr('開啟') }}</button>
          </template>
          <button v-else class="btn sm" @click="copy(snapUrl + '&token=')"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
          <a class="btn sm" :href="withBase(`api/reports/${id}/snapshot`)" target="_blank">JSON</a>
        </div>
      </section>

      <section class="opt embed">
        <h3><Icon name="focus" /> {{ tr('嵌入其他系統（iframe）') }}</h3>
        <p class="muted small">{{ tr('給 ERP、入口網站等系統嵌入這份報表：對方系統的') }}<b>{{ tr('後端') }}</b>{{ tr('用 API 金鑰換 token，網頁放這個 iframe。網址可以再加') }} <code>&amp;refresh=300</code>{{ tr('（自動更新秒數）、') }}<code>&amp;header=0</code>{{ tr('（不顯示標題列）。') }}</p>
        <div class="code"><pre>{{ iframe }}</pre><button class="btn sm" @click="copy(iframe)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button></div>
        <div v-if="auto" class="row">
          <button class="btn sm" @click="copyWithToken(tr('iframe（含 token）'), embedUrl, true)"><Icon name="copy" :size="12" /> {{ tr('複製含 token 的 iframe') }}</button>
          <button class="btn sm" @click="openWithToken(embedUrl)"><Icon name="right" :size="12" /> {{ tr('開啟嵌入網址') }}</button>
          <button class="btn sm" :class="{ primary: !preview }" @click="togglePreview">{{ preview ? tr('關閉預覽') : tr('在這裡測試 iframe') }}</button>
        </div>
        <div v-if="preview" class="preview">
          <p class="muted small">{{ tr('這是實際跑一次「換 token → iframe 打開 → token 從網址移除」的結果：') }}</p>
          <iframe :src="preview" :title="tr('嵌入預覽')" />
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
.lang-row { margin: 4px 0 12px; }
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
