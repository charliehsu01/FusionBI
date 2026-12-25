<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import Modal from '@/components/common/Modal.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'
import type { GeneralSettings, UserInfo, UserRole } from '@/api/types'

/** 管理員：新增員工帳號、調整角色、停用、重設密碼。 */
const app = useAppStore()
const auth = useAuthStore()
const users = ref<UserInfo[]>([])
const loading = ref(false)
const general = ref<GeneralSettings>()

const creating = ref(false)
const form = ref({ username: '', displayName: '', password: '', role: 'member' as UserRole })
const resetting = ref<UserInfo>()
const newPassword = ref('')
const error = ref<string>()

onMounted(load)

async function load() {
  loading.value = true
  try {
    ;[users.value, general.value] = await Promise.all([api.users(), api.settings().then(s => s.general)])
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    loading.value = false
  }
}

async function saveGeneral(change: Partial<GeneralSettings>, message: string) {
  if (!general.value) return
  try {
    general.value = await api.saveGeneral({ ...general.value, ...change })
    if (change.openLogin !== undefined) auth.openLogin = change.openLogin
    app.notify('success', message, 6000)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const toggleOpenLogin = (on: boolean) => saveGeneral({ openLogin: on },
  on ? '已開放登入：新帳號第一次登入會自動建立成一般員工。' : '已關閉開放登入：只有管理員建立的帳號可以登入。')
const toggleDemo = (on: boolean) => saveGeneral({ demoMode: on },
  on ? '已開啟 Demo 模式：登入頁會顯示預設管理員帳號。' : '已關閉 Demo 模式：登入頁不再顯示帳號，預設 / 初始密碼需要修改。')

function openCreate() {
  form.value = { username: '', displayName: '', password: '', role: 'member' }
  error.value = undefined
  creating.value = true
}

async function create() {
  error.value = undefined
  try {
    await api.createUser(form.value)
    app.notify('success', `已建立帳號「${form.value.username}」。請把帳號和密碼交給對方，登入後可以自己修改密碼。`, 8000)
    creating.value = false
    await load()
  } catch (e) {
    error.value = errorMessage(e)
  }
}

async function update(u: UserInfo, change: { role?: UserRole; disabled?: boolean; displayName?: string }) {
  try {
    await api.updateUser(u.id, change)
    await load()
  } catch (e) {
    app.notify('error', errorMessage(e))
    await load()
  }
}

async function resetPassword() {
  if (!resetting.value) return
  error.value = undefined
  try {
    await api.updateUser(resetting.value.id, { newPassword: newPassword.value })
    app.notify('success', `已重設「${resetting.value.username}」的密碼，對方需要用新密碼重新登入。`, 8000)
    resetting.value = undefined
    newPassword.value = ''
  } catch (e) {
    error.value = errorMessage(e)
  }
}

async function remove(u: UserInfo) {
  if (!confirm(`確定要刪除帳號「${u.username}」嗎？刪除後無法復原（報表不會被刪除）。`)) return
  try {
    await api.deleteUser(u.id)
    await load()
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

function randomPassword() {
  const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
  const bytes = crypto.getRandomValues(new Uint8Array(12))
  return Array.from(bytes, b => chars[b % chars.length]).join('')
}

const fmt = (s?: string | null) => (s ? new Date(s).toLocaleString('zh-TW', { dateStyle: 'short', timeStyle: 'short' }) : '—')
</script>

<template>
  <section>
    <div class="head">
      <div>
        <h2>使用者</h2>
        <p class="muted">
          <b>系統管理員</b>可以設定 MCP 資料來源連線、AI 模型與使用者，一律用帳號密碼登入；<b>一般員工</b>使用已設定好的連線建立與檢視報表，看不到連線網址與金鑰，依「登入方式」的設定，用帳號密碼、Microsoft 帳號或公司帳號登入。
        </p>
      </div>
      <button class="btn primary" @click="openCreate"><Icon name="plus" /> 新增使用者</button>
    </div>

    <label v-if="general" class="open" :class="{ on: general.openLogin }">
      <input type="checkbox" :checked="general.openLogin" @change="e => toggleOpenLogin((e.target as HTMLInputElement).checked)" />
      <div>
        <b>開放登入</b>
        <span v-if="general.openLogin">目前開啟：任何人輸入新的帳號和密碼都能登入，第一次登入時自動建立成「一般員工」。適合試用與內部 demo；正式上線建議關閉，改由管理員建立帳號。</span>
        <span v-else>目前關閉：只有管理員在下方建立的帳號可以登入。</span>
      </div>
    </label>

    <label v-if="general" class="open" :class="{ on: general.demoMode }">
      <input type="checkbox" :checked="general.demoMode" @change="e => toggleDemo((e.target as HTMLInputElement).checked)" />
      <div>
        <b>Demo 模式</b>
        <span v-if="general.demoMode">目前開啟：登入頁會顯示預設管理員帳號（admin 的密碼還是預設值時才顯示），也不會強制修改預設 / 初始密碼。正式上線請關閉。</span>
        <span v-else>目前關閉：登入頁不顯示帳號；使用預設或管理員給的初始密碼登入時，必須先修改密碼。</span>
      </div>
    </label>

    <div v-if="loading" class="muted small"><span class="spinner sm" /> 讀取中…</div>
    <table v-else class="list">
      <thead><tr><th>帳號</th><th>顯示名稱</th><th>角色</th><th>狀態</th><th>最後登入</th><th /></tr></thead>
      <tbody>
        <tr v-for="u in users" :key="u.id" :class="{ off: u.disabled }">
          <td><b>{{ u.username }}</b><span v-if="u.id === auth.user?.id" class="me">你</span><span v-if="u.externalProvider === 'entra'" class="me ext" title="已綁定 Microsoft Entra ID">Entra ID</span><span v-else-if="u.externalProvider === 'company'" class="me ext" title="已綁定公司內部登入">公司帳號</span></td>
          <td><input :value="u.displayName" class="inline" @change="e => update(u, { displayName: (e.target as HTMLInputElement).value })" /></td>
          <td>
            <select :value="u.role" :disabled="u.id === auth.user?.id" @change="e => update(u, { role: (e.target as HTMLSelectElement).value as UserRole })">
              <option value="admin">系統管理員</option>
              <option value="member">一般員工</option>
            </select>
          </td>
          <td>
            <span class="pill" :class="u.disabled ? 'off' : 'ok'">{{ u.disabled ? '已停用' : '啟用' }}</span>
            <span v-if="u.mustChangePassword && !u.disabled" class="pill warn" title="使用初始密碼，下次登入時會要求修改">待改密碼</span>
          </td>
          <td class="muted small">{{ fmt(u.lastLoginAt) }}</td>
          <td><div class="actions">
            <button class="btn sm" @click="resetting = u; newPassword = randomPassword(); error = undefined">重設密碼</button>
            <button v-if="u.id !== auth.user?.id" class="btn sm" @click="update(u, { disabled: !u.disabled })">{{ u.disabled ? '啟用' : '停用' }}</button>
            <button v-if="u.id !== auth.user?.id" class="btn-icon" title="刪除" @click="remove(u)"><Icon name="trash" /></button>
          </div></td>
        </tr>
      </tbody>
    </table>

    <Modal v-if="creating" title="新增使用者" width="440px" @close="creating = false">
      <form class="form" @submit.prevent="create">
        <label class="field"><span>帳號（登入用，英文、數字或 . _ @ -）</span><input v-model="form.username" placeholder="例如 amy.chen" required /></label>
        <label class="field"><span>顯示名稱</span><input v-model="form.displayName" placeholder="例如 陳小美" /></label>
        <label class="field"><span>初始密碼（至少 8 個字元，對方第一次登入時會被要求修改）</span>
          <div class="pw"><input v-model="form.password" required /><button type="button" class="btn sm" @click="form.password = randomPassword()">產生</button></div>
        </label>
        <label class="field"><span>角色</span>
          <select v-model="form.role">
            <option value="member">一般員工：用既有連線建立與檢視報表</option>
            <option value="admin">系統管理員：可設定資料來源、AI 模型與使用者</option>
          </select>
        </label>
        <div v-if="error" class="error">{{ error }}</div>
      </form>
      <template #footer>
        <button class="btn" @click="creating = false">取消</button>
        <button class="btn primary" :disabled="!form.username || !form.password" @click="create">建立</button>
      </template>
    </Modal>

    <Modal v-if="resetting" :title="`重設「${resetting.username}」的密碼`" width="420px" @close="resetting = undefined">
      <p class="muted small">設定新密碼後，對方在所有裝置上的登入都會失效，需要用新密碼重新登入，並在登入後改成自己的密碼。</p>
      <label class="field"><span>新密碼</span>
        <div class="pw"><input v-model="newPassword" /><button type="button" class="btn sm" @click="newPassword = randomPassword()">產生</button></div>
      </label>
      <div v-if="error" class="error">{{ error }}</div>
      <template #footer>
        <button class="btn" @click="resetting = undefined">取消</button>
        <button class="btn primary" :disabled="newPassword.length < 8" @click="resetPassword">重設密碼</button>
      </template>
    </Modal>
  </section>
</template>

<style scoped>
.head { display: flex; justify-content: space-between; align-items: flex-start; gap: 16px; margin-bottom: 12px; }
.head p { max-width: 640px; line-height: 1.6; }
.open { display: flex; gap: 10px; align-items: flex-start; padding: 10px 12px; margin-bottom: 12px; border: 1px solid var(--line); background: #fff; font-size: 13px; line-height: 1.6; cursor: pointer; }
.open.on { border-color: #F2C811; background: #FFFBEA; }
.open input { margin-top: 4px; }
.open div { display: flex; flex-direction: column; }
.open span { color: var(--fg-2); font-size: 12px; }
.list { width: 100%; border-collapse: collapse; background: #fff; border: 1px solid var(--line); font-size: 13px; }
.list th { text-align: left; font-weight: 600; font-size: 12px; color: var(--fg-2); padding: 8px 10px; border-bottom: 1px solid var(--line); background: #FAF9F8; }
.list td { padding: 8px 10px; border-bottom: 1px solid #F3F2F1; vertical-align: middle; }
tr.off td { color: var(--fg-3); }
.inline { border: 1px solid transparent; background: transparent; font: inherit; padding: 3px 6px; width: 100%; }
.inline:hover, .inline:focus { border-color: var(--line); background: #fff; }
.me.ext { background: #EEEDFE; color: #3C3489; }
.me { margin-left: 6px; font-size: 10px; background: #EFF6FC; color: #0F6CBD; padding: 1px 6px; border-radius: 8px; }
.pill { font-size: 11px; padding: 1px 8px; border-radius: 10px; }
.pill.ok { background: #DFF6DD; color: #0B5A08; }
.pill.warn { background: #FFF4CE; color: #5C4A00; margin-left: 4px; }
.pill.off { background: #EDEBE9; color: var(--fg-2); }
.actions { display: flex; gap: 6px; justify-content: flex-end; }
.form { display: flex; flex-direction: column; gap: 8px; }
.field input, .field select { width: 100%; box-sizing: border-box; }
.pw { display: flex; gap: 6px; }
.pw input { flex: 1; font-family: ui-monospace, Menlo, monospace; }
.error { background: #FDE7E9; color: #A4262C; padding: 8px 10px; font-size: 13px; }
</style>
