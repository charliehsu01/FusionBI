<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { absoluteUrl, withBase } from '@/utils/base'
import type { CompanySsoCookieCheck, CompanySsoProbe, CompanySsoProbeResult, CompanySsoSettings } from '@/api/types'

/**
 * 管理員：公司內部登入（自訂 token 驗證）。
 * 導到公司登入頁 → 登入中心把 token 放在 cookie 或網址參數 → 後端用 token 呼叫驗證 API → 從 JSON 取出帳號。
 */
const props = defineProps<{ initial: CompanySsoSettings }>()
const emit = defineEmits<{ saved: [CompanySsoSettings] }>()
const app = useAppStore()
const route = useRoute()
const router = useRouter()

const form = ref<CompanySsoSettings>(JSON.parse(JSON.stringify(props.initial)) as CompanySsoSettings)
const saving = ref(false)
const error = ref<string>()
const token = ref('')
const testing = ref(false)
const test = ref<{ ok: boolean; message: string; result?: CompanySsoProbe | null }>()
const probe = ref<CompanySsoProbeResult>()
const cookieCheck = ref<CompanySsoCookieCheck>()
const checkingCookie = ref(false)
/** 要顯示的測試結果：實際登入測試優先，其次是貼 token 的測試 */
const shown = computed<CompanySsoProbe | null>(() =>
  cookieCheck.value ? cookieCheck.value.result ?? null
    : probe.value ? (probe.value.tokenFound ? probe.value.result : null)
      : test.value?.result ?? null)
const outcome = computed(() =>
  cookieCheck.value ? cookieCheck.value.result ?? (cookieCheck.value.apiProblem ? { ok: false, message: cookieCheck.value.apiProblem } : null)
    : probe.value ? (probe.value.tokenFound ? probe.value.result : null)
      : test.value ?? null)
/** 最近一次測試回應中所有欄位，給下方欄位輸入框當建議 */
const fields = computed(() => (probe.value?.result.values ?? test.value?.result?.values ?? []).map(v => v.path))

/** 回應欄位可以指定的用途 */
const roles = [
  { key: 'userIdField', label: tr('帳號') },
  { key: 'displayNameField', label: tr('姓名') },
  { key: 'emailField', label: 'Email' },
  { key: 'successField', label: tr('成功') },
  { key: 'messageField', label: tr('訊息') },
] as const
type RoleKey = (typeof roles)[number]['key']

/** 點一下指定用途；再點一次取消。「成功」會一併帶入這次的值當作成功時的值。 */
function assign(role: RoleKey, path: string, value: string) {
  if (form.value[role] === path) {
    form.value[role] = ''
    return
  }
  form.value[role] = path
  if (role === 'successField') form.value.successValue = value
}

