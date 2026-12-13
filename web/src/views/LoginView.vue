<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { errorMessage } from '@/api/client'
import { explain } from '@/utils/explain'

const auth = useAuthStore()
const route = useRoute()
const router = useRouter()

const username = ref('')
const displayName = ref('')
const password = ref('')
const confirm = ref('')
const busy = ref(false)
const error = ref<string>()

const setupMode = computed(() => auth.needsSetup)

async function submit() {
  error.value = undefined
  if (setupMode.value) {
    if (password.value.length < 8) { error.value = '密碼至少需要 8 個字元。'; return }
    if (password.value !== confirm.value) { error.value = '兩次輸入的密碼不一樣。'; return }
  }
  busy.value = true
  try {
    if (setupMode.value) await auth.setup(username.value, displayName.value, password.value)
    else await auth.login(username.value, password.value)
    const redirect = typeof route.query.redirect === 'string' && route.query.redirect.startsWith('/') ? route.query.redirect : '/'
    await router.replace(redirect)
  } catch (e) {
    const msg = errorMessage(e)
    // 連不上後端等技術錯誤換成白話；帳密錯誤直接顯示後端訊息
    error.value = /fetch|network|ECONNREFUSED|Load failed/i.test(msg) ? explain(msg).title + '：請在專案資料夾執行 bash restart.sh' : msg
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="login">
    <form class="card" @submit.prevent="submit">
      <div class="brand">
        <svg width="26" height="26" viewBox="0 0 16 16"><rect x="1" y="8" width="3.5" height="7" rx=".6" fill="#F2C811" /><rect x="6.2" y="4" width="3.5" height="11" rx=".6" fill="#F2C811" opacity=".85" /><rect x="11.4" y="1" width="3.5" height="14" rx=".6" fill="#F2C811" opacity=".7" /></svg>
        <b>FusionBI</b>
      </div>

      <div v-if="auth.backendIssue" class="issue">
        <b>{{ auth.backendIssue === 'outdated' ? '後端還是舊版本（沒有登入功能）' : '連不上 FusionBI 後端' }}</b>
        <ol>
          <li>在專案資料夾執行 <code>bash restart.sh</code></li>
          <li>確認終端機沒有 <code>error CS…</code> 編譯錯誤，並出現 <code>Now listening on: http://localhost:5080</code></li>
          <li>按下方「重新檢查」</li>
        </ol>
        <button type="button" class="btn sm" @click="auth.reload()">重新檢查</button>
      </div>

      <template v-if="setupMode">
        <h1>建立系統管理員</h1>
        <p class="muted">這是第一次使用。請建立管理員帳號：管理員負責設定 MCP 資料來源連線、AI 模型，以及新增員工帳號。</p>
      </template>
      <template v-else>
        <h1>登入</h1>
        <p v-if="auth.openLogin" class="muted">
          輸入帳號和密碼就能登入。<b>第一次使用</b>的帳號會自動建立（之後請用同一組密碼）。
          系統管理員請用管理員帳號登入。
        </p>
        <p v-else class="muted">使用系統管理員給你的帳號登入。</p>
      </template>

      <div v-if="!setupMode && auth.demoAccount" class="demo">
        <div class="demo-head"><span class="tag">DEMO</span> 系統管理員帳號</div>
        <div class="cred">
          <span>帳號 <code>{{ auth.demoAccount.username }}</code></span>
          <span>密碼 <code>{{ auth.demoAccount.password }}</code></span>
          <button type="button" class="btn sm" @click="username = auth.demoAccount!.username; password = auth.demoAccount!.password">帶入</button>
        </div>
      </div>

      <label class="field"><span>帳號</span>
        <input v-model="username" autocomplete="username" autofocus required placeholder="例如 admin 或 amy.chen" />
      </label>
      <label v-if="setupMode" class="field"><span>顯示名稱（選填）</span>
        <input v-model="displayName" placeholder="例如 系統管理員" />
      </label>
      <label class="field"><span>密碼</span>
        <input v-model="password" type="password" :autocomplete="setupMode ? 'new-password' : 'current-password'" required />
      </label>
      <label v-if="setupMode" class="field"><span>再輸入一次密碼</span>
        <input v-model="confirm" type="password" autocomplete="new-password" required />
      </label>
      <div v-if="setupMode" class="muted small">密碼至少 8 個字元。</div>

      <div v-if="error" class="error">{{ error }}</div>

      <button class="btn primary" type="submit" :disabled="busy || !username || !password">
        <span v-if="busy" class="spinner sm light" /> {{ setupMode ? '建立管理員並登入' : '登入' }}
      </button>
      <p v-if="!setupMode" class="muted small foot">
        {{ auth.openLogin ? '帳號：英文、數字或 . _ @ -，密碼至少 8 個字元。' : '' }}忘記密碼？請聯絡系統管理員重設。
      </p>
    </form>
  </div>
</template>

<style scoped>
.login { min-height: 100vh; display: flex; align-items: center; justify-content: center; background: #F3F2F1; }
.card { width: 380px; background: #fff; border: 1px solid var(--line); border-top: 3px solid #F2C811; padding: 28px 30px; display: flex; flex-direction: column; gap: 10px; box-shadow: 0 8px 30px rgba(0, 0, 0, 0.08); }
.brand { display: flex; align-items: center; gap: 8px; font-size: 18px; }
h1 { margin: 10px 0 0; font-size: 20px; font-weight: 600; }
p { margin: 0 0 6px; font-size: 13px; line-height: 1.6; }
.field input { width: 100%; box-sizing: border-box; }
.demo { border: 1px dashed #C8A600; background: #FFFBEA; padding: 8px 12px; font-size: 13px; }
.demo-head { display: flex; align-items: center; gap: 6px; font-weight: 600; margin-bottom: 4px; }
.tag { font-size: 10px; background: #F2C811; color: #252423; padding: 1px 6px; border-radius: 3px; letter-spacing: 0.5px; }
.cred { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
.cred code { background: #fff; border: 1px solid #EDEBE9; padding: 1px 6px; font-size: 12px; }
.cred .btn { margin: 0 0 0 auto; height: auto; }
.issue { background: #FFF4CE; color: #5C4A00; padding: 10px 12px; font-size: 13px; line-height: 1.6; }
.issue ol { margin: 4px 0 8px; padding-left: 18px; }
.issue code { background: rgba(0, 0, 0, 0.06); padding: 0 4px; }
.error { background: #FDE7E9; color: #A4262C; padding: 8px 10px; font-size: 13px; }
.btn { justify-content: center; margin-top: 6px; height: 34px; }
.foot { text-align: center; margin-top: 4px; }
</style>
