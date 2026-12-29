<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import { absoluteUrl } from '@/utils/base'
import type { EntraIdSettings } from '@/api/types'

/** 管理員：Microsoft Entra ID（Azure AD）單一登入設定。存檔後立即生效。 */
const emit = defineEmits<{ saved: [] }>()
const app = useAppStore()
const auth = useAuthStore()
const form = ref<EntraIdSettings>()
const saving = ref(false)
const testing = ref(false)
const test = ref<{ ok: boolean; message: string; redirectUri: string }>()
const showAdvanced = ref(false)

onMounted(async () => {
  try {
    form.value = (await api.settings()).entraId
    showAdvanced.value = form.value.mode === 'web' || form.value.authority !== 'https://login.microsoftonline.com'
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
})

/** 要填到 Azure「應用程式註冊 → 驗證 → 重新導向 URI」的網址 */
// SPA 模式由前端頁面接收登入結果，Web 模式由後端 API 接收
const autoRedirectUri = computed(() => absoluteUrl(form.value?.mode === 'web' ? 'api/auth/entra/callback' : 'auth/entra/callback'))
const redirectUri = computed(() => form.value?.redirectUri?.trim() || autoRedirectUri.value)
const platform = computed(() => (form.value?.mode === 'web' ? 'Web' : tr('單一頁面應用程式（SPA）')))
const ready = computed(() => !!form.value?.tenantId.trim() && !!form.value?.clientId.trim() && (form.value?.mode !== 'web' || !!form.value?.clientSecret))

function setMode(mode: 'spa' | 'web') {
  if (!form.value || form.value.mode === mode) return
  form.value.mode = mode
  form.value.redirectUri = '' // 兩種模式的回傳網址路徑不同，切換時改回自動產生
  test.value = undefined
}

async function copy(text: string) {
  try {
    await navigator.clipboard.writeText(text)
    app.notify('success', tr('已複製'))
  } catch {
    app.notify('info', text, 8000)
  }
}

async function runTest() {
  if (!form.value) return
  testing.value = true
  test.value = undefined
  try {
    test.value = await api.testEntra(form.value)
  } catch (e) {
    test.value = { ok: false, message: errorMessage(e), redirectUri: redirectUri.value }
  } finally {
    testing.value = false
  }
}

async function save() {
  if (!form.value) return
  saving.value = true
  try {
    form.value = await api.saveEntra(form.value)
    auth.entra = { ...auth.entra, enabled: form.value.enabled, buttonText: form.value.buttonText }
    app.notify('success', form.value.enabled ? tr('已儲存，登入頁的 Microsoft 登入立即使用新設定。') : tr('已儲存。要讓員工用 Microsoft 帳號登入，請在上方把登入方式切換成「Microsoft Entra ID」。'), 6000)
    emit('saved')
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section v-if="form">
    <p class="muted">
      {{ tr('一般員工用公司的 Microsoft 365 / Azure AD 帳號登入。設定存檔後立即生效，不需重新啟動。') }}
    </p>

    <div class="step">
      <div class="step-head">{{ tr('① 回傳網址：在 Azure 註冊應用程式時，填到「重新導向 URI」，平台選「{0}」', platform) }}</div>
      <label class="field"><span>{{ tr('回傳網址（留空 = 依目前網址自動產生）') }}</span>
        <input v-model="form.redirectUri" :placeholder="autoRedirectUri" />
      </label>
      <div class="copyrow">
        <code>{{ redirectUri }}</code>
        <button class="btn sm" @click="copy(redirectUri)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
      </div>
      <div class="muted small">
        {{ tr('上面是實際會使用的網址，Azure 上登記的必須完全一樣。一般留空即可；以下情況才需要自己填： 經過反向代理或負載平衡器、對外網域和伺服器看到的不同、或想固定成正式網域。 正式環境必須是 https（localhost 例外）。詳細步驟見 docs/entra-id.md。') }}
      </div>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('② 填入 Azure 應用程式註冊的資訊') }}</div>
      <label class="field"><span>{{ tr('目錄（租用戶）識別碼') }}</span>
        <input v-model="form.tenantId" :placeholder="tr('例如 72f988bf-86f1-41af-91ab-2d7cd011db47 或 contoso.onmicrosoft.com')" />
      </label>
      <label class="field"><span>{{ tr('應用程式（用戶端）識別碼') }}</span>
        <input v-model="form.clientId" :placeholder="tr('例如 11111111-2222-3333-4444-555555555555')" />
      </label>
      <label v-if="form.mode === 'web'" class="field"><span>{{ tr('用戶端密碼（Client secret 的「值」，不是識別碼）') }}</span>
        <input v-model="form.clientSecret" type="password" autocomplete="off" :placeholder="tr('貼上用戶端密碼的值')" />
      </label>
      <p v-else class="muted small">{{ tr('SPA 模式不需要用戶端密碼。') }}</p>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('③ 登入規則') }}</div>
      <label class="check">
        <input v-model="form.autoCreateUsers" type="checkbox" />
        <div>
          <b>{{ tr('第一次登入時自動建立帳號') }}</b>
          <span>{{ tr('開啟：公司內任何人用 Microsoft 帳號登入就會自動建立「一般員工」帳號。關閉：只有管理員在「使用者」頁事先建立的帳號可以登入（帳號名稱填對方的公司 email，例如 amy@contoso.com）。') }}</span>
        </div>
      </label>
      <label class="field"><span>{{ tr('只允許這些 email 網域（選填，逗號分隔）') }}</span>
        <input v-model="form.allowedDomains" :placeholder="tr('例如 contoso.com, contoso.com.tw；留空表示不限制')" />
      </label>
      <label class="field"><span>{{ tr('登入按鈕文字') }}</span>
        <input v-model="form.buttonText" />
      </label>
      <p class="muted small">{{ tr('管理員事先建立、帳號名稱等於對方 email 的員工帳號，第一次用 Microsoft 登入時會自動綁定。') }}{{ tr('用 Microsoft 登入建立的帳號被設成系統管理員後，也可以繼續用 Microsoft 登入；本機建立的系統管理員帳號不會自動綁定，仍用帳號密碼登入。') }}</p>
    </div>

    <button class="link small" @click="showAdvanced = !showAdvanced">{{ showAdvanced ? tr('收起進階設定') : tr('進階設定') }}</button>
    <div v-if="showAdvanced" class="step">
      <div class="step-head">{{ tr('登入模式') }}</div>
      <div class="modes">
        <label class="mode" :class="{ on: form.mode === 'spa' }">
          <input type="radio" :checked="form.mode === 'spa'" @change="setMode('spa')" />
          <div>
            <b>{{ tr('SPA（預設，免用戶端密碼）') }}</b>
            <span>{{ tr('瀏覽器用 PKCE 向 Microsoft 取得 ID token，交給 FusionBI 後端驗證簽章後登入。Azure 平台選「單一頁面應用程式」。') }}</span>
          </div>
        </label>
        <label class="mode" :class="{ on: form.mode === 'web' }">
          <input type="radio" :checked="form.mode === 'web'" @change="setMode('web')" />
          <div>
            <b>{{ tr('Web（需要用戶端密碼）') }}</b>
            <span>{{ tr('公司規定 token 不得經過瀏覽器時才需要。Azure 平台選「Web」，並產生用戶端密碼。') }}</span>
          </div>
        </label>
      </div>
      <label class="field"><span>{{ tr('登入服務位址（中國區、政府雲才需要修改）') }}</span>
        <input v-model="form.authority" />
      </label>
    </div>

    <div v-if="test" class="result" :class="test.ok ? 'ok' : 'bad'">
      {{ test.ok ? '✓ ' : '✕ ' }}{{ test.message }}
    </div>

    <div class="actions">
      <button class="btn" :disabled="testing || !ready" @click="runTest">
        <span v-if="testing" class="spinner sm" /> {{ tr('測試設定') }}
      </button>
      <button class="btn primary" :disabled="saving" @click="save">{{ tr('儲存') }}</button>
    </div>
    <p class="muted small">{{ tr('「測試設定」會確認租用戶存在、能取得 Microsoft 的登入設定；Azure 上的回傳網址與平台是否設定正確，要實際登入一次才能確認（建議先開無痕視窗試登入）。') }}</p>
  </section>