const autoCallback = computed(() => absoluteUrl('api/auth/sso/callback'))
const callbackUrl = computed(() => form.value.callbackUrl.trim() || autoCallback.value)
const loginPreview = computed(() => {
  const url = form.value.loginUrl.trim()
  if (!url) return ''
  if (url.includes('{returnUrl}')) return url.replace('{returnUrl}', encodeURIComponent(callbackUrl.value))
  const p = form.value.returnUrlParameter.trim()
  return p ? `${url}${url.includes('?') ? '&' : '?'}${p}=${encodeURIComponent(callbackUrl.value)}` : url
})
/** 有填 http:// 網址（包括 localhost）：要勾選「允許使用 http」才能存 */
const usesHttp = computed(() =>
  [form.value.loginUrl, form.value.validateUrl, form.value.logoutUrl, form.value.callbackUrl]
    .some(u => /^http:\/\//i.test(u.trim())))
const ready = computed(() => !!form.value.loginUrl.trim() && !!form.value.validateUrl.trim() && !!form.value.userIdField.trim() && !!form.value.tokenName.trim())
const saved = computed(() => JSON.stringify(form.value) === JSON.stringify(props.initial))

/** 常見的驗證 API 寫法：一鍵帶入，再依公司實際情況修改 */
const templates = [
  { key: 'query', title: tr('網址帶 token（GET）'), apply: (f: CompanySsoSettings) => Object.assign(f, { validateMethod: 'get', validateUrl: 'https://sso.company.com/api/validate?token={token}', validateBody: '', validateHeaders: [] }) },
  { key: 'bearer', title: tr('Bearer 標頭（GET）'), apply: (f: CompanySsoSettings) => Object.assign(f, { validateMethod: 'get', validateUrl: 'https://sso.company.com/api/userinfo', validateBody: '', validateHeaders: [{ name: 'Authorization', value: 'Bearer {token}', secret: false }] }) },
  { key: 'post', title: tr('POST JSON + API 金鑰'), apply: (f: CompanySsoSettings) => Object.assign(f, { validateMethod: 'post', bodyFormat: 'json', validateUrl: 'https://sso.company.com/api/token/verify', validateBody: '{"token":"{token}","appId":"fusionbi"}', validateHeaders: [{ name: 'X-Api-Key', value: '${SSO_API_KEY}', secret: true }] }) },
] as const

function useTemplate(t: (typeof templates)[number]) {
  if (form.value.validateUrl && !confirm(tr('用「{0}」的範本取代目前的驗證 API 設定？', t.title))) return
  t.apply(form.value)
}

onMounted(async () => {
  // 「實際登入測試」完成後，後端導回 /settings?tab=sso&ssoProbe=…
  const id = route.query.ssoProbe
  const err = route.query.ssoProbeError
  if (typeof err === 'string') error.value = err
  if (typeof id === 'string') {
    try {
      probe.value = await api.companySsoProbe(id)
    } catch {
      error.value = tr('找不到測試結果（超過 10 分鐘或已重新整理），請再測一次。')
    }
  }
  if (id || err) void router.replace({ query: { tab: 'sso' } })
})

async function copy(text: string) {
  try {
    await navigator.clipboard.writeText(text)
    app.notify('success', tr('已複製'))
  } catch {
    app.notify('info', text, 8000)
  }
}

/** 檢查這個瀏覽器帶給 FusionBI 的 cookie（先在同一個瀏覽器登入公司系統）；找到就直接拿來測驗證 API */
async function checkCookie() {
  checkingCookie.value = true
  test.value = undefined
  probe.value = undefined
  cookieCheck.value = undefined
  try {
    cookieCheck.value = await api.checkCompanySsoCookie(form.value)
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    checkingCookie.value = false
  }
}

async function runTest() {
  testing.value = true
  test.value = undefined
  probe.value = undefined
  cookieCheck.value = undefined
  try {
    test.value = await api.testCompanySso(form.value, token.value)
  } catch (e) {
    test.value = { ok: false, message: errorMessage(e) }
  } finally {
    testing.value = false
  }
}

/** 實際走一次登入：用目前「已儲存」的設定，結果回到這一頁顯示，不會用那個身分登入 */
function realTest() {
  cookieCheck.value = undefined
  if (!saved.value) { app.notify('info', tr('請先儲存，再用實際登入測試。')); return }
  window.location.href = withBase('api/auth/sso/login?probe=true')
}

async function save() {
  saving.value = true
  error.value = undefined
  try {
    form.value = await api.saveCompanySso(form.value)
    emit('saved', JSON.parse(JSON.stringify(form.value)) as CompanySsoSettings)
    app.notify('success', tr('已儲存公司內部登入設定。'), 5000)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    saving.value = false
  }
}

const pretty = (body?: string | null) => {
  if (!body) return ''
  try { return JSON.stringify(JSON.parse(body), null, 2) } catch { return body }
}
</script>

<template>
  <section>
    <p class="muted">
      {{ tr('給公司自己建置的登入中心：員工按「{0}」→ 到公司登入頁登入 → 登入中心把 token 交回來 → FusionBI 後端拿 token 呼叫公司的驗證 API，取得帳號與姓名後登入。用公司帳號登入的人被設成系統管理員後，也可以繼續用公司帳號登入。', form.buttonText || tr('使用公司帳號登入')) }}
    </p>

    <datalist id="sso-fields"><option v-for="f in fields" :key="f" :value="f" /></datalist>

    <div class="step">
      <div class="step-head">{{ tr('① 公司登入頁') }}</div>
      <label class="field"><span>{{ tr('登入頁網址') }}</span>
        <input v-model="form.loginUrl" placeholder="https://sso.company.com/login" spellcheck="false" />
      </label>
      <div class="row">
        <label class="field"><span>{{ tr('回傳網址的參數名稱（留空 = 不帶）') }}</span>
          <input v-model="form.returnUrlParameter" placeholder="returnUrl" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('固定回傳網址（選填，經過反向代理時才需要）') }}</span>
          <input v-model="form.callbackUrl" :placeholder="autoCallback" spellcheck="false" />
        </label>
      </div>
      <div class="muted small">{{ tr('登入中心登入完要導回這個網址（有些登入中心要先把它登記在白名單）：') }}</div>
      <div class="copyrow">
        <code>{{ callbackUrl }}</code>
        <button class="btn sm" @click="copy(callbackUrl)"><Icon name="copy" :size="12" /> {{ tr('複製') }}</button>
      </div>
      <div v-if="loginPreview" class="muted small">{{ tr('實際會轉到：') }}<code class="wrap">{{ loginPreview }}</code></div>
      <div class="muted small">{{ tr('參數名稱不固定的登入中心，可以在登入頁網址裡寫') }} <code>{returnUrl}</code> {{ tr('指定位置，例如') }} <code>https://sso.company.com/login/{returnUrl}</code>。</div>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('② 登入中心把 token 放在哪裡') }}</div>
      <div class="modes">
        <label class="mode" :class="{ on: form.tokenSource === 'cookie' }">
          <input v-model="form.tokenSource" type="radio" value="cookie" />
          <div>
            <b>Cookie</b>
            <span>{{ tr('登入中心把 token 寫在共用上層網域的 cookie（例如設在 .company.com）。FusionBI 必須放在同一個上層網域，例如 bi.company.com 才讀得到。') }}</span>
          </div>
        </label>
        <label class="mode" :class="{ on: form.tokenSource === 'query' }">
          <input v-model="form.tokenSource" type="radio" value="query" />
          <div>
            <b>{{ tr('網址參數 / 表單') }}</b>
            <span>{{ tr('登入中心導回時帶') }} <code>?token=…</code>{{ tr('，或用表單 POST 回來。不同網域也能用；登入一定要從 FusionBI 出發（防止別人拿自己的 token 做成連結）。') }}</span>
          </div>
        </label>
      </div>
      <label class="field"><span>{{ form.tokenSource === 'cookie' ? tr('Cookie 名稱') : tr('參數名稱') }}</span>
        <input v-model="form.tokenName" :placeholder="form.tokenSource === 'cookie' ? 'SSO_TOKEN' : 'token'" spellcheck="false" />
      </label>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('③ 驗證 API：用 token 換身分') }}</div>
      <div class="templates">
        <span class="muted small">{{ tr('常見寫法：') }}</span>
        <button v-for="t in templates" :key="t.key" class="btn sm" @click="useTemplate(t)">{{ t.title }}</button>
      </div>
      <div class="row method">
        <label class="field"><span>{{ tr('方法') }}</span>
          <select v-model="form.validateMethod"><option value="get">GET</option><option value="post">POST</option></select>
        </label>
        <label class="field grow"><span>{{ tr('網址') }}</span>
          <input v-model="form.validateUrl" placeholder="https://sso.company.com/api/validate?token={token}" spellcheck="false" />
        </label>
      </div>
      <div class="field">
        <span>{{ tr('標頭（選填）') }}</span>
        <div v-for="(h, i) in form.validateHeaders" :key="i" class="pair">
          <input v-model="h.name" :placeholder="tr('名稱，例如 Authorization')" spellcheck="false" />
          <input v-model="h.value" :type="h.secret ? 'password' : 'text'" :placeholder="tr('值，例如 Bearer {token}')" spellcheck="false" autocomplete="off" />
          <label class="small"><input v-model="h.secret" type="checkbox" /> {{ tr('機密') }}</label>
          <button class="btn-icon sm" @click="form.validateHeaders.splice(i, 1)"><Icon name="close" :size="12" /></button>
        </div>
        <button class="btn sm add" @click="form.validateHeaders.push({ name: '', value: '', secret: false })"><Icon name="plus" :size="12" /> {{ tr('新增標頭') }}</button>
      </div>
      <template v-if="form.validateMethod === 'post'">
        <div class="row">
          <label class="field grow"><span>{{ tr('內容') }}</span>
            <textarea v-model="form.validateBody" class="code" rows="3" spellcheck="false" :placeholder="form.bodyFormat === 'json' ? '{&quot;token&quot;:&quot;{token}&quot;}' : 'token={token}&app=bi'" />
          </label>
          <label class="field"><span>{{ tr('格式') }}</span>
            <select v-model="form.bodyFormat"><option value="json">JSON</option><option value="form">{{ tr('表單') }}</option></select>
          </label>
        </div>
      </template>
      <label class="check" :class="{ warn: usesHttp && !form.allowHttp }">
        <input v-model="form.allowHttp" type="checkbox" />
        <div>
          <b>{{ tr('允許使用 http（公司內網 / 本機測試）') }}</b>
          <span>{{ tr('公司內網的登入中心或驗證 API 沒有 https 時勾選（登入頁、驗證 API、登出頁都適用）。http 的 token 和身分資料是明文傳送，只建議在公司內網使用。') }}</span>
          <span v-if="usesHttp && !form.allowHttp" class="warn-text">{{ tr('目前有 http:// 的網址，要勾選這個才能儲存與測試。') }}</span>
        </div>
      </label>
      <div class="row">
        <label class="field narrowfield"><span>{{ tr('逾時（秒）') }}</span>
          <input v-model.number="form.timeoutSeconds" type="number" min="3" max="120" />
        </label>
      </div>
      <p class="muted small">
        {{ tr('網址、標頭、內容裡可以寫') }} <code>{token}</code>{{ tr('（這次的 token）、') }}<code>{ip}</code>{{ tr('（使用者 IP），以及') }} <code>{{ tr('${環境變數}') }}</code>{{ tr('（例如') }} <code>${SSO_API_KEY}</code>{{ tr('，實際值放在 .env）。') }}
        <code>{token}</code> {{ tr('會自動依位置編碼；JSON 裡請寫在引號中：') }}<code>"token":"{token}"</code>{{ tr('。標記「機密」的值加密後才存檔。') }}
      </p>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('④ 回應欄位：驗證 API 回傳的 JSON 裡，哪個欄位是什麼') }}</div>
      <p class="muted small">{{ tr('用 . 分隔巢狀欄位，例如') }} <code>data.user.empNo</code>{{ tr('；陣列用數字，例如') }} <code>items.0.id</code>{{ tr('。不確定的話，先用下方的測試看實際回傳內容。') }}</p>
      <div class="grid">
        <label class="field"><span>{{ tr('帳號（必填，每次登入都一樣的值）') }}</span>
          <input v-model="form.userIdField" list="sso-fields" :placeholder="tr('例如 data.empNo')" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('姓名（選填）') }}</span>
          <input v-model="form.displayNameField" list="sso-fields" :placeholder="tr('例如 data.name')" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('Email（選填）') }}</span>
          <input v-model="form.emailField" list="sso-fields" :placeholder="tr('例如 data.email')" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('錯誤訊息（選填，失敗時顯示在登入頁）') }}</span>
          <input v-model="form.messageField" list="sso-fields" :placeholder="tr('例如 message')" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('成功欄位（選填，留空 = HTTP 200 就算成功）') }}</span>
          <input v-model="form.successField" list="sso-fields" :placeholder="tr('例如 code 或 success')" spellcheck="false" />
        </label>
        <label class="field"><span>{{ tr('成功時的值') }}</span>
          <input v-model="form.successValue" :disabled="!form.successField" :placeholder="tr('例如 0 或 true')" spellcheck="false" />
        </label>
      </div>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('⑤ 登入規則') }}</div>
      <label class="check">
        <input v-model="form.autoCreateUsers" type="checkbox" />
        <div>
          <b>{{ tr('第一次登入時自動建立帳號') }}</b>
          <span>{{ tr('開啟：公司帳號第一次登入就建立「一般員工」帳號。關閉：只有管理員在「使用者」頁事先建立、帳號名稱等於公司帳號的人能登入（第一次登入時自動綁定）。') }}</span>
        </div>
      </label>
      <div class="row">
        <label class="field"><span>{{ tr('登入按鈕文字') }}</span>
          <input v-model="form.buttonText" :placeholder="tr('使用公司帳號登入')" />
        </label>
        <label class="field"><span>{{ tr('公司登出頁（選填）') }}</span>
          <input v-model="form.logoutUrl" placeholder="https://sso.company.com/logout" spellcheck="false" />
        </label>
      </div>
      <p class="muted small">{{ tr('有填登出頁時，員工在 FusionBI 登出會一併轉到公司登出頁；網址裡可以寫') }} <code>{returnUrl}</code> {{ tr('代表 FusionBI 登入頁。沒填的話，公司登入中心還登入著，下次按登入會直接進來。') }}</p>
    </div>

    <div class="step">
      <div class="step-head">{{ tr('測試') }}</div>
      <div class="row">
        <label class="field grow"><span>{{ tr('貼一個 token 測試驗證 API（例如從瀏覽器開發者工具複製的 cookie 值；不會存檔）') }}</span>
          <input v-model="token" type="password" autocomplete="off" spellcheck="false" />
        </label>
        <button class="btn testbtn" :disabled="testing || !token.trim()" @click="runTest">
          <span v-if="testing" class="spinner sm" /> {{ tr('用 token 測試') }}
        </button>
      </div>
      <div v-if="form.tokenSource === 'cookie'" class="row">
        <button class="btn" :disabled="checkingCookie || !form.tokenName.trim()" @click="checkCookie">
          <span v-if="checkingCookie" class="spinner sm" /> {{ tr('檢查這個瀏覽器的 cookie') }}
        </button>
        <span class="muted small">{{ tr('先在這個瀏覽器登入公司系統（例如打開公司入口網站），再回來按這裡：看 FusionBI 收不收得到 cookie「{0}」，收到就直接用它測驗證 API。只顯示 cookie 名稱，不會顯示值。', form.tokenName || '…') }}</span>
      </div>
      <div class="row">
        <button class="btn" :disabled="!ready" @click="realTest">{{ tr('實際登入測試') }}</button>
        <span class="muted small">{{ tr('用已儲存的設定實際走一次：轉到公司登入頁 → 導回這裡顯示驗證 API 的回傳內容。不會用那個身分登入，你仍是管理員。') }}</span>
      </div>

      <div v-if="cookieCheck" class="probe">
        <div v-if="cookieCheck.found" class="result ok">
          {{ tr('✓ 這個瀏覽器有把 cookie「{0}」帶給 FusionBI（{1}），長度 {2} 個字元。{3}', cookieCheck.tokenName, cookieCheck.host, cookieCheck.tokenLength, cookieCheck.result ? tr('下面是用它呼叫驗證 API 的結果。') : '') }}
        </div>
        <div v-else class="result bad">
          {{ tr('✕ 這個瀏覽器送到 FusionBI（{0}）的請求裡，沒有 cookie「{1}」。', cookieCheck.host, cookieCheck.tokenName) }}
          <div class="small">
            {{ tr('收到的 cookie：') }}<code v-for="c in cookieCheck.cookieNames" :key="c">{{ c }}</code><span v-if="!cookieCheck.cookieNames.length">{{ tr('（沒有）') }}</span>
          </div>
          <div class="small">
            {{ tr('可能的原因：還沒在這個瀏覽器登入公司系統；登入中心把 cookie 設在別的網域（要設在 FusionBI 所在的上層網域，例如') }} <code>.company.com</code>{{ tr('，FusionBI 放在') }} <code>bi.company.com</code>{{ tr('）； 或 cookie 只限特定路徑。') }}<template v-if="cookieCheck.host === 'localhost' || cookieCheck.host === '127.0.0.1'">{{ tr('目前用 {0} 開啟，公司的 cookie 不會送到這裡，部署到公司網域後再測。', cookieCheck.host) }}</template>
          </div>
        </div>
      </div>
      <div v-if="probe" class="probe">
        <div v-if="!probe.tokenFound" class="result bad">
          {{ tr('✕ 登入中心導回來時沒有找到{0}「{1}」。', probe.tokenSource === 'Cookie' ? ' cookie' : tr('參數'), probe.tokenName) }}
          <div class="small">
            {{ tr('收到的 cookie：') }}<code v-for="c in probe.cookieNames" :key="c">{{ c }}</code><span v-if="!probe.cookieNames.length">{{ tr('（沒有）') }}</span>
            {{ tr('；網址 / 表單參數：') }}<code v-for="p in probe.parameterNames" :key="p">{{ p }}</code><span v-if="!probe.parameterNames.length">{{ tr('（沒有）') }}</span>
          </div>
          <div class="small">{{ tr('cookie 模式要確認登入中心把 cookie 設在 FusionBI 所在的上層網域；也可以改用網址參數。') }}</div>
        </div>
      </div>
      <div v-if="outcome" class="result" :class="outcome.ok ? 'ok' : 'bad'">
        <span class="pre">{{ outcome.ok ? '✓' : '✕' }} {{ outcome.message }}</span>
        <span v-if="shown?.statusCode" class="small">（HTTP {{ shown.statusCode }}，{{ shown.elapsedMs }} ms）</span>
      </div>
      <div v-if="shown?.body" class="body">
        <div class="muted small">{{ tr('驗證 API 回傳的內容{0}：', shown.bodyTruncated ? tr('（太長，只顯示前面）') : '') }}</div>
        <pre>{{ pretty(shown.body) }}</pre>
        <template v-if="shown.values.length">
          <div class="muted small">{{ tr('解析出來的欄位：點右邊的按鈕，直接填到上方 ④ 回應欄位（再點一次取消）。') }}</div>
          <table class="fields">
            <thead><tr><th>{{ tr('欄位') }}</th><th>{{ tr('值') }}</th><th>{{ tr('設為') }}</th></tr></thead>
            <tbody>
              <tr v-for="v in shown.values" :key="v.path">
                <td><code>{{ v.path }}</code></td>
                <td class="val" :title="v.value">{{ v.value === '' ? tr('（空白）') : v.value }}</td>
                <td class="roles">
                  <button v-for="r in roles" :key="r.key" class="chip" :class="{ on: form[r.key] === v.path }" @click="assign(r.key, v.path, v.value)">{{ r.label }}</button>
                </td>
              </tr>
            </tbody>
          </table>
        </template>
      </div>
    </div>

    <div v-if="error" class="result bad pre">{{ error }}</div>
    <div class="actions">
      <button class="btn primary" :disabled="saving || !ready" @click="save">{{ tr('儲存') }}</button>
      <span v-if="!ready" class="muted small">{{ tr('請填寫登入頁網址、token 名稱、驗證 API 網址與帳號欄位。') }}</span>
    </div>
  </section>
