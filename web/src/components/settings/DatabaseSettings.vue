<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import type { DatabaseProvider, DatabaseStatus, DatabaseSummary } from '@/api/types'

/** 管理員：後台資料（設定、帳號、報表、語意模型、發佈快照、加密金鑰）存在哪裡。切換後要重新啟動服務才會生效。 */
const app = useAppStore()
const status = ref<DatabaseStatus>()
const provider = ref<DatabaseProvider>('sqlite')
const connection = ref('')
/** SQL Server 的 schema：預設專案名稱 fusionbi，和同一個資料庫裡其他系統的資料表分開 */
const schema = ref('')
const schemaValid = computed(() => !schema.value.trim() || /^[A-Za-z_][A-Za-z0-9_]{0,127}$/.test(schema.value.trim()))
const effectiveSchema = computed(() => schema.value.trim() || status.value?.defaultSchema || 'fusionbi')
const testing = ref(false)
const migrating = ref(false)
const saving = ref(false)
/** 這次已經把資料轉移到哪個目標（同一個目標才算數；改了連線字串要重新轉移） */
const migratedTo = ref('')
const result = ref<{ ok: boolean; message: string }>()
/** 目前的資料庫裡有哪些資料（切換時會搬過去的內容） */
const summary = ref<DatabaseSummary>()
/** 測試連線時看到的：目標裡原本已經有幾份資料（null = 還沒有資料表） */
const existing = ref<number | null>()
const moving = computed(() => !sameAsActive.value)
const targetKey = computed(() => `${provider.value}|${connection.value.trim()}|${provider.value === 'sqlServer' ? effectiveSchema.value.toLowerCase() : ''}`)
const migrated = computed(() => !!migratedTo.value && migratedTo.value === targetKey.value)
const targetBody = () => ({ provider: provider.value, connectionString: connection.value.trim(), schema: provider.value === 'sqlServer' ? effectiveSchema.value : undefined })
const sizeText = (b: number) => (b >= 1024 * 1024 ? `${(b / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(b / 1024))} KB`)

const options: { id: DatabaseProvider; title: string; desc: string }[] = [
  { id: 'sqlite', title: tr('本機 SQLite'), desc: tr('預設。一個資料庫檔案（fusionbi.db，放在資料夾裡），不需要另外安裝資料庫；備份或搬家複製這個檔即可。適合單台伺服器。') },
  { id: 'sqlServer', title: tr('遠端 SQL Server'), desc: tr('公司的 MSSQL。多台伺服器可共用，備份交給 DBA。帳號需要能建立資料表（第一次可自動建立資料庫）。') },
]

const placeholder = computed(() =>
  provider.value === 'sqlite'
    ? tr('Data Source=fusionbi.db（留空 = 資料夾中的 fusionbi.db；相對路徑以資料夾為基準）')
    : 'Server=sql01;Database=FusionBI;User Id=fusionbi;Password=…;TrustServerCertificate=True',
)
const sameAsActive = computed(() => !!status.value && provider.value === status.value.provider && !connection.value.trim()
  && (provider.value !== 'sqlServer' || effectiveSchema.value.toLowerCase() === (status.value.schema ?? '').toLowerCase()))
const ready = computed(() => schemaValid.value && (provider.value !== 'sqlServer' || !!connection.value.trim()))