</template>

<style scoped>
section > p { line-height: 1.7; }
.switch, .check { display: flex; gap: 10px; align-items: flex-start; padding: 10px 12px; border: 1px solid var(--line); background: #fff; font-size: 13px; line-height: 1.6; cursor: pointer; margin: 12px 0; }
.switch.on { border-color: #F2C811; background: #FFFBEA; }
.switch input, .check input { margin-top: 4px; }
.switch div, .check div { display: flex; flex-direction: column; }
.switch span, .check span { color: var(--fg-2); font-size: 12px; }
.check { margin: 0 0 10px; }
.step { background: #fff; border: 1px solid var(--line); padding: 14px 16px; margin-bottom: 12px; display: flex; flex-direction: column; gap: 8px; }
.step-head { font-weight: 600; font-size: 13px; }
.copyrow { display: flex; gap: 8px; align-items: center; }
.copyrow code { flex: 1; background: #F3F2F1; padding: 6px 10px; font-size: 12px; word-break: break-all; }
.field input { width: 100%; box-sizing: border-box; }
.link { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0; margin-bottom: 12px; }
.result { padding: 8px 12px; font-size: 13px; margin-bottom: 12px; }
.result.ok { background: #DFF6DD; color: #0B5A08; }
.result.bad { background: #FDE7E9; color: #A4262C; }
.actions { display: flex; gap: 8px; }
.modes { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.mode { display: flex; gap: 8px; align-items: flex-start; border: 1px solid var(--line); padding: 10px 12px; cursor: pointer; font-size: 13px; line-height: 1.6; }
.mode.on { border-color: #252423; box-shadow: 0 0 0 1px #252423; }
.mode input { margin-top: 4px; }
.mode div { display: flex; flex-direction: column; }
.mode span { color: var(--fg-2); font-size: 12px; }
@media (max-width: 700px) { .modes { grid-template-columns: 1fr; } .copyrow, .actions { flex-wrap: wrap; } }
</style>
