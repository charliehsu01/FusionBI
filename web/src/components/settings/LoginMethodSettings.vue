<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import EntraSettings from './EntraSettings.vue'
import CompanySsoSettings from './CompanySsoSettings.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { absoluteUrl } from '@/utils/base'
import type { AppSettings, CompanySsoSettings as CompanySso, LoginMethod, LoginSettings } from '@/api/types'

/** 管理員：「登入方式」——一般員工用本機帳號密碼、Microsoft Entra ID，還是公司內部登入。 */
const app = useAppStore()
const auth = useAuthStore()
const settings = ref<AppSettings>()
/** 目前生效的登入方式（已儲存） */
const active = ref<LoginSettings>()
/** 畫面上的選擇（尚未套用） */
const draft = ref<LoginSettings>()
const saving = ref(false)

const methods: { id: LoginMethod; title: string; desc: string }[] = [
  { id: 'local', title: tr('本機帳號密碼'), desc: tr('新的帳號密碼第一次登入就自動建立成一般員工，管理員也可以在「使用者」頁建立或匯入；密碼存在 FusionBI。') },
  { id: 'entraId', title: 'Microsoft Entra ID', desc: tr('用公司的 Microsoft 365 / Azure AD 帳號登入（OpenID Connect）。') },
  { id: 'companySso', title: tr('公司內部登入'), desc: tr('導到公司自己的登入頁，用拿回來的 token 呼叫驗證 API 取得身分。') },
]

