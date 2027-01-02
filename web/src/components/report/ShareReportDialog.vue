<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'
import type { ReportPermission, ReportShare, ShareTarget } from '@/api/types'

/** 分享報表：可以分享給多個人（各自「只能看」或「可以編輯」），也可以分享給所有人。只有擁有者與系統管理員能打開。 */
const emit = defineEmits<{ close: [] }>()
const report = useReportStore()
const app = useAppStore()

const access = report.spec?.access
const everyone = ref<ReportPermission>(access?.everyone ?? 'none')
const shares = ref<ReportShare[]>(JSON.parse(JSON.stringify(access?.users ?? [])))
const ownerName = computed(() => (access?.ownerId ? access.ownerName || tr('（未知）') : tr('系統管理員')))
const people = ref<ShareTarget[]>([])
const loadError = ref<string>()
const search = ref('')
const saving = ref(false)

onMounted(async () => {
  try { people.value = await api.uploadShareTargets() } catch (e) { loadError.value = errorMessage(e) }
})

const byId = computed(() => new Map(people.value.map(p => [p.id, p])))
const chosen = computed(() => new Set(shares.value.map(s => s.userId)))
const candidates = computed(() => {
  const q = search.value.trim().toLowerCase()
  return people.value
    .filter(p => p.id !== access?.ownerId && !chosen.value.has(p.id))
    .filter(p => !q || (p.displayName + ' ' + p.username).toLowerCase().includes(q))
    .slice(0, 50)
})

function add(id: string) {
  shares.value.push({ userId: id, permission: 'edit' })
  search.value = ''
}
function remove(id: string) {
  shares.value = shares.value.filter(s => s.userId !== id)
}

async function save() {
  if (!report.spec) return
  saving.value = true
  try {
    const r = await api.saveReportSharing(report.spec.id, { everyone: everyone.value, users: shares.value })
    report.spec.access = r.access
    void app.loadReports()
    app.notify('success', tr('已更新分享設定'))
    emit('close')
  } catch (e) {
    app.notify('error', tr('分享失敗：') + errorMessage(e), 8000)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <Modal :title="tr('分享報表')" width="560px" @close="emit('close')">
    <p class="muted small">{{ tr('擁有者：') }}<b>{{ ownerName }}</b>{{ tr('。被分享的人會在首頁「分享給我的」看到這份報表；「可以編輯」能修改內容，但不能刪除報表。') }}<br />{{ tr('分享只有一層：被分享的人不論只能看或可以編輯，都不能再分享給別人，另存的副本也不能分享。') }}</p>

    <div class="row everyone">
      <Icon name="user" :size="14" /> <b>{{ tr('所有人') }}</b>
      <span class="spacer" />
      <select v-model="everyone">
        <option value="none">{{ tr('不分享給所有人') }}</option>
        <option value="view">{{ tr('所有人都可以看') }}</option>
        <option value="edit">{{ tr('所有人都可以編輯') }}</option>
      </select>
    </div>

    <h4>{{ tr('指定的人') }} <span class="count">{{ shares.length }}</span></h4>
    <div class="picker">
      <input v-model="search" :placeholder="tr('搜尋姓名或帳號，加入分享對象')" />
      <div v-if="search.trim() || !shares.length" class="cands">
        <div v-if="loadError" class="err small">{{ loadError }}</div>
        <button v-for="p in candidates" :key="p.id" class="cand" @click="add(p.id)">
          <Icon name="plus" :size="12" /> {{ p.displayName }} <span class="muted small">{{ p.username }}</span>
        </button>
        <div v-if="!loadError && !candidates.length" class="muted small">{{ search.trim() ? tr('找不到符合的使用者。') : tr('沒有其他使用者可以分享。') }}</div>
      </div>
    </div>
    <div v-if="shares.length" class="list">
      <div v-for="s in shares" :key="s.userId" class="share">
        <span class="nm">{{ byId.get(s.userId)?.displayName ?? tr('（已停用的使用者）') }}<span class="muted small"> {{ byId.get(s.userId)?.username }}</span></span>
        <select v-model="s.permission">
          <option value="view">{{ tr('只能看') }}</option>
          <option value="edit">{{ tr('可以編輯') }}</option>
        </select>
        <button class="x" :title="tr('移除')" @click="remove(s.userId)"><Icon name="close" :size="12" /></button>
      </div>
    </div>
    <p v-if="everyone !== 'none' && shares.length" class="muted small">{{ tr('同一個人以權限比較高的為準（例如所有人都可以看，但某人可以編輯）。') }}</p>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="saving" @click="save">{{ saving ? tr('儲存中…') : tr('儲存') }}</button>
    </template>
  </Modal>
</template>

<style scoped>
.row { display: flex; align-items: center; gap: 8px; }
.everyone { border: 1px solid var(--line); padding: 10px 12px; margin: 8px 0 14px; }
.spacer { flex: 1; }
h4 { font-size: 13px; margin: 0 0 6px; display: flex; align-items: center; gap: 6px; }
.count { font-size: 12px; font-weight: 600; background: #F2F4F7; color: #475467; border-radius: 10px; padding: 0 7px; }
.picker input { width: 100%; }
.cands { border: 1px solid var(--line); border-top: none; max-height: 180px; overflow: auto; padding: 4px; display: flex; flex-direction: column; }
.cand { display: flex; align-items: center; gap: 6px; border: none; background: none; text-align: left; padding: 5px 6px; font-size: 13px; cursor: pointer; }
.cand:hover { background: #F3F2F1; }
.list { margin-top: 8px; border: 1px solid var(--line); max-height: 240px; overflow: auto; }
.share { display: flex; align-items: center; gap: 8px; padding: 6px 10px; border-bottom: 1px solid #F2F4F7; font-size: 13px; }
.share:last-child { border-bottom: none; }
.share .nm { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.x { border: none; background: none; padding: 4px; cursor: pointer; color: var(--fg-2); display: flex; }
.err { color: var(--danger); }
</style>
