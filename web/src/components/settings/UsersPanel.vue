<script setup lang="ts">
import { tr, trc, dateLocale } from '@/i18n'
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

const toggleDemo = (on: boolean) => saveGeneral({ demoMode: on },
  on ? tr('已開啟 Demo 模式：登入頁會顯示預設管理員帳號。') : tr('已關閉 Demo 模式：登入頁不再顯示帳號，預設 / 初始密碼需要修改。'))

function openCreate() {
  form.value = { username: '', displayName: '', password: '', role: 'member' }
  error.value = undefined
  creating.value = true
}

async function create() {
  error.value = undefined
  try {
    await api.createUser(form.value)
    app.notify('success', tr('已建立帳號「{0}」。請把帳號和密碼交給對方，登入後可以自己修改密碼。', form.value.username), 8000)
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
    app.notify('success', tr('已重設「{0}」的密碼，對方需要用新密碼重新登入。', resetting.value.username), 8000)
    resetting.value = undefined
    newPassword.value = ''
  } catch (e) {
    error.value = errorMessage(e)
  }
}

async function remove(u: UserInfo) {
  if (!confirm(tr('確定要刪除帳號「{0}」嗎？刪除後無法復原（報表不會被刪除）。', u.username))) return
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

const fmt = (s?: string | null) => (s ? new Date(s).toLocaleString(dateLocale, { dateStyle: 'short', timeStyle: 'short' }) : '—')
</script>

<template>
  <section>
    <div class="head">
      <div>
        <h2>{{ tr('使用者') }}</h2>
        <p class="muted">
          <b>{{ tr('系統管理員') }}</b>{{ tr('可以設定 MCP 資料來源連線、AI 模型與使用者，可以用帳號密碼或單一登入；') }}<b>{{ tr('工具管理員') }}</b>{{ tr('在「權限」頁管理角色、把人加進角色、決定每個角色能用哪些工具；') }}<b>{{ tr('一般員工') }}</b>{{ tr('只能用自己角色開放的工具建立與檢視報表（還沒加入角色就看不到工具），看不到連線網址與金鑰，依「登入方式」的設定，用帳號密碼、Microsoft 帳號或公司帳號登入。') }}
        </p>
      </div>
      <button class="btn primary" @click="openCreate"><Icon name="plus" /> {{ tr('新增使用者') }}</button>
    </div>

    <p class="muted small signup-note">{{ tr('第一次登入的人會自動建立成「一般員工」（帳號密碼、Microsoft 帳號或公司帳號都一樣）。新帳號沒有任何角色，看不到工具；請工具管理員在「權限」頁把他們加進角色。') }}</p>

    <label v-if="general" class="open" :class="{ on: general.demoMode }">
      <input type="checkbox" :checked="general.demoMode" @change="e => toggleDemo((e.target as HTMLInputElement).checked)" />
      <div>
        <b>{{ tr('Demo 模式') }}</b>
        <span v-if="general.demoMode">{{ tr('目前開啟：登入頁會顯示預設管理員帳號（admin 的密碼還是預設值時才顯示），也不會強制修改預設 / 初始密碼。正式上線請關閉。') }}</span>
        <span v-else>{{ tr('目前關閉：登入頁不顯示帳號；使用預設或管理員給的初始密碼登入時，必須先修改密碼。') }}</span>
      </div>
    </label>

    <div v-if="loading" class="muted small"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
    <div v-else class="table-wrap"><table class="list">
      <thead><tr><th>{{ tr('帳號') }}</th><th>{{ tr('顯示名稱') }}</th><th>{{ tr('角色') }}</th><th>{{ tr('狀態') }}</th><th>{{ tr('最後登入') }}</th><th /></tr></thead>
      <tbody>
        <tr v-for="u in users" :key="u.id" :class="{ off: u.disabled }">
          <td><b>{{ u.username }}</b><span v-if="u.id === auth.user?.id" class="me">{{ tr('你') }}</span><span v-if="u.externalProvider === 'entra'" class="me ext" :title="tr('已綁定 Microsoft Entra ID')">Entra ID</span><span v-else-if="u.externalProvider === 'company'" class="me ext" :title="tr('已綁定公司內部登入')">{{ tr('公司帳號') }}</span></td>
          <td><input :value="u.displayName" class="inline" @change="e => update(u, { displayName: (e.target as HTMLInputElement).value })" /></td>
          <td>
            <select :value="u.role" :disabled="u.id === auth.user?.id" @change="e => update(u, { role: (e.target as HTMLSelectElement).value as UserRole })">
              <option value="admin">{{ tr('系統管理員') }}</option>
              <option value="toolAdmin">{{ tr('工具管理員') }}</option>
              <option value="reportAdmin">{{ tr('報表管理員') }}</option>
              <option value="member">{{ tr('一般員工') }}</option>
            </select>
          </td>
          <td>
            <span class="pill" :class="u.disabled ? 'off' : 'ok'">{{ u.disabled ? tr('已停用') : trc('status', '啟用') }}</span>
            <!-- 只用單一登入（沒有本機密碼）的帳號不需要改密碼 -->
            <span v-if="u.mustChangePassword && u.hasPassword !== false && !u.disabled" class="pill warn" :title="u.externalProvider ? tr('單一登入不受影響；用帳號密碼登入時才會要求修改') : tr('使用初始密碼，下次登入時會要求修改')">{{ tr('待改密碼') }}</span>
          </td>
          <td class="muted small">{{ fmt(u.lastLoginAt) }}</td>
          <td><div class="actions">
            <button class="btn sm" @click="resetting = u; newPassword = randomPassword(); error = undefined">{{ tr('重設密碼') }}</button>
            <button v-if="u.id !== auth.user?.id" class="btn sm" @click="update(u, { disabled: !u.disabled })">{{ u.disabled ? tr('啟用') : tr('停用') }}</button>
            <button v-if="u.id !== auth.user?.id" class="btn-icon" :title="tr('刪除')" @click="remove(u)"><Icon name="trash" /></button>
          </div></td>
        </tr>
      </tbody>
    </table></div>

    <Modal v-if="creating" :title="tr('新增使用者')" width="440px" @close="creating = false">
      <form class="form" @submit.prevent="create">
        <label class="field"><span>{{ tr('帳號（登入用，英文、數字或 . _ @ -）') }}</span><input v-model="form.username" :placeholder="tr('例如 amy.chen')" required /></label>
        <label class="field"><span>{{ tr('顯示名稱') }}</span><input v-model="form.displayName" :placeholder="tr('例如 陳小美')" /></label>
        <label class="field"><span>{{ tr('初始密碼（至少 8 個字元，對方第一次登入時會被要求修改）') }}</span>
          <div class="pw"><input v-model="form.password" required /><button type="button" class="btn sm" @click="form.password = randomPassword()">{{ tr('產生') }}</button></div>
        </label>
        <label class="field"><span>{{ tr('角色') }}</span>
          <select v-model="form.role">
            <option value="member">{{ tr('一般員工：用自己角色開放的工具建立與檢視報表') }}</option>
            <option value="toolAdmin">{{ tr('工具管理員：管理角色，以及每個角色能用哪些工具') }}</option>
            <option value="reportAdmin">{{ tr('報表管理員：一般員工的權限，加上可以在 Copilot 切換 AI 模型') }}</option>
            <option value="admin">{{ tr('系統管理員：可設定資料來源、AI 模型與使用者') }}</option>
          </select>
        </label>
        <div v-if="error" class="error">{{ error }}</div>
      </form>
      <template #footer>
        <button class="btn" @click="creating = false">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="!form.username || !form.password" @click="create">{{ tr('建立') }}</button>
      </template>
    </Modal>

    <Modal v-if="resetting" :title="tr('重設「{0}」的密碼', resetting.username)" width="420px" @close="resetting = undefined">
      <p class="muted small">{{ tr('設定新密碼後，對方在所有裝置上的登入都會失效，需要用新密碼重新登入，並在登入後改成自己的密碼。') }}</p>
      <label class="field"><span>{{ tr('新密碼') }}</span>
        <div class="pw"><input v-model="newPassword" /><button type="button" class="btn sm" @click="newPassword = randomPassword()">{{ tr('產生') }}</button></div>
      </label>
      <div v-if="error" class="error">{{ error }}</div>
      <template #footer>
        <button class="btn" @click="resetting = undefined">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="newPassword.length < 8" @click="resetPassword">{{ tr('重設密碼') }}</button>
      </template>
    </Modal>
  </section>
</template>

<style scoped>
.signup-note { margin: 0 0 12px; line-height: 1.6; }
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
.me { margin-left: 6px; font-size: 11px; background: #EFF6FC; color: #0F6CBD; padding: 1px 6px; border-radius: 8px; }
.pill { font-size: 12px; padding: 1px 8px; border-radius: 10px; }
.pill.ok { background: #DFF6DD; color: #0B5A08; }
.pill.warn { background: #FFF4CE; color: #5C4A00; margin-left: 4px; }
.pill.off { background: #EDEBE9; color: var(--fg-2); }
.actions { display: flex; gap: 6px; justify-content: flex-end; }
.form { display: flex; flex-direction: column; gap: 8px; }
.field input, .field select { width: 100%; box-sizing: border-box; }
.pw { display: flex; gap: 6px; }
.pw input { flex: 1; font-family: ui-monospace, Menlo, monospace; }
.error { background: #FDE7E9; color: #A4262C; padding: 8px 10px; font-size: 13px; }
/* 窄螢幕：說明與按鈕上下排，表格可以左右滑動 */
.table-wrap { overflow-x: auto; -webkit-overflow-scrolling: touch; }
@media (max-width: 900px) {
  .list { min-width: 760px; }
}
@media (max-width: 600px) {
  .head { flex-direction: column; align-items: stretch; }
}
</style>
