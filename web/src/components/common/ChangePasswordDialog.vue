<script setup lang="ts">
import { tr } from '@/i18n'
import { brand } from '@/utils/brand'
import { ref } from 'vue'
import Modal from './Modal.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useAuthStore } from '@/stores/auth'

/** forced：預設 / 初始密碼，必須修改才能繼續（不能關閉） */
const props = withDefaults(defineProps<{ forced?: boolean }>(), { forced: false })
const emit = defineEmits<{ close: [] }>()
const app = useAppStore()
const auth = useAuthStore()
const current = ref('')
const next = ref('')
const confirm = ref('')
const error = ref<string>()
const busy = ref(false)

async function save() {
  error.value = undefined
  if (next.value.length < 8) { error.value = tr('新密碼至少需要 8 個字元。'); return }
  if (next.value !== confirm.value) { error.value = tr('兩次輸入的新密碼不一樣。'); return }
  if (next.value === current.value) { error.value = tr('新密碼不能和目前的密碼相同。'); return }
  busy.value = true
  try {
    await api.changePassword(current.value, next.value)
    if (auth.user) auth.user = { ...auth.user, mustChangePassword: false }
    app.notify('success', props.forced ? tr('密碼已更新，歡迎使用 {0}！', brand.name) : tr('密碼已更新。其他裝置上的登入需要重新登入。'))
    emit('close')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Modal :title="forced ? tr('請先設定你自己的密碼') : tr('修改密碼')" width="420px" :closable="!forced" @close="!forced && emit('close')">
    <p v-if="forced" class="muted small intro">
      {{ tr('你目前使用的是預設或管理員給的初始密碼。為了安全，請先改成只有你知道的密碼，才能繼續使用。') }}
    </p>
    <form class="form" @submit.prevent="save">
      <label class="field"><span>{{ forced ? tr('目前的密碼（剛剛登入用的那組）') : tr('目前的密碼') }}</span><input v-model="current" type="password" autocomplete="current-password" required /></label>
      <label class="field"><span>{{ tr('新密碼（至少 8 個字元）') }}</span><input v-model="next" type="password" autocomplete="new-password" required /></label>
      <label class="field"><span>{{ tr('再輸入一次新密碼') }}</span><input v-model="confirm" type="password" autocomplete="new-password" required /></label>
      <div v-if="error" class="error">{{ error }}</div>
    </form>
    <template #footer>
      <button v-if="!forced" class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button v-else class="btn" @click="auth.logout().then(() => $router.push({ name: 'login' }))">{{ tr('登出') }}</button>
      <button class="btn primary" :disabled="busy || !current || !next" @click="save">{{ tr('更新密碼') }}</button>
    </template>
  </Modal>
</template>

<style scoped>
.intro { margin: 0 0 10px; line-height: 1.6; }
.form { display: flex; flex-direction: column; gap: 8px; }
.field input { width: 100%; box-sizing: border-box; }
.error { background: #FDE7E9; color: #A4262C; padding: 8px 10px; font-size: 13px; }
</style>
