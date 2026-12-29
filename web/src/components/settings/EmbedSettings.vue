<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import Modal from '@/components/common/Modal.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { absoluteUrl } from '@/utils/base'
import type { EmbedApp, EmbedSettings } from '@/api/types'

/**
 * 管理員：「設定 → 嵌入」。讓其他系統（ERP、入口網站…）用 iframe 嵌入報表：
 * 其他系統的後端用 API 金鑰換短效 token → iframe 帶 token 打開 → 換成只能看這份報表的嵌入連線。
 */
const app = useAppStore()
const settings = ref<EmbedSettings>()
const common = ref({ idleMinutes: 480, maxHours: 0, publicBaseUrl: '' })
const savingCommon = ref(false)
const commonError = ref<string>()

/** 剛產生的金鑰（只顯示這一次） */
const newKey = ref<{ app: EmbedApp; key: string }>()

// 新增 / 修改系統
const editing = ref<EmbedApp>()
const isNew = ref(false)
const originsText = ref('')
const callersText = ref('')
const showAdvanced = ref(false)
const editError = ref<string>()
const saving = ref(false)

onMounted(async () => {
  await app.loadReports()
  await load()
})

async function load() {
  try {
    const s = (await api.settings()).embed
    settings.value = s
    common.value = { idleMinutes: s.idleMinutes, maxHours: s.maxHours, publicBaseUrl: s.publicBaseUrl }
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const baseUrl = computed(() => common.value.publicBaseUrl.trim().replace(/\/$/, '') || absoluteUrl('').replace(/\/$/, ''))
const tokenUrl = computed(() => `${baseUrl.value}/api/embed/token`)

async function saveCommon() {
  savingCommon.value = true
  commonError.value = undefined
  try {
    const s = await api.saveEmbed(common.value)
    settings.value = s
    app.notify('success', tr('已儲存嵌入設定。'))
  } catch (e) {
    commonError.value = errorMessage(e)
  } finally {
    savingCommon.value = false
  }
}

function startNew() {
  isNew.value = true
  editing.value = { id: '', name: '', enabled: true, keyPrefix: '', allowedCallers: [], tokenSeconds: 60, allowedOrigins: [], createdAt: '' }
  originsText.value = ''
  callersText.value = ''
  showAdvanced.value = false
  editError.value = undefined
}
function startEdit(a: EmbedApp) {
  isNew.value = false
  editing.value = JSON.parse(JSON.stringify(a)) as EmbedApp
  originsText.value = a.allowedOrigins.join('\n')
  callersText.value = a.allowedCallers.join('\n')
  showAdvanced.value = a.allowedOrigins.length > 0
  editError.value = undefined
}

async function saveApp() {
  if (!editing.value) return
  saving.value = true
  editError.value = undefined
  const lines = (t: string) => t.split(/[\s,]+/).map(s => s.trim()).filter(Boolean)
  const body: EmbedApp = { ...editing.value, allowedCallers: lines(callersText.value), allowedOrigins: lines(originsText.value) }
  try {
    if (isNew.value) {
      const { id: _id, createdAt: _created, keyPrefix: _prefix, ...fields } = body
      newKey.value = await api.createEmbedApp(fields)
    } else {
      await api.updateEmbedApp(body)
      app.notify('success', tr('已儲存「{0}」。', body.name))
    }
    editing.value = undefined
    await load()
  } catch (e) {
    editError.value = errorMessage(e)
  } finally {
    saving.value = false
  }
}

async function toggleEnabled(a: EmbedApp) {
  try {
    await api.updateEmbedApp({ ...a, enabled: !a.enabled })
    await load()
    app.notify('success', a.enabled ? tr('已停用「{0}」：它的金鑰不能再換 token，已經開著的嵌入畫面也會立即失效。', a.name) : tr('已啟用「{0}」。', a.name), 6000)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

async function regenerate(a: EmbedApp) {
  if (!confirm(tr('重新產生「{0}」的 API 金鑰？\n\n舊的金鑰會立即失效，對方系統要換成新的金鑰才能繼續嵌入。', a.name))) return
  try {
    newKey.value = await api.regenerateEmbedKey(a.id)
    await load()
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

async function remove(a: EmbedApp) {
  if (!confirm(tr('刪除「{0}」？它的金鑰會立即失效，已經開著的嵌入畫面也會失效。', a.name))) return
  try {
    await api.deleteEmbedApp(a.id)
    await load()
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

async function copy(text: string) {
  try {
    await navigator.clipboard.writeText(text)
    app.notify('success', tr('已複製'))
  } catch {
    app.notify('info', text, 10000)
  }
}

const curl = computed(() => `curl -X POST ${tokenUrl.value} -H "X-Api-Key: <API 金鑰>"`)
const iframe = computed(() => `<iframe src="${baseUrl.value}/embed/報表ID?token=（換到的 token）" style="width:100%;height:800px;border:0"></iframe>`)
</script>

<template>
  <section v-if="settings" class="narrow">
    <h2>{{ tr('嵌入（給其他系統用 iframe 嵌入報表）') }}</h2>
    <p class="muted">
      {{ tr('其他系統（例如 ERP、入口網站）想在自己的頁面放 FusionBI 報表時，在這裡建立一組 API 金鑰。對方系統的') }}<b>{{ tr('後端') }}</b>{{ tr('用金鑰向 FusionBI 換一個短效 token， 放進 iframe 的網址；FusionBI 換成只能看那份報表的唯讀連線，之後可以一直開著、持續更新。直接打開網址、沒有 token 的人看不到報表。') }}
    </p>

    <div class="flow">
      <div><b>1</b><span>{{ tr('對方系統的後端') }}<br />{{ tr('帶金鑰換 token') }}</span></div>
      <Icon name="right" :size="14" />
      <div><b>2</b><span>{{ tr('iframe 打開') }}<br /><code>{{ tr('/embed/報表?token=…') }}</code></span></div>
      <Icon name="right" :size="14" />
      <div><b>3</b><span>{{ tr('換成嵌入連線') }}<br />{{ tr('之後可以一直開著') }}</span></div>
    </div>

    <h3>{{ tr('可以嵌入的系統') }}</h3>
    <div v-if="!settings.apps.length" class="empty muted small">{{ tr('還沒有。按「新增系統」產生第一組 API 金鑰。') }}</div>
    <div v-for="a in settings.apps" :key="a.id" class="app" :class="{ off: !a.enabled }">
      <div class="app-main">
        <div class="app-name">
          <b>{{ a.name }}</b>
          <span v-if="!a.enabled" class="pill">{{ tr('已停用') }}</span>
          <code v-if="a.keyPrefix" class="small">{{ a.keyPrefix }}…</code>
        </div>
        <div v-if="a.id === 'publish'" class="muted small">{{ tr('內建：管理員在報表「發佈」視窗產生帶 token 的網址用，沒有 API 金鑰 · token 有效 {0} 秒', a.tokenSeconds) }}</div>
        <div v-else class="muted small">
          {{ tr('可以換 token 的位址：{0} · token 有效 {1} 秒', a.allowedCallers.length ? a.allowedCallers.join('、') : tr('不限制（只看金鑰）'), a.tokenSeconds) }}
          <template v-if="a.allowedOrigins.length"> {{ tr('· 只允許 {0} 嵌入', a.allowedOrigins.join('、')) }}</template>
        </div>
      </div>
      <div class="app-acts">
        <button class="btn sm" @click="startEdit(a)">{{ tr('修改') }}</button>
        <button class="btn sm" @click="toggleEnabled(a)">{{ a.enabled ? tr('停用') : tr('啟用') }}</button>
        <button v-if="a.id !== 'publish'" class="btn sm" @click="regenerate(a)">{{ tr('重新產生金鑰') }}</button>
        <button class="btn-icon sm" :title="tr('刪除')" @click="remove(a)"><Icon name="trash" :size="14" /></button>
      </div>
    </div>
    <button class="btn primary add" @click="startNew"><Icon name="plus" :size="14" /> {{ tr('新增系統') }}</button>

    <h3>{{ tr('共用設定') }}</h3>
    <div class="grid">
      <label class="field"><span>{{ tr('閒置多久失效（分鐘）') }}</span>
        <input v-model.number="common.idleMinutes" type="number" min="5" max="43200" />
        <em>{{ tr('有操作或自動更新就延長；480 = 8 小時') }}</em>
      </label>
      <label class="field"><span>{{ tr('最長時間（小時，0 = 不限制）') }}</span>
        <input v-model.number="common.maxHours" type="number" min="0" max="8760" />
        <em>{{ tr('到了就要從原系統重新開啟') }}</em>
      </label>
      <label class="field"><span>{{ tr('FusionBI 對外網址（選填）') }}</span>
        <input v-model="common.publicBaseUrl" :placeholder="absoluteUrl('').replace(/\/$/, '')" spellcheck="false" />
        <em>{{ tr('對方系統用內部網址呼叫時，回傳的嵌入網址會用這個') }}</em>
      </label>
    </div>
    <div v-if="commonError" class="error pre">{{ commonError }}</div>
    <button class="btn" :disabled="savingCommon" @click="saveCommon">{{ tr('儲存共用設定') }}</button>

    <h3>{{ tr('給對方系統的串接說明') }}</h3>
    <p class="muted small">{{ tr('① 對方的') }}<b>{{ tr('後端') }}</b>{{ tr('帶金鑰呼叫一次（不用帶任何內容），拿到') }} <code>token</code>：</p>
    <div class="code"><pre>{{ curl }}</pre><button class="btn sm" @click="copy(curl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button></div>
    <p class="muted small">{{ tr('② 網頁放 iframe，網址寫要顯示的報表 id（在報表的「發佈 / 常駐」看得到）和剛拿到的 token：') }}</p>
    <div class="code"><pre>{{ iframe }}</pre><button class="btn sm" @click="copy(iframe)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button></div>
    <ul class="muted small notes">
      <li><b>{{ tr('API 金鑰只能放在對方系統的後端') }}</b>{{ tr('（例如環境變數），不能寫在網頁或前端程式裡。') }}</li>
      <li>{{ tr('網址參數：') }}<code>&amp;refresh=300</code> {{ tr('每 300 秒自動更新（0 = 不更新），') }}<code>&amp;header=0</code> {{ tr('不顯示上方標題列。') }}</li>
      <li>{{ tr('每次顯示頁面都要重新換一個 token：token 只能用一次，而且只在設定的秒數內有效。') }}</li>
      <li>{{ tr('可以嵌入全部報表。嵌入看到的資料和報表本身一樣，不會依使用者過濾。') }}</li>
      <li>{{ tr('嵌入連線只能看那一份報表（唯讀），看不到其他報表、設定或 Copilot。') }}</li>
    </ul>

    <Modal v-if="editing" :title="isNew ? tr('新增可以嵌入報表的系統') : tr('修改「{0}」', editing.name)" width="560px" @close="editing = undefined">
      <label class="field"><span>{{ tr('系統名稱') }}</span><input v-model="editing.name" maxlength="60" :placeholder="tr('例如：ERP 系統')" /></label>
      <label class="field"><span>{{ tr('可以來換 token 的位址（一行一個，留空 = 不限制，只看金鑰）') }}</span>
        <textarea v-model="callersText" rows="3" spellcheck="false" placeholder="10.0.0.5&#10;10.1.0.0/24&#10;erp.company.com" />
        <em>{{ tr('對方系統') }}<b>{{ tr('後端伺服器') }}</b>{{ tr('的 IP、IP 範圍或主機名稱。其他位址就算拿到金鑰也換不到 token。') }}</em>
      </label>
      <label class="field"><span>{{ tr('token 有效時間（秒）') }}</span>
        <input v-model.number="editing.tokenSeconds" type="number" min="10" max="600" class="short" />
        <em>{{ tr('換到 token 後要在這段時間內打開 iframe，而且只能用一次。打開之後可以一直開著，不受這個時間限制。') }}</em>
      </label>
      <details class="adv" :open="showAdvanced">
        <summary>{{ tr('進階：限制可以用 iframe 嵌入的網站') }}</summary>
        <label class="field"><span>{{ tr('允許嵌入的網站（一行一個，留空 = 不限制）') }}</span>
          <textarea v-model="originsText" rows="2" spellcheck="false" placeholder="https://erp.company.com" />
          <em>{{ tr('只填到網域與連接埠。設定後，其他網站就算拿到 token 也嵌不進來。') }}</em>
        </label>
      </details>
      <div v-if="editError" class="error pre">{{ editError }}</div>
      <template #footer>
        <button class="btn" @click="editing = undefined">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="saving || !editing.name.trim()" @click="saveApp">{{ isNew ? tr('建立並產生金鑰') : tr('儲存') }}</button>
      </template>
    </Modal>

    <Modal v-if="newKey" :title="tr('API 金鑰')" width="560px" @close="newKey = undefined">
      <p><b>{{ tr('「{0}」的 API 金鑰只會顯示這一次', newKey.app.name) }}</b>{{ tr('，請現在複製，交給對方系統的負責人放在後端設定（例如環境變數）。之後忘記了只能重新產生。') }}</p>
      <div class="key"><code>{{ newKey.key }}</code><button class="btn sm primary" @click="copy(newKey.key)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button></div>
      <p class="muted small">{{ tr('換 token 的網址：') }}<code>{{ tokenUrl }}</code></p>
      <template #footer><button class="btn primary" @click="newKey = undefined">{{ tr('我已經複製好了') }}</button></template>
    </Modal>
  </section>
</template>

<style scoped>
.narrow { max-width: 820px; }
.narrow > p { line-height: 1.7; }
h3 { font-size: 15px; margin: 22px 0 8px; }
.flow { display: flex; align-items: center; gap: 10px; background: #F3F9FD; border: 1px solid #C7E0F4; padding: 10px 14px; margin: 10px 0; }
.flow > div { display: flex; gap: 8px; align-items: center; font-size: 12px; line-height: 1.5; }
.flow b { width: 20px; height: 20px; border-radius: 50%; background: #0F6CBD; color: #fff; display: flex; align-items: center; justify-content: center; font-size: 12px; flex: none; }
.flow :deep(svg) { color: var(--fg-3); flex: none; }
.empty { padding: 10px 0; }
.app { display: flex; align-items: center; gap: 12px; background: #fff; border: 1px solid var(--line); padding: 10px 14px; margin-bottom: 6px; }
.app.off { opacity: 0.6; }
.app-main { flex: 1; min-width: 0; }
.app-name { display: flex; align-items: center; gap: 8px; font-size: 13px; }
.app-acts { display: flex; gap: 4px; flex: none; }
.pill { font-size: 11px; padding: 0 6px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); }
.add { margin-top: 6px; }
.grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px 14px; margin-bottom: 10px; }
.field { display: flex; flex-direction: column; gap: 3px; font-size: 12px; margin-bottom: 10px; }
.field em { font-style: normal; color: var(--fg-3); font-size: 12.5px; }
.check { display: flex; align-items: center; gap: 6px; font-size: 13px; cursor: pointer; }
.check input { width: auto; margin: 0; }
.short { width: 120px; }
.adv { font-size: 12px; margin-bottom: 8px; }
.adv summary { cursor: pointer; color: var(--fg-2); padding: 4px 0 8px; }
.code { position: relative; background: #252423; color: #F3F2F1; padding: 10px 12px; margin: 4px 0 8px; }
.code pre { margin: 0; font-size: 12px; white-space: pre-wrap; word-break: break-all; }
.code .btn { position: absolute; top: 6px; right: 6px; }
.notes { line-height: 1.8; padding-left: 18px; }
.key { display: flex; gap: 8px; align-items: center; background: #FFF4CE; border: 1px solid #F2D58A; padding: 10px 12px; margin: 8px 0; }
.key code { flex: 1; word-break: break-all; font-size: 13px; }
.error { color: var(--danger); font-size: 12px; margin-bottom: 8px; }
.pre { white-space: pre-line; }
/* 窄螢幕：流程改成直排；系統的按鈕換到名稱下面 */
@media (max-width: 700px) {
  .flow { flex-direction: column; align-items: flex-start; }
  .flow > :deep(svg) { transform: rotate(90deg); margin-left: 4px; }
  .app { flex-wrap: wrap; }
  .app-acts { flex: 1 1 100%; flex-wrap: wrap; }
  .grid { grid-template-columns: 1fr; }
  .key { flex-wrap: wrap; }
}
</style>
