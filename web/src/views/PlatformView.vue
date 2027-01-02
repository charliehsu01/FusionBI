<script setup lang="ts">
// 左側選單的「平台總覽」：用閱讀模式打開內建的「平台總覽」報表；報表被刪掉時可以重新建立
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { tr } from '@/i18n'
import { api, ApiError, errorMessage } from '@/api/client'
import { PLATFORM_REPORT_ID } from '@/utils/platform'
import Icon from '@/components/common/Icon.vue'

const router = useRouter()
const missing = ref(false)
const error = ref<string>()
const busy = ref(false)

const open = () => router.replace({ name: 'report', params: { id: PLATFORM_REPORT_ID }, query: { read: '1' } })

onMounted(async () => {
  try {
    await api.report(PLATFORM_REPORT_ID)
    await open()
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) missing.value = true
    else error.value = errorMessage(e)
  }
})

async function restore() {
  busy.value = true
  error.value = undefined
  try {
    await api.restorePlatformOverview()
    await open()
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="page">
    <section>
      <div v-if="missing" class="empty">
        <Icon name="pulse" :size="28" />
        <h2>{{ tr('「平台總覽」報表已經被刪除') }}</h2>
        <p>{{ tr('平台總覽用「平台資料」顯示整個平台的使用者、報表、分享、快照、自訂資料集與 AI 使用狀況，只有系統管理員看得到。重新建立會用內建的版本，不影響其他報表。') }}</p>
        <button class="btn primary" :disabled="busy" @click="restore"><span v-if="busy" class="spinner sm" /><Icon v-else name="refresh" /> {{ tr('重新建立平台總覽') }}</button>
        <p v-if="error" class="err">{{ error }}</p>
      </div>
      <div v-else-if="error" class="empty"><p class="err">{{ error }}</p></div>
      <div v-else class="loading"><span class="spinner" /> {{ tr('正在打開平台總覽…') }}</div>
    </section>
  </div>
</template>

<style scoped>
.page { flex: 1; overflow: auto; padding: 24px 32px; }
.page > section { max-width: 760px; margin: 40px auto 0; }
.empty { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 40px 24px; text-align: center; color: var(--fg-2); background: #fff; border: 1px dashed var(--line); border-radius: 6px; }
.empty h2 { margin: 0; font-size: 17px; color: var(--fg-1); }
.empty p { margin: 0; max-width: 560px; line-height: 1.6; }
.err { color: var(--danger, #c0392b); }
.loading { display: flex; gap: 8px; align-items: center; justify-content: center; color: var(--fg-2); }
</style>
