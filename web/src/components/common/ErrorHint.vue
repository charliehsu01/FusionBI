<script setup lang="ts">
import { tr } from '@/i18n'
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import Icon from './Icon.vue'
import { explain } from '@/utils/explain'
import { useAuthStore } from '@/stores/auth'

/** 顯示易懂的錯誤：一句話說明 + 怎麼修 + 原始訊息（可展開） */
const props = withDefaults(defineProps<{ error: string; compact?: boolean }>(), { compact: false })
const router = useRouter()
const auth = useAuthStore()
const e = computed(() => explain(props.error))
// 一般員工不能進設定頁：改成請管理員處理
const canAct = computed(() => !!e.value.action && (auth.isAdmin || e.value.action.to.name !== 'settings'))
const askAdmin = computed(() => !!e.value.action && !canAct.value)
</script>

<template>
  <div class="eh" :class="{ compact, info: e.tone === 'info' }">
    <div class="title"><Icon :name="e.tone === 'info' ? 'info' : 'warning'" :size="14" /> {{ e.title }}</div>
    <ol v-if="e.fix.length" class="fix">
      <li v-for="(f, i) in e.fix" :key="i">{{ f }}</li>
    </ol>
    <div class="foot">
      <button v-if="canAct" class="btn sm" @click="router.push(e.action!.to)">{{ e.action!.label }}</button>
      <span v-if="askAdmin" class="admin-note">{{ tr('這需要系統管理員處理，請把這則訊息轉給管理員。') }}</span>
      <details v-if="e.raw && e.raw !== e.title">
        <summary>{{ tr('詳細訊息') }}</summary>
        <pre>{{ e.raw }}</pre>
      </details>
    </div>
  </div>
</template>

<style scoped>
.eh { background: #FDF3F4; border-left: 3px solid var(--danger, #A4262C); padding: 8px 12px; font-size: 12px; color: var(--fg-1, #252423); text-align: left; line-height: 1.6; }
.title { display: flex; gap: 6px; align-items: center; font-weight: 600; color: #A4262C; }
.fix { margin: 4px 0 0; padding-left: 20px; }
.foot { display: flex; gap: 10px; align-items: flex-start; flex-wrap: wrap; margin-top: 4px; }
details summary { cursor: pointer; color: var(--fg-3, #8A8886); font-size: 12px; }
pre { margin: 4px 0 0; white-space: pre-wrap; word-break: break-word; font-size: 12px; max-height: 160px; overflow: auto; background: #fff; padding: 6px; border: 1px solid #EDEBE9; }
.compact { padding: 6px 8px; }
.eh.info { background: #EFF6FC; border-left-color: #0078D4; }
.eh.info .title { color: #005A9E; }
.admin-note { font-size: 12px; color: var(--fg-2, #605E5C); }
.compact .fix { font-size: 12px; }
</style>