</template>

<style scoped>
section > p { line-height: 1.7; }
.step { background: #fff; border: 1px solid var(--line); padding: 14px 16px; margin-bottom: 12px; display: flex; flex-direction: column; gap: 8px; }
.step-head { font-weight: 600; font-size: 13px; }
.field { display: flex; flex-direction: column; gap: 3px; min-width: 0; flex: 1; }
.field input, .field select, .field textarea { width: 100%; box-sizing: border-box; }
.row { display: flex; gap: 10px; align-items: flex-end; }
.row .grow { flex: 3; }
.row.method .field:first-child { flex: 0 0 90px; }
.narrowfield { flex: 0 0 120px; }
.grid { display: grid; grid-template-columns: 1fr 1fr; gap: 8px 12px; }
.copyrow { display: flex; gap: 8px; align-items: center; }
.copyrow code { flex: 1; background: #F3F2F1; padding: 6px 10px; font-size: 12px; word-break: break-all; }
code.wrap { word-break: break-all; }
.modes { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
.mode { display: flex; gap: 8px; align-items: flex-start; border: 1px solid var(--line); padding: 10px 12px; cursor: pointer; font-size: 13px; line-height: 1.6; }
.mode.on { border-color: #252423; box-shadow: 0 0 0 1px #252423; }
.mode input { margin-top: 4px; }
.mode div { display: flex; flex-direction: column; }
.mode span { color: var(--fg-2); font-size: 12px; }
.templates { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; }
.pair { display: flex; gap: 6px; align-items: center; margin-bottom: 4px; }
.pair input { flex: 1; min-width: 0; }
.pair label { white-space: nowrap; display: flex; align-items: center; gap: 3px; }
.add { align-self: flex-start; }
textarea.code { font-family: var(--mono, ui-monospace, monospace); font-size: 12px; }
.check { display: flex; gap: 10px; align-items: flex-start; font-size: 13px; line-height: 1.6; cursor: pointer; }
.check input { margin-top: 4px; }
.check div { display: flex; flex-direction: column; }
.check span { color: var(--fg-2); font-size: 12px; }
.check.warn { background: #FFF4CE; padding: 6px 8px; margin: 0 -8px; }
.check .warn-text { color: #8A6100; font-weight: 600; }
.testbtn { flex: 0 0 auto; }
.result { padding: 8px 12px; font-size: 13px; line-height: 1.6; }
.result.ok { background: #DFF6DD; color: #0B5A08; }
.result.bad { background: #FDE7E9; color: #A4262C; }
.result.pre, .result .pre { white-space: pre-line; }
.result.pre { margin-bottom: 12px; }
.result code { background: rgba(0, 0, 0, 0.06); padding: 0 4px; margin-right: 4px; }
.body pre { background: #F8F8F8; border: 1px solid var(--line); padding: 8px 10px; font-size: 12px; max-height: 280px; overflow: auto; margin: 4px 0; white-space: pre-wrap; word-break: break-all; }
.fields { width: 100%; border-collapse: collapse; font-size: 12px; margin-top: 4px; }
.fields th { text-align: left; font-weight: 600; color: var(--fg-2); padding: 4px 8px; border-bottom: 1px solid var(--line); }
.fields td { padding: 4px 8px; border-bottom: 1px solid #F3F2F1; vertical-align: middle; }
.fields td code { font-size: 12px; word-break: break-all; }
.fields .val { max-width: 260px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.fields .roles { white-space: nowrap; display: flex; gap: 3px; }
.chip { border: 1px solid var(--line); background: #fff; font-size: 12px; padding: 1px 6px; cursor: pointer; font-family: var(--mono, ui-monospace, monospace); }
.chip:hover { border-color: #252423; }
.chip.on { background: #252423; color: #fff; border-color: #252423; }
.actions { display: flex; gap: 10px; align-items: center; }
/* 窄螢幕：兩欄的欄位改成一欄 */
@media (max-width: 700px) {
  .grid, .modes { grid-template-columns: 1fr; }
  .row { flex-wrap: wrap; }
  .row .field, .row .grow { flex: 1 1 100%; }
  .row.method .field:first-child { flex: 1 1 100%; }
  .copyrow { flex-wrap: wrap; }
}
</style>
