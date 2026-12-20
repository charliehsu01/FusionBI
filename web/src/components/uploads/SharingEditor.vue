<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api, errorMessage } from '@/api/client'
import { useAuthStore } from '@/stores/auth'
import type { ShareTarget, UploadVisibility } from '@/api/types'

/** 誰可以使用這個資料集：只有我 / 指定的人 / 全體（管理員才能選）。 */
const visibility = defineModel<UploadVisibility>('visibility', { required: true })
const sharedWith = defineModel<string[]>('sharedWith', { required: true })
const auth = useAuthStore()
const targets = ref<ShareTarget[]>([])
const error = ref<string>()
const search = ref('')

onMounted(async () => {
  try { targets.value = await api.uploadShareTargets() } catch (e) { error.value = errorMessage(e) }
})
const shown = computed(() => targets.value.filter(t => !search.value || (t.displayName + t.username).toLowerCase().includes(search.value.toLowerCase())))
function toggle(id: string) {
  sharedWith.value = sharedWith.value.includes(id) ? sharedWith.value.filter(x => x !== id) : [...sharedWith.value, id]
}
</script>

<template>
  <div class="sharing">
    <label class="opt"><input v-model="visibility" type="radio" value="private" /> <b>只有我</b><span class="muted small">（管理員也看得到）</span></label>
    <label class="opt"><input v-model="visibility" type="radio" value="shared" /> <b>分享給指定的人</b></label>
    <div v-if="visibility === 'shared'" class="people">
      <input v-model="search" placeholder="搜尋使用者" class="search" />
      <div v-if="error" class="err small">{{ error }}</div>
      <div v-else-if="!targets.length" class="muted small">沒有其他使用者。</div>
      <label v-for="t in shown" :key="t.id" class="person">
        <input type="checkbox" :checked="sharedWith.includes(t.id)" @change="toggle(t.id)" /> {{ t.displayName }} <span class="muted small">{{ t.username }}</span>
      </label>
      <div class="muted small">已選 {{ sharedWith.length }} 人。被分享的人可以在報表使用、但不能修改或刪除。</div>
    </div>
    <label class="opt" :class="{ disabled: !auth.isAdmin }" :title="auth.isAdmin ? '' : '只有管理員可以設成全體共用'">
      <input v-model="visibility" type="radio" value="everyone" :disabled="!auth.isAdmin" /> <b>全體使用者</b>
      <span class="muted small">{{ auth.isAdmin ? '（共用資料集）' : '（只有管理員可以設定）' }}</span>
    </label>
  </div>
</template>

<style scoped>
.sharing { display: flex; flex-direction: column; gap: 6px; }
.opt { display: flex; align-items: center; gap: 6px; font-size: 13px; cursor: pointer; flex-wrap: wrap; }
.opt input, .person input { width: auto; flex: none; margin: 0; }
.opt.disabled { opacity: 0.55; cursor: default; }
.people { margin: 0 0 4px 22px; border: 1px solid var(--line); padding: 6px 8px; display: flex; flex-direction: column; gap: 3px; max-height: 180px; overflow: auto; }
.search { font-size: 12px; padding: 3px 6px; margin-bottom: 4px; }
.person { display: flex; align-items: center; gap: 6px; font-size: 13px; cursor: pointer; }
.err { color: var(--danger); }
</style>
