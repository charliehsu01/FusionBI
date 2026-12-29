<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import SharingEditor from './SharingEditor.vue'
import { api, errorMessage } from '@/api/client'
import type { UploadColumnType, UploadedDataset, UploadPreview, UploadQuota, UploadVisibility } from '@/api/types'

/**
 * 上傳 CSV / Excel：選檔 → 預覽（工作表、標題列、編碼、欄位名稱與型別）→ 匯入。
 * 傳入 target 時是更新既有資料集（取代或附加）。
 */
/** defaultVisibility：新資料集預設誰可以使用（設定頁的「公開資料集」用 everyone） */
const props = defineProps<{ target?: UploadedDataset; defaultVisibility?: UploadVisibility }>()
const emit = defineEmits<{ close: []; done: [dataset: UploadedDataset] }>()

const quota = ref<UploadQuota>()
const preview = ref<UploadPreview>()
const busy = ref(false)
const error = ref<string>()
const dragging = ref(false)
const fileInput = ref<HTMLInputElement>()

// 匯入設定
const name = ref('')
const tableName = ref('')
const description = ref('')
const mode = ref<'replace' | 'append'>('replace')
const visibility = ref<UploadVisibility>(props.defaultVisibility ?? 'private')
const sharedWith = ref<string[]>([])
interface ColState { source: string; name: string; type: UploadColumnType; include: boolean }
const cols = ref<ColState[]>([])

const typeLabels: Record<UploadColumnType, string> = { string: tr('文字'), number: tr('數字'), date: tr('日期'), boolean: tr('是非') }
const accept = '.csv,.tsv,.txt,.xlsx,.xlsm'
const isCsv = computed(() => !!preview.value && !preview.value.sheets.length)

onMounted(async () => {
  try { quota.value = (await api.uploads()).quota } catch { /* 顯示不了配額不影響上傳 */ }
})

const mb = (b: number) => b < 1024 * 1024 ? Math.max(1, Math.round(b / 1024)) + ' KB' : (b / 1024 / 1024).toFixed(b < 10 * 1024 * 1024 ? 1 : 0) + ' MB'