async function load() {
  try {
    const s = await api.databaseStatus()
    status.value = s
    provider.value = s.configured.provider
    schema.value = s.configured.schema ?? ''
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
  try { summary.value = await api.databaseSummary() } catch { summary.value = undefined }
}
onMounted(load)
watch([provider, connection, schema], () => { existing.value = undefined })
watch(provider, () => {
  result.value = undefined
  connection.value = ''
  schema.value = provider.value === 'sqlServer' ? (status.value?.configured.schema ?? '') : ''
})

async function runTest() {
  testing.value = true
  result.value = undefined
  try {
    const r = await api.testDatabase(targetBody())
    result.value = r
    existing.value = r.ok ? r.existing ?? null : undefined
  } catch (e) {
    result.value = { ok: false, message: errorMessage(e) }
  } finally {
    testing.value = false
  }
}

/** 資料庫轉移：把目前的資料複製到目標並逐筆檢查；不切換，原本的資料庫照常使用 */
async function migrate() {
  const name = options.find(o => o.id === provider.value)!.title
  const msg = tr('把目前資料庫的所有資料複製到「{0}」，並逐筆檢查？目前的資料庫不會被修改，也還不會切換。', name)
    + (existing.value ? '\n\n' + tr('目標已經有 {0} 份資料：同名的會被覆蓋，其他的會留著。', existing.value) : '')
  if (!confirm(msg)) return
  migrating.value = true
  result.value = undefined
  try {
    const r = await api.migrateDatabase(targetBody())
    if (r.ok) {
      migratedTo.value = targetKey.value
      existing.value = r.existing ?? null
      result.value = { ok: true, message: tr('資料庫轉移完成：已複製 {0} 份資料，並逐筆讀回來確認內容都一樣。確認沒問題後，按「儲存並切換」再重新啟動服務。', r.copied ?? 0) }
    } else result.value = { ok: false, message: r.message ?? tr('轉移失敗') }
  } catch (e) {
    result.value = { ok: false, message: errorMessage(e) }
  } finally {
    migrating.value = false
  }
}

/** 儲存並切換：只改用哪個資料庫，不複製資料（要搬資料先按「資料庫轉移」） */
async function save() {
  const name = options.find(o => o.id === provider.value)!.title
  const empty = !migrated.value && !existing.value
  const msg = migrated.value
    ? tr('切換到「{0}」？重新啟動服務後生效。', name)
    : empty
      ? tr('還沒有把資料轉移到「{0}」，目標看起來是空的：切換後會是全新的資料庫（只會匯入資料夾裡的範例資料），目前的報表、帳號、設定都不會出現。\n\n要先按「資料庫轉移」嗎？按「確定」直接切換，「取消」回去轉移。', name)
      : tr('這次還沒有做資料庫轉移：切換到「{0}」後，會看到目標裡原本的 {1} 份資料，不是目前的資料。確定要直接切換？', name, existing.value ?? 0)
  if (!confirm(msg)) return
  saving.value = true
  try {
    const r = await api.saveDatabase({ ...targetBody(), copyData: false })
    result.value = { ok: r.ok, message: r.ok ? tr('已儲存。請現在重新啟動服務（IIS：回收應用程式集區），之後就會使用新的資料庫。') : r.message }
    if (r.ok) {
      connection.value = ''
      migratedTo.value = ''
      await load()
    }
  } catch (e) {
    result.value = { ok: false, message: errorMessage(e) }
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section v-if="status" class="narrow">
    <h2>{{ tr('資料庫') }}</h2>
    <p class="muted">
      {{ tr('後台資料（連線設定、帳號、報表、語意模型、發佈快照、加密金鑰）存放的位置。MCP 查詢到的報表資料不會存在這裡，仍然是每次向資料來源即時取得、在 DuckDB 中計算。') }}
    </p>

    <div class="current">
      <div><b>{{ tr('目前使用') }}</b>：{{ options.find(o => o.id === status!.provider)?.title }}
        <code v-if="status.connection">{{ status.connection }}</code>
        <span v-if="status.schema"> · schema <code>{{ status.schema }}</code></span></div>
      <div class="muted small">{{ tr('資料夾：') }}<code>{{ status.dataDirectory }}</code></div>
      <div v-if="status.restartRequired" class="warn">
        <Icon name="info" :size="14" /> {{ tr('已改為「{0}」，重新啟動服務後生效。', options.find(o => o.id === status!.configured.provider)?.title) }}
      </div>
    </div>

    <div v-if="status.lockedByEnvironment" class="result bad">
      {{ tr('目前由環境變數') }} <code>FUSIONBI_DB_PROVIDER</code> / <code>FUSIONBI_DB_CONNECTION</code> / <code>FUSIONBI_DB_SCHEMA</code> {{ tr('指定，要切換請修改環境變數。') }}
    </div>

    <template v-else>
      <div class="modes">
        <label v-for="o in options" :key="o.id" class="mode" :class="{ on: provider === o.id }">
          <input v-model="provider" type="radio" :value="o.id" />
          <div><b>{{ o.title }}</b><span>{{ o.desc }}</span></div>
        </label>
      </div>

      <div class="step">
        <label class="field"><span>{{ tr('連線字串{0}', provider === 'sqlite' ? tr('（選填）') : '') }}</span>
          <input v-model="connection" :placeholder="placeholder" autocomplete="off" spellcheck="false" />
        </label>
        <p class="muted small">
          {{ tr('連線字串存在資料夾的') }} <code>database.json</code>{{ tr('（已列入 .gitignore）。密碼也可以寫成') }} <code>{{ tr('${環境變數名稱}') }}</code>{{ tr('，例如') }} <code>Password=${FUSIONBI_DB_PASSWORD}</code>。
        </p>
        <template v-if="provider === 'sqlServer'">
          <label class="field"><span>Schema</span>
            <input v-model="schema" :placeholder="status.defaultSchema" autocomplete="off" spellcheck="false" maxlength="128" />
          </label>
          <p v-if="!schemaValid" class="bad-text small">{{ tr('只能用英文字母、數字與底線，且不能以數字開頭。') }}</p>
          <p v-else class="muted small">
            {{ tr('資料表會建立在') }} <code>{{ effectiveSchema }}.fb_documents</code>{{ tr('，和同一個資料庫裡其他系統的資料表分開。留空 = 預設的') }} <code>{{ status.defaultSchema }}</code>{{ tr('；schema 不存在時會自動建立（帳號需要 CREATE SCHEMA 權限）。 舊版放在') }} <code>dbo.fb_documents</code> {{ tr('的資料，第一次使用時會整張搬過來。') }}
          </p>
        </template>
      </div>


      <!-- 搬移前先看清楚：會搬哪些資料、哪些不會搬、要注意什麼 -->
      <div v-if="moving && summary" class="move">
        <div class="move-head">
          <b>{{ tr('資料庫轉移') }}</b>
          <span v-if="migrated" class="done"><Icon name="check" :size="12" /> {{ tr('已轉移並檢查完成') }}</span>
        </div>
        <p class="small lead">{{ tr('從舊的資料庫換到新的（例如先用 SQLite 上線，之後改 SQL Server）時，先按「資料庫轉移」把目前的資料複製過去，再按「儲存並切換」。會轉移的資料：') }}</p>
        <ul class="counts">
          <li><strong>{{ summary.reports }}</strong>{{ tr('份報表') }}</li>
          <li><strong>{{ summary.snapshots }}</strong>{{ tr('份發佈快照') }}</li>
          <li><strong>{{ summary.uploads }}</strong>{{ tr('個自訂資料集（說明與權限）') }}</li>
          <li><strong>{{ summary.users }}</strong>{{ tr('位使用者') }}</li>
        </ul>
        <p class="small">{{ tr('另外還有系統設定、資料來源連線、資料模型與加密金鑰，一共 {0} 份。複製完會逐筆讀回來比對；目前的資料庫不會被修改，可以重複轉移。', summary.total) }}</p>
        <p v-if="existing && !migrated" class="small warn-line"><Icon name="warning" :size="12" /> {{ tr('目標已經有 {0} 份資料：同名的會被覆蓋，其他的會留著。', existing) }}</p>
        <p v-if="summary.uploadFiles" class="small">
          <Icon name="info" :size="12" /> {{ tr('自訂資料集的資料檔（{0} 個，{1}）不會搬進資料庫，仍然放在資料夾的', summary.uploadFiles, sizeText(summary.uploadBytes)) }} <code>uploads/</code>{{ tr('。只有一台伺服器不用處理；多台伺服器要共用這個資料夾，或把它一起複製過去。') }}
        </p>
        <p class="small"><Icon name="info" :size="12" /> {{ tr('轉移之後到重新啟動之前做的修改不會帶過去：建議在沒人使用時，轉移、儲存並切換、重新啟動一次做完。') }}</p>
      </div>

      <div v-if="result" class="result" :class="result.ok ? 'ok' : 'bad'">{{ result.message }}</div>
      <div class="actions">
        <button class="btn" :disabled="testing || !ready" @click="runTest"><span v-if="testing" class="spinner sm" /> {{ tr('測試連線') }}</button>
        <button class="btn" :disabled="migrating || saving || !ready || sameAsActive" :title="tr('把目前的資料複製到新的資料庫並逐筆檢查，不切換')" @click="migrate"><span v-if="migrating" class="spinner sm" /> {{ tr('資料庫轉移') }}</button>
        <button class="btn primary" :disabled="saving || migrating || !ready || sameAsActive" @click="save">{{ tr('儲存並切換') }}</button>
      </div>
      <p class="muted small">
        {{ tr('切換後請重新啟動服務。第一次使用全新的資料庫時，會自動建立資料表；沒有做資料庫轉移的話，只會匯入資料夾裡的範例資料。 刪除資料夾中的') }} <code>database.json</code> {{ tr('再重新啟動，會回到預設的本機 SQLite。') }}
      </p>
    </template>
  </section>
</template>

<style scoped>
.bad-text { color: #B42318; margin: 0; }
.narrow { max-width: 720px; }
.narrow > p { line-height: 1.7; }
.current { background: #fff; border: 1px solid var(--line); padding: 12px 16px; margin-bottom: 12px; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
.current code, .step code, p code, .result code { background: #F3F2F1; padding: 1px 6px; font-size: 12px; word-break: break-all; }
.warn { color: #8A6100; display: flex; gap: 6px; align-items: center; }
.modes { display: grid; grid-template-columns: repeat(2, 1fr); gap: 8px; margin-bottom: 12px; }
.mode { display: flex; gap: 8px; align-items: flex-start; border: 1px solid var(--line); background: #fff; padding: 10px 12px; cursor: pointer; font-size: 13px; line-height: 1.6; }
.mode.on { border-color: #252423; box-shadow: 0 0 0 1px #252423; }
.mode input { margin-top: 4px; }
.mode div { display: flex; flex-direction: column; }
.mode span { color: var(--fg-2); font-size: 12px; }
.step { background: #fff; border: 1px solid var(--line); padding: 14px 16px; margin-bottom: 12px; display: flex; flex-direction: column; gap: 8px; }
.field input { width: 100%; box-sizing: border-box; font-family: ui-monospace, monospace; font-size: 12px; }
.move { background: #fff; border: 1px solid var(--line); border-left: 3px solid #0F6CBD; padding: 12px 16px; margin: 0 0 12px; font-size: 13px; line-height: 1.6; }
.move p { margin: 6px 0 0; color: var(--fg-2); }
.move-head { display: flex; align-items: center; gap: 10px; }
.move-head .done { color: #0B5A08; font-size: 12px; display: inline-flex; gap: 4px; align-items: center; }
.move p.lead { margin: 4px 0 0; }
.move p :deep(svg) { vertical-align: -2px; margin-right: 2px; }
.move p code { background: #F3F2F1; padding: 1px 6px; font-size: 12px; }
.counts { list-style: none; display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 8px; padding: 0; margin: 8px 0 0; }
.counts li { border: 1px solid var(--line); padding: 6px 10px; display: flex; align-items: baseline; gap: 4px; font-size: 12px; color: var(--fg-2); }
.counts strong { font-size: 18px; color: var(--fg); font-variant-numeric: tabular-nums; }
.warn-line { color: #8A6100 !important; }
.result { white-space: pre-line; padding: 8px 12px; font-size: 13px; margin-bottom: 12px; }
.result.ok { background: #DFF6DD; color: #0B5A08; }
.result.bad { background: #FDE7E9; color: #A4262C; }
.actions { display: flex; gap: 8px; margin-bottom: 8px; }
@media (max-width: 700px) { .modes { grid-template-columns: 1fr; } .actions { flex-wrap: wrap; } .counts { grid-template-columns: repeat(2, 1fr); } }
</style>
