<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import UploadDialog from '@/components/uploads/UploadDialog.vue'
import UploadSettingsDialog from '@/components/uploads/UploadSettingsDialog.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { useAuthStore } from '@/stores/auth'
import type { UploadedDataset, UploadInfo, UploadQuota } from '@/api/types'

/**
 * 上傳的 CSV / Excel 清單，兩種用法：
 * - mode="public"（設定 → 資料來源 → 公開資料集）：「誰可以使用 = 所有人」的資料集，管理員上傳，所有人都能用、不受角色限制。
 * - mode="mine"（治理 → 個人資料集）：自己上傳的資料集，預設只有自己看得到，可以分享給指定的人。
 */
const props = withDefaults(defineProps<{ mode?: 'public' | 'mine' }>(), { mode: 'public' })
const app = useAppStore()
const auth = useAuthStore()
const quota = ref<UploadQuota>()
const items = ref<UploadInfo[]>([])
const loading = ref(false)
const error = ref<string>()
const uploading = ref<{ target?: UploadedDataset } | null>(null)
const editing = ref<UploadedDataset>()
const search = ref('')

async function load() {
  loading.value = true
  error.value = undefined
  try {
    const r = await api.uploads()
    items.value = r.items
    quota.value = r.quota
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(load)

const inScope = (i: UploadInfo) => (props.mode === 'mine' ? i.dataset.ownerId === auth.user?.id : i.dataset.visibility === 'everyone')
const publicItems = computed(() => {
  const q = search.value.trim().toLowerCase()
  return items.value
    .filter(inScope)
    .filter(i => !q || [i.dataset.name, i.dataset.tableName, i.dataset.fileName, i.dataset.description ?? ''].join(' ').toLowerCase().includes(q))
    .sort((a, b) => b.dataset.updatedAt.localeCompare(a.dataset.updatedAt))
})
const total = computed(() => items.value.filter(inScope).length)
const visibilityLabel = (d: UploadedDataset) =>
  d.visibility === 'everyone' ? tr('公開資料集') : d.visibility === 'shared' ? tr('分享給 {0} 人', d.sharedWith.length) : tr('只有自己')
const usedPct = computed(() => (quota.value && quota.value.quotaBytes > 0 ? Math.min(100, Math.round((quota.value.usedBytes / quota.value.quotaBytes) * 100)) : 0))

async function done() {
  uploading.value = null
  editing.value = undefined
  await Promise.all([load(), app.loadCatalog(true)])
}

async function remove(d: UploadedDataset) {
  if (!confirm(tr('刪除{0}「{1}」？\n\n用到它的報表會顯示「找不到資料集」，刪除後無法復原。', props.mode === 'public' ? tr('公開資料集') : tr('資料集'), d.name))) return
  try {
    await api.uploadDelete(d.id)
    app.notify('success', tr('已刪除「{0}」', d.name))
    await done()
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const mb = (b: number) => (b < 1024 * 1024 ? Math.max(1, Math.round(b / 1024)) + ' KB' : (b / 1024 / 1024).toFixed(1) + ' MB')
const when = (s: string) => new Date(s).toLocaleString(dateLocale, { dateStyle: 'short', timeStyle: 'short' })
</script>

<template>
  <section>
    <div v-if="mode === 'public'" class="head">
      <div>
        <h2>{{ tr('公開資料集') }}</h2>
        <p class="muted">{{ tr('管理員上傳的 CSV / Excel，') }}<b>{{ tr('所有人都看得到、都能拿來做報表') }}</b>{{ tr('，不受角色限制。適合放共用的對照表、目標值、組織清單這類不機密的資料。大家在「工具」頁和報表的「加入資料」裡會看到「公開資料集」這一組。') }}</p>
      </div>
      <button class="btn primary" @click="uploading = {}"><Icon name="upload" /> {{ tr('上傳公開資料集') }}</button>
    </div>
    <div v-else class="head">
      <div>
        <h2>{{ tr('個人資料') }}</h2>
        <p class="muted">{{ tr('你上傳的 CSV / Excel。預設只有你自己（和系統管理員）看得到，可以按「設定與分享」分享給指定的人；被分享的人只能使用、不能修改。在「工具」頁和報表的「加入資料」裡是「我的資料」這一組。') }}</p>
        <div v-if="quota && !auth.isAdmin" class="quota">
          <div class="bar"><span :style="{ width: usedPct + '%' }" :class="{ warn: usedPct >= 90 }" /></div>
          <span class="muted small">{{ tr('已用 {0} / {1}，單一檔案上限 {2}', mb(quota.usedBytes), mb(quota.quotaBytes), mb(quota.maxFileBytes)) }}</span>
        </div>
      </div>
      <button class="btn primary" @click="uploading = {}"><Icon name="upload" /> {{ tr('上傳資料集') }}</button>
    </div>

    <div v-if="total > 5" class="filters">
      <input v-model="search" :placeholder="tr('搜尋名稱、資料表或檔名')" />
      <span class="muted small">{{ publicItems.length }} / {{ total }}</span>
    </div>

    <div v-if="error" class="error-box">{{ error }}</div>
    <div v-else-if="loading && !items.length" class="muted"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>

    <template v-else>
      <div v-for="i in publicItems" :key="i.dataset.id" class="row">
        <div class="ds-icon"><Icon name="table" :size="20" /></div>
        <div class="info">
          <div class="name"><b>{{ i.dataset.name }}</b> <code class="tbl">{{ i.dataset.tableName }}</code> <span v-if="mode === 'mine'" class="vis" :class="i.dataset.visibility">{{ visibilityLabel(i.dataset) }}</span></div>
          <div v-if="i.dataset.description" class="muted small">{{ i.dataset.description }}</div>
          <div class="muted small">
            {{ tr('{0} 列，{1} 個欄位；{2}{3}，{4}；', i.dataset.rowCount.toLocaleString(), i.dataset.columns.length, i.dataset.fileName, i.dataset.sheet ? `（${i.dataset.sheet}）` : '', mb(i.dataset.sourceBytes)) }}<template v-if="mode === 'public'">{{ tr('{0} 上傳，', i.dataset.ownerName) }}</template>{{ tr('{0} 更新', when(i.dataset.updatedAt)) }}
          </div>
        </div>
        <div class="actions">
          <button class="btn sm" :title="tr('用新的檔案取代或附加資料')" @click="uploading = { target: i.dataset }"><Icon name="upload" :size="12" /> {{ tr('更新資料') }}</button>
          <button class="btn sm" :title="tr('名稱、說明與誰可以使用')" @click="editing = i.dataset"><Icon :name="mode === 'mine' ? 'share' : 'edit'" :size="12" /> {{ mode === 'mine' ? tr('設定與分享') : tr('設定') }}</button>
          <button class="btn-icon" :title="tr('刪除')" @click="remove(i.dataset)"><Icon name="trash" /></button>
        </div>
      </div>
      <div v-if="!total" class="empty">
        <Icon name="table" :size="28" />
        <p>{{ mode === 'public' ? tr('還沒有公開資料集。上傳一份 CSV 或 Excel，大家就都能在報表裡使用。') : tr('你還沒有上傳任何資料集。上傳 CSV 或 Excel，就能在報表裡和其他資料一起使用。') }}</p>
        <button class="btn" @click="uploading = {}"><Icon name="upload" :size="12" /> {{ mode === 'public' ? tr('上傳公開資料集') : tr('上傳資料集') }}</button>
      </div>
      <p v-else-if="!publicItems.length" class="muted">{{ tr('沒有符合的資料集。') }}</p>
      <p v-if="mode === 'public'" class="muted small note">{{ tr('已經上傳過的資料集，也可以在「工具」頁打開它，按「設定與分享」把「誰可以使用」改成「所有人（公開資料集）」。改回「只有自己」或「指定的人」，就會從這裡移除。') }}</p>
    </template>

    <UploadDialog v-if="uploading" :target="uploading.target" :default-visibility="mode === 'public' ? 'everyone' : 'private'" @close="uploading = null" @done="done" />
    <UploadSettingsDialog v-if="editing" :dataset="editing" @close="editing = undefined" @done="done" />
  </section>
</template>

<style scoped>
.head { display: flex; justify-content: space-between; gap: 24px; align-items: flex-start; margin-bottom: 16px; }
.head h2 { margin: 0 0 6px; }
.head p { margin: 0; line-height: 1.65; max-width: 760px; }
.filters { display: flex; gap: 10px; align-items: center; margin-bottom: 10px; }
.filters input { flex: 1; max-width: 360px; }
.row { display: flex; gap: 14px; align-items: center; background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 12px 14px; margin-bottom: 8px; }
.ds-icon { width: 40px; height: 40px; border-radius: 8px; background: #EBF3FC; color: var(--accent); display: grid; place-items: center; flex: none; }
.info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; }
.name { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; }
.tbl { font-size: 12px; color: var(--fg-2); background: #F3F2F1; padding: 0 6px; border-radius: 4px; }
.actions { display: flex; gap: 6px; align-items: center; flex: none; }
.empty { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 40px 20px; text-align: center; color: var(--fg-2); background: #fff; border: 1px dashed var(--line); border-radius: 6px; }
.empty p { margin: 0; }
.note { margin-top: 14px; line-height: 1.6; }
.quota { display: flex; align-items: center; gap: 10px; margin-top: 10px; }
.bar { width: 180px; height: 6px; background: #EDEBE9; border-radius: 3px; overflow: hidden; }
.bar span { display: block; height: 100%; background: var(--accent); }
.bar span.warn { background: #C50F1F; }
.vis { font-size: 12px; padding: 0 7px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); }
.vis.shared { background: #EBF3FC; color: #0F6CBD; }
.vis.everyone { background: #DFF6DD; color: #107C10; }
/* 窄螢幕：標題與按鈕上下排；每一筆的圖示與名稱留在同一列，按鈕換到下面 */
@media (max-width: 800px) {
  .head { flex-direction: column; align-items: stretch; }
  .row { flex-wrap: wrap; }
  .info { flex: 1 1 calc(100% - 60px); }
  .actions { flex: 1 1 100%; flex-wrap: wrap; padding-left: 54px; }
}
@media (max-width: 480px) {
  .actions { padding-left: 0; }
  .filters { flex-wrap: wrap; }
  .filters input { max-width: none; flex: 1 1 100%; }
  .bar { width: 120px; }
}
</style>