onMounted(load)
async function load() {
  try {
    settings.value = await api.settings()
    active.value = { ...settings.value.login }
    draft.value = { ...settings.value.login }
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const configured = computed(() => ({
  local: true,
  entraId: !!settings.value?.entraId.tenantId && !!settings.value?.entraId.clientId,
  companySso: !!settings.value?.companySso.loginUrl && !!settings.value?.companySso.validateUrl && !!settings.value?.companySso.userIdField,
}))
const changed = computed(() => JSON.stringify(draft.value) !== JSON.stringify(active.value))
const isSso = computed(() => draft.value?.method !== 'local')
const adminUrl = computed(() => absoluteUrl('admin-login'))

async function copyAdminUrl() {
  try {
    await navigator.clipboard.writeText(adminUrl.value)
    app.notify('success', tr('已複製，建議加入瀏覽器書籤'))
  } catch {
    app.notify('info', adminUrl.value, 8000)
  }
}

async function apply() {
  if (!draft.value) return
  if (draft.value.method !== 'local' && !configured.value[draft.value.method]) {
    app.notify('info', tr('請先在下方填好這個登入方式的設定並儲存，再套用。'), 6000)
    return
  }
  if (draft.value.method !== 'local' && !draft.value.allowMemberPassword
    && !confirm(tr('套用後，一般員工只能用單一登入；帳號密碼登入只留給系統管理員。建議先用無痕視窗確認單一登入可以正常使用。確定套用？'))) return
  saving.value = true
  try {
    active.value = await api.saveLogin(draft.value)
    draft.value = { ...active.value }
    await auth.reload() // 更新登入頁要顯示的按鈕
    app.notify('success', tr('已套用：{0}。', methods.find(m => m.id === active.value!.method)!.title), 5000)
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    saving.value = false
  }
}

function companySaved(s: CompanySso) {
  if (settings.value) settings.value.companySso = s
}
async function entraSaved() {
  settings.value = await api.settings()
}
</script>

<template>
  <section v-if="settings && draft && active" class="narrow">
    <h2>{{ tr('登入方式') }}</h2>
    <p class="muted">{{ tr('選擇一般員工怎麼登入 FusionBI。') }}<b>{{ tr('有密碼的系統管理員隨時可以用帳號密碼登入') }}</b>{{ tr('，不受這裡的設定影響，所以單一登入設定錯了也不會被鎖在外面（系統會保留至少一位有密碼的管理員）。用單一登入的人被設成系統管理員後，也可以繼續用單一登入。') }}</p>

    <div class="admin-url">
      <Icon name="key" :size="16" />
      <div class="grow">
        <b>{{ tr('系統管理員登入網址') }}</b>
        <span>{{ tr('不管登入方式怎麼設定，系統管理員都能從這裡用帳號密碼登入。建議加入書籤，萬一單一登入出問題，還能進來修改設定。') }}</span>
        <code>{{ adminUrl }}</code>
      </div>
      <button class="btn sm" @click="copyAdminUrl"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
    </div>

    <div class="methods">
      <label v-for="m in methods" :key="m.id" class="method" :class="{ on: draft.method === m.id }">
        <input v-model="draft.method" type="radio" :value="m.id" />
        <div>
          <b>{{ m.title }}</b>
          <span v-if="active.method === m.id" class="pill ok">{{ tr('使用中') }}</span>
          <span v-else-if="!configured[m.id]" class="pill">{{ tr('尚未設定') }}</span>
          <p>{{ m.desc }}</p>
        </div>
      </label>
    </div>

    <div v-if="isSso" class="opts">
      <label class="check">
        <input v-model="draft.allowMemberPassword" type="checkbox" />
        <div>
          <b>{{ tr('一般員工也可以用帳號密碼登入') }}</b>
          <span>{{ tr('關閉（建議）：登入頁只有單一登入按鈕，帳號密碼登入只留給系統管理員（點「系統管理員登入」）。開啟：兩種都可以，適合過渡期。') }}</span>
        </div>
      </label>
      <label class="check">
        <input v-model="draft.autoRedirect" type="checkbox" />
        <div>
          <b>{{ tr('打開登入頁時直接轉到單一登入') }}</b>
          <span>{{ tr('員工不用多按一次按鈕。系統管理員改用') }} <code>{{ adminUrl }}</code> {{ tr('進入帳號密碼登入；登入失敗或剛登出時不會自動轉。') }}</span>
        </div>
      </label>
    </div>

    <div class="apply">
      <button class="btn primary" :disabled="saving || !changed" @click="apply">{{ tr('套用登入方式') }}</button>
      <span v-if="changed" class="muted small"><Icon name="info" :size="12" /> {{ tr('選擇還沒套用') }}</span>
    </div>

    <template v-if="draft.method === 'entraId'">
      <h3>{{ tr('Microsoft Entra ID 設定') }}</h3>
      <EntraSettings @saved="entraSaved" />
    </template>
    <template v-else-if="draft.method === 'companySso'">
      <h3>{{ tr('公司內部登入設定') }}</h3>
      <CompanySsoSettings :initial="settings.companySso" @saved="companySaved" />
    </template>
  </section>
</template>

<style scoped>
.narrow { max-width: 820px; }
.narrow > p { line-height: 1.7; }
h3 { font-size: 15px; margin: 22px 0 6px; }
.methods { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; margin: 12px 0; }
.method { display: flex; gap: 8px; align-items: flex-start; border: 1px solid var(--line); background: #fff; padding: 10px 12px; cursor: pointer; font-size: 13px; line-height: 1.6; }
.method.on { border-color: #252423; box-shadow: 0 0 0 1px #252423; }
.method input { margin-top: 4px; }
.method p { margin: 2px 0 0; color: var(--fg-2); font-size: 12px; }
.pill { font-size: 11px; padding: 0 6px; margin-left: 6px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); }
.pill.ok { background: #DFF6DD; color: #0B5A08; }
.opts { background: #fff; border: 1px solid var(--line); padding: 10px 14px; display: flex; flex-direction: column; gap: 8px; }
.check { display: flex; gap: 10px; align-items: flex-start; font-size: 13px; line-height: 1.6; cursor: pointer; }
.check input { margin-top: 4px; }
.check div { display: flex; flex-direction: column; }
.check span { color: var(--fg-2); font-size: 12px; }
.check code { background: #F3F2F1; padding: 0 4px; word-break: break-all; }
.admin-url { display: flex; gap: 10px; align-items: flex-start; background: #F3F9FD; border: 1px solid #C7E0F4; padding: 10px 14px; margin: 12px 0; font-size: 13px; line-height: 1.6; }
.admin-url :deep(svg) { color: #0F6CBD; margin-top: 3px; flex: none; }
.admin-url .grow { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.admin-url span { color: var(--fg-2); font-size: 12px; }
.admin-url code { margin-top: 4px; font-size: 12px; word-break: break-all; }
.apply { display: flex; gap: 10px; align-items: center; margin: 12px 0 4px; }
/* 窄螢幕：登入方式一個一列 */
@media (max-width: 900px) { .methods { grid-template-columns: 1fr; } }
@media (max-width: 600px) { .admin-url { flex-wrap: wrap; } .apply { flex-wrap: wrap; } }
</style>
