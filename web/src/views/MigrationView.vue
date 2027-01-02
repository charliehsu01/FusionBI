<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorMessage } from '@/api/client'
import type { MigrationSummary } from '@/api/migration'
import Icon from '@/components/common/Icon.vue'
import MigrationWizard from '@/components/migration/MigrationWizard.vue'
import { statusLabel } from '@/components/migration/labels'
import { useAppStore } from '@/stores/app'

const route = useRoute()
const router = useRouter()
const app = useAppStore()

const items = ref<MigrationSummary[]>([])
const loading = ref(false)
const error = ref<string>()
const uploading = ref(false)
const fileInput = ref<HTMLInputElement>()

const openId = computed(() => typeof route.query.id === 'string' ? route.query.id : undefined)

async function load() {
  loading.value = true
  error.value = undefined
  try {
    items.value = await api.migrations()
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
watch(openId, id => { if (!id) void load() })

async function upload(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  if (!/\.twbx?$/i.test(file.name)) {
    app.notify('error', tr('只支援 Tableau 工作簿（.twb 或 .twbx）。'))
    return
  }
  uploading.value = true
  try {
    const r = await api.createMigration(file)
    void router.push({ name: 'migrations', query: { id: r.id } })
  } catch (err) {
    app.notify('error', errorMessage(err))
  } finally {
    uploading.value = false
  }
}

/** 用內建的測試工作簿試試：不用準備檔案，資料表自動對應到內建的練習資料 */
const trying = ref(false)
async function trySample() {
  trying.value = true
  try {
    const r = await api.createSampleMigration()
    void router.push({ name: 'migrations', query: { id: r.id } })
  } catch (err) {
    app.notify('error', errorMessage(err))
  } finally {
    trying.value = false
  }
}

async function remove(m: MigrationSummary) {
  if (!confirm(tr('刪除「{0}」的轉移紀錄？已經產生的報表不會刪除。', m.workbookName))) return
  try {
    await api.deleteMigration(m.id)
    items.value = items.value.filter(x => x.id !== m.id)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

const when = (s: string) => new Date(s).toLocaleString(undefined, { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' })
</script>

<template>
  <div class="page">
    <MigrationWizard v-if="openId" :id="openId" @close="router.push({ name: 'migrations' })" />
    <section v-else>
      <div class="head">
        <div>
          <h2>{{ tr('轉移報表') }}</h2>
          <p class="muted">{{ tr('上傳 Tableau 工作簿（.twb 或 .twbx），把原本的資料表對應到 FusionBI 的資料來源，系統會轉換計算欄位與圖表，產生一份新報表。新報表直接查詢資料來源，不會用到工作簿裡的擷取資料。') }}</p>
        </div>
        <div class="head-actions">
          <button class="btn" :disabled="trying" :title="tr('用內建的測試工作簿（台灣各區銷售資料）走一次轉移流程，資料表會自動對應到內建的練習資料')" @click="trySample">
            <span v-if="trying" class="spinner sm" /><Icon v-else name="play" /> {{ tr('用範例工作簿試試') }}
          </button>
          <button class="btn primary" :disabled="uploading" @click="fileInput?.click()">
            <span v-if="uploading" class="spinner sm light" /><Icon v-else name="upload" /> {{ tr('上傳 Tableau 工作簿') }}
          </button>
        </div>
        <input ref="fileInput" type="file" accept=".twb,.twbx" hidden @change="upload" />
      </div>

      <div v-if="error" class="error-box">{{ error }}</div>
      <div v-else-if="loading && !items.length" class="muted"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
      <div v-else-if="!items.length" class="empty">
        <Icon name="migrate" :size="28" />
        <p>{{ tr('還沒有轉移紀錄。上傳一份 Tableau 工作簿開始轉移。') }}</p>
        <p class="muted small">{{ tr('.twbx 封裝工作簿裡的擷取資料不會被讀取；只會讀工作簿的結構（資料表、欄位、計算欄位、工作表與儀表板）。') }}</p>
        <button class="btn" :disabled="trying" @click="trySample"><span v-if="trying" class="spinner sm" /><Icon v-else name="play" /> {{ tr('先用範例工作簿試試') }}</button>
      </div>
      <template v-else>
        <div v-for="m in items" :key="m.id" class="row">
          <div class="ds-icon"><Icon name="tableau" :size="20" /></div>
          <div class="info" role="button" tabindex="0" @click="router.push({ name: 'migrations', query: { id: m.id } })" @keydown.enter="router.push({ name: 'migrations', query: { id: m.id } })">
            <div class="name"><b>{{ m.workbookName }}</b> <span class="status" :class="m.status">{{ statusLabel(m.status) }}</span> <span v-if="m.isSample" class="status sample">{{ tr('範例練習') }}</span></div>
            <div class="muted small">
              {{ tr('{0}，{1} 個儀表板、{2} 張工作表', m.fileName, m.dashboards, m.worksheets) }}
              <template v-if="m.status !== 'draft' && m.issues > 0"> · {{ tr('{0} 個項目需要處理', m.issues) }}</template>
            </div>
            <div class="muted small">{{ tr('{0} 建立，{1} 更新', m.createdByName ?? tr('系統管理員'), when(m.updatedAt)) }}</div>
          </div>
          <div class="actions">
            <button v-if="m.reportId" class="btn sm" @click="router.push({ name: 'report', params: { id: m.reportId } })"><Icon name="report" /> {{ tr('開啟報表') }}</button>
            <button class="btn sm" @click="router.push({ name: 'migrations', query: { id: m.id } })">{{ m.status === 'draft' ? tr('繼續') : tr('查看') }}</button>
            <button class="btn-icon" :title="tr('刪除')" @click="remove(m)"><Icon name="trash" /></button>
          </div>
        </div>
      </template>
    </section>
  </div>
</template>

<style scoped>
.page { flex: 1; overflow: auto; padding: 24px 32px; }
.page > section { max-width: 1100px; margin: 0 auto; }
.head { display: flex; justify-content: space-between; gap: 24px; align-items: flex-start; margin-bottom: 16px; }
.head h2 { margin: 0 0 6px; }
.head p { margin: 0; line-height: 1.65; max-width: 720px; }
.head-actions { display: flex; gap: 8px; flex: none; flex-wrap: wrap; justify-content: flex-end; }
.status.sample { background: #EBF3FC; color: #0F6CBD; }
.row { display: flex; gap: 14px; align-items: center; background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 12px 14px; margin-bottom: 8px; }
.ds-icon { width: 40px; height: 40px; border-radius: 8px; background: #EBF3FC; color: var(--accent); display: grid; place-items: center; flex: none; }
.info { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 3px; cursor: pointer; }
.name { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; }
.actions { display: flex; gap: 6px; align-items: center; flex: none; }
.status { font-size: 12px; padding: 0 8px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); }
.status.review { background: #FFF4CE; color: #835B00; }
.status.done { background: #DFF6DD; color: #107C10; }
.empty { display: flex; flex-direction: column; align-items: center; gap: 8px; padding: 40px 20px; text-align: center; color: var(--fg-2); background: #fff; border: 1px dashed var(--line); border-radius: 6px; }
.empty p { margin: 0; max-width: 560px; line-height: 1.6; }
.error-box { background: #FDE7E9; color: #A4262C; border-radius: 4px; padding: 10px 12px; }
@media (max-width: 800px) {
  .page { padding: 16px; }
  .head { flex-direction: column; align-items: stretch; }
  .row { flex-wrap: wrap; }
  .info { flex: 1 1 calc(100% - 60px); }
  .actions { flex: 1 1 100%; padding-left: 54px; }
}
@media (max-width: 480px) { .actions { padding-left: 0; flex-wrap: wrap; } }
</style>