async function pick(file?: File) {
  if (!file) return
  error.value = undefined
  if (quota.value && file.size > quota.value.maxFileBytes) {
    error.value = tr('檔案 {0}，超過單檔上限 {1}。', mb(file.size), mb(quota.value.maxFileBytes))
    return
  }
  busy.value = true
  try {
    apply(await api.uploadPreview(file), true)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

function apply(p: UploadPreview, first: boolean) {
  preview.value = p
  // 欄位：保留使用者已調整過的設定（同名的欄位）
  const old = new Map(cols.value.map(c => [c.source, c]))
  cols.value = p.columns.map(c => old.get(c.source) ?? { source: c.source, name: c.name, type: c.type, include: true })
  if (first && !props.target) {
    name.value = p.fileName.replace(/\.[^.]+$/, '')
    tableName.value = suggestTable(name.value)
  }
}

const suggestTable = (n: string) => {
  const s = n.toLowerCase().replace(/[^a-z0-9_]+/g, '_').replace(/^_+|_+$/g, '').replace(/_{2,}/g, '_')
  return !s ? '' : /^\d/.test(s) ? 't_' + s : s.slice(0, 40)
}

async function repreview(changes: { sheet?: string | null; headerRow?: number; encoding?: string | null }) {
  if (!preview.value) return
  busy.value = true
  error.value = undefined
  try {
    apply(await api.uploadRepreview(preview.value.token, {
      sheet: changes.sheet ?? preview.value.sheet,
      // 換工作表時重新判斷標題在哪一列（0 = 自動）
      headerRow: changes.headerRow ?? (changes.sheet !== undefined ? 0 : preview.value.headerRow),
      encoding: changes.encoding ?? (isCsv.value ? preview.value.encoding : null),
    }), false)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

function onDrop(e: DragEvent) {
  dragging.value = false
  void pick(e.dataTransfer?.files?.[0])
}

const included = computed(() => cols.value.filter(c => c.include))
const tableNameError = computed(() => !props.target && tableName.value && !/^[a-z_][a-z0-9_]*$/.test(tableName.value) ? tr('只能用小寫英文、數字、底線，開頭不能是數字') : '')
const canImport = computed(() => !!preview.value && !busy.value && included.value.length > 0 && !tableNameError.value && (!!props.target || !!name.value.trim()))

/** 附加模式：原本有、新檔案沒有的欄位會是空白；新檔案多的欄位不匯入 */
const appendNote = computed(() => {
  if (!props.target || mode.value !== 'append' || !preview.value) return ''
  const have = new Set(included.value.map(c => c.name))
  const want = props.target.columns.map(c => c.name)
  const missing = want.filter(n => !have.has(n))
  const extra = included.value.map(c => c.name).filter(n => !want.includes(n))
  return [missing.length ? tr('新檔案缺少：{0}（會是空白）', missing.join('、')) : '', extra.length ? tr('原本沒有、不會匯入：{0}', extra.join('、')) : ''].filter(Boolean).join('；')
})

async function doImport() {
  if (!preview.value || !canImport.value) return
  busy.value = true
  error.value = undefined
  try {
    const ds = await api.uploadCommit({
      token: preview.value.token,
      mode: props.target ? mode.value : 'new',
      targetId: props.target?.id,
      name: name.value.trim() || undefined,
      tableName: tableName.value.trim() || undefined,
      description: description.value.trim() || undefined,
      sheet: preview.value.sheet,
      headerRow: preview.value.headerRow,
      encoding: isCsv.value ? preview.value.encoding : null,
      columns: cols.value.map(c => ({ source: c.source, name: c.name.trim() || c.source, type: c.type, include: c.include })),
      visibility: visibility.value,
      sharedWith: sharedWith.value,
    })
    emit('done', ds)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

const cell = (v: unknown) => (v === null || v === undefined ? '' : typeof v === 'boolean' ? (v ? tr('是') : tr('否')) : String(v))
</script>

<template>
  <Modal :title="target ? tr('更新資料：{0}', target.name) : tr('上傳 CSV / Excel')" width="1100px" @close="emit('close')">
    <!-- 選檔 -->
    <div v-if="!preview" class="drop" :class="{ dragging }" @dragover.prevent="dragging = true" @dragleave="dragging = false" @drop.prevent="onDrop" @click="fileInput?.click()">
      <input ref="fileInput" type="file" :accept="accept" hidden @change="pick(($event.target as HTMLInputElement).files?.[0])" />
      <Icon name="upload" :size="32" />
      <div class="drop-title">{{ busy ? tr('讀取中…') : tr('把檔案拖到這裡，或按一下選擇檔案') }}</div>
      <div class="muted small">{{ tr('支援 CSV、TSV、Excel（.xlsx）。CSV 的 UTF-8、Big5 編碼會自動判斷。') }}</div>
      <div v-if="quota" class="muted small">{{ tr('單檔上限 {0} · 個人空間已用 {1} / {2}', mb(quota.maxFileBytes), mb(quota.usedBytes), mb(quota.quotaBytes)) }}</div>
      <span v-if="busy" class="spinner" />
    </div>

    <template v-else>
      <div class="file-bar">
        <Icon name="table" :size="14" /> <b>{{ preview.fileName }}</b>
        <span class="muted small">{{ tr('{0} · {1} 列 · {2} 欄', mb(preview.bytes), preview.totalRows.toLocaleString(), preview.columns.length) }}</span>
        <button class="btn sm" :disabled="busy" @click="preview = undefined; cols = []">{{ tr('換一個檔案') }}</button>
      </div>

      <div class="layout">
        <div class="settings">
          <label v-if="preview.sheets.length > 1" class="field"><span>{{ tr('工作表') }}</span>
            <select :value="preview.sheet" :disabled="busy" @change="repreview({ sheet: ($event.target as HTMLSelectElement).value })">
              <option v-for="s in preview.sheets" :key="s" :value="s">{{ s }}</option>
            </select>
          </label>
          <label class="field"><span>{{ tr('標題在第幾列') }}</span>
            <input type="number" min="1" max="50" :value="preview.headerRow" :disabled="busy" @change="repreview({ headerRow: Number(($event.target as HTMLInputElement).value) || 1 })" />
          </label>
          <label v-if="isCsv" class="field"><span>{{ tr('文字編碼') }}</span>
            <select :value="preview.encoding" :disabled="busy" @change="repreview({ encoding: ($event.target as HTMLSelectElement).value })">
              <option value="utf-8">UTF-8</option>
              <option value="big5">{{ tr('Big5（繁中 Excel 存的 CSV）') }}</option>
            </select>
            <span class="muted small">{{ tr('中文變亂碼時換另一種') }}</span>
          </label>

          <template v-if="target">
            <div class="field"><span>{{ tr('更新方式') }}</span>
              <label class="opt"><input v-model="mode" type="radio" value="replace" /> {{ tr('取代：整份換成新檔案') }}</label>
              <label class="opt"><input v-model="mode" type="radio" value="append" /> {{ tr('附加：加在原本的資料後面') }}</label>
              <div v-if="appendNote" class="note small">{{ appendNote }}</div>
            </div>
          </template>
          <template v-else>
            <label class="field"><span>{{ tr('資料集名稱') }}</span><input v-model="name" :placeholder="tr('例如：2027 業績目標')" @input="!tableName && (tableName = suggestTable(name))" /></label>
            <label class="field"><span>{{ tr('報表中的資料表名稱') }}</span><input v-model="tableName" :placeholder="tr('例如 sales_target')" />
              <span v-if="tableNameError" class="err small">{{ tableNameError }}</span>
              <span v-else class="muted small">{{ tr('SQL 裡用這個名稱；留空會自動取名') }}</span>
            </label>
            <label class="field"><span>{{ tr('說明（選填，AI 也會參考）') }}</span><textarea v-model="description" rows="2" :placeholder="tr('例如：各門市 2027 每月營收目標，單位：元')" /></label>
            <div class="field"><span>{{ tr('誰可以使用') }}</span><SharingEditor v-model:visibility="visibility" v-model:shared-with="sharedWith" /></div>
          </template>
        </div>

        <div class="data">
          <div class="muted small">{{ tr('勾選要匯入的欄位，可以改名稱和型別。下面是前 {0} 列（已依型別轉換）：', Math.min(20, preview.rows.length)) }}</div>
          <div class="grid-wrap">
            <span v-if="busy" class="spinner overlay" />
            <table class="grid">
              <thead>
                <tr>
                  <th v-for="c in cols" :key="c.source" :class="{ off: !c.include }">
                    <label class="inc"><input v-model="c.include" type="checkbox" /></label>
                    <input v-model="c.name" class="cname" :disabled="!c.include" :title="c.source !== c.name ? tr('原本：{0}', c.source) : ''" />
                    <select v-model="c.type" class="ctype" :disabled="!c.include">
                      <option v-for="(l, t) in typeLabels" :key="t" :value="t">{{ l }}</option>
                    </select>
                    <div v-if="preview.columns.find(x => x.source === c.source)?.invalid" class="bad">{{ tr('⚠ {0} 個值不符', preview.columns.find(x => x.source === c.source)?.invalid) }}</div>
                  </th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="(r, i) in preview.rows.slice(0, 20)" :key="i">
                  <td v-for="c in cols" :key="c.source" :class="{ off: !c.include, num: c.type === 'number' }">{{ cell(r[preview.columns.find(x => x.source === c.source)?.name ?? c.source]) }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <div class="muted small">{{ tr('改了型別後，匯入時會依新的型別轉換；轉不過去的值會變成空白。') }}</div>
          <ul v-if="preview.warnings.length" class="warn small"><li v-for="w in preview.warnings" :key="w">{{ w }}</li></ul>
        </div>
      </div>
    </template>

    <div v-if="error" class="error-box small"><Icon name="warning" :size="14" /> {{ error }}</div>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="!canImport" @click="doImport">
        <span v-if="busy && preview" class="spinner sm" /> {{ target ? (mode === 'append' ? tr('附加資料') : tr('取代資料')) : tr('匯入') }}{{ preview ? tr('（{0} 列）', preview.totalRows.toLocaleString()) : '' }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.drop { border: 2px dashed #C8C6C4; padding: 48px 24px; display: flex; flex-direction: column; align-items: center; gap: 8px; cursor: pointer; color: var(--fg-2); text-align: center; }
.drop:hover, .drop.dragging { border-color: var(--accent); background: #F3F9FF; color: var(--accent); }
.drop-title { font-size: 15px; font-weight: 600; }
.file-bar { display: flex; align-items: center; gap: 8px; margin-bottom: 10px; }
.layout { display: grid; grid-template-columns: 300px minmax(0, 1fr); gap: 16px; }
.settings { display: flex; flex-direction: column; gap: 10px; }
.field { display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
.field > span:first-child { font-weight: 600; }
.opt { display: flex; align-items: center; gap: 6px; font-size: 13px; }
.opt input, .inc input { width: auto; flex: none; margin: 0; }
.note { background: #FFF4CE; padding: 4px 6px; }
.data { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
.grid-wrap { position: relative; overflow: auto; max-height: calc(52 * var(--vh, 1vh)); border: 1px solid var(--line); }
.overlay { position: absolute; top: 40%; left: 50%; }
.grid { border-collapse: collapse; font-size: 12px; min-width: 100%; }
.grid th { position: sticky; top: 0; background: #FAF9F8; border-bottom: 1px solid var(--line); border-right: 1px solid #EDEBE9; padding: 4px; vertical-align: top; min-width: 120px; text-align: left; }
.grid th.off { opacity: 0.5; }
.grid td { border-bottom: 1px solid #F3F2F1; border-right: 1px solid #F3F2F1; padding: 3px 6px; white-space: nowrap; max-width: 220px; overflow: hidden; text-overflow: ellipsis; }
.grid td.off { color: #C8C6C4; }
.grid td.num { text-align: right; font-variant-numeric: tabular-nums; }
.inc { display: inline-flex; vertical-align: middle; }
.cname { width: calc(100% - 22px); font-size: 12px; padding: 2px 4px; font-weight: 600; }
.ctype { width: 100%; font-size: 12px; padding: 1px 2px; margin-top: 3px; }
.bad { color: #A4262C; font-size: 12px; font-weight: 400; margin-top: 2px; }
.warn { color: #8A6100; margin: 0; padding-left: 18px; }
.err { color: var(--danger); }
.error-box { margin-top: 10px; color: var(--danger); background: #FDE7E9; padding: 6px 8px; display: flex; gap: 6px; align-items: center; white-space: pre-wrap; }
</style>
