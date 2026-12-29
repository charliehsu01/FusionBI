<script setup lang="ts">
import { tr } from '@/i18n'
import { onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { errorMessage } from '@/api/client'
import { completeSpaLogin } from '@/utils/entraSpa'

/** Entra ID（SPA 模式）登入完成後 Microsoft 轉回的頁面 */
const router = useRouter()
const auth = useAuthStore()

onMounted(async () => {
  const query = new URLSearchParams(window.location.search)
  // 授權碼只能用一次：先把網址列的 code 清掉，避免重新整理或被記錄
  window.history.replaceState(null, '', window.location.pathname)
  try {
    const { user, returnUrl } = await completeSpaLogin(query)
    auth.user = user
    await router.replace(returnUrl)
  } catch (e) {
    await router.replace({ name: 'login', query: { entraError: errorMessage(e) } })
  }
})
</script>

<template>
  <div class="wait">
    <span class="spinner" />
    <p>{{ tr('正在完成 Microsoft 登入…') }}</p>
  </div>
</template>

<style scoped>
.wait { min-height: calc(100 * var(--vh, 1vh)); display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; background: #F3F2F1; color: var(--fg-2); font-size: 14px; }
</style>
