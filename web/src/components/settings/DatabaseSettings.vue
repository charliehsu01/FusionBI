<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import { useAppStore } from '@/stores/app'
import type { DatabaseProvider, DatabaseStatus } from '@/api/types'

/** 管理員：後台資料（設定、帳號、報表、語意模型、發佈快照、加密金鑰）存在哪裡。切換後要重新啟動服務才會生效。 */
const app = useAppStore()
const status = ref<DatabaseStatus>()
const provider = ref<DatabaseProvider>('sqlite')
const connection = ref('')
/** SQL Server 的 schema：預設專案名稱 fusionbi，和同一個資料庫裡其他系統的資料表分開 */
const schema = ref('')
const schemaValid = computed(() => !schema.value.trim() || /^[A-Za-z_][A-Za-z0-9_]{0,127}$/.test(schema.value.trim()))
const effectiveSchema = computed(() => schema.value.trim() || status.value?.defaultSchema || 'fusionbi')
const copyData = ref(true)
const testing = ref(false)
const saving = ref(false)
const result = ref<{ ok: boolean; message: string }>()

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
}
onMounted(load)
watch(provider, () => {
  result.value = undefined
  connection.value = ''
  schema.value = provider.value === 'sqlServer' ? (status.value?.configured.schema ?? '') : ''
})

async function runTest() {
  testing.value = true
  result.value = undefined
  try {
    result.value = await api.testDatabase({ provider: provider.value, connectionString: connection.value.trim(), schema: provider.value === 'sqlServer' ? effectiveSchema.value : undefined })
  } catch (e) {
    result.value = { ok: false, message: errorMessage(e) }
  } finally {
    testing.value = false
  }
}

async function save() {
  const name = options.find(o => o.id === provider.value)!.title
  const msg = copyData.value
    ? tr('切換到「{0}」，並把目前所有資料複製過去（目標已有同名資料會被覆蓋）？重新啟動服務後生效。', name)
    : tr('切換到「{0}」，但不複製資料？重新啟動後會看到目標中的資料（全新的資料庫會自動匯入資料夾裡的資料）。', name)
  if (!confirm(msg)) return
  saving.value = true
  try {
    const r = await api.saveDatabase({ provider: provider.value, connectionString: connection.value.trim(), copyData: copyData.value, schema: provider.value === 'sqlServer' ? effectiveSchema.value : undefined })
    result.value = { ok: r.ok, message: r.ok ? tr('已儲存{0}。請重新啟動服務（IIS：回收應用程式集區）。', r.copied ? tr('，複製了 {0} 份資料', r.copied) : '') : r.message }
    if (r.ok) {
      connection.value = ''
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

      <label class="check">
        <input v-model="copyData" type="checkbox" />
        <div>{{ tr('把目前的資料複製到新的位置') }}<span>{{ tr('建議勾選。原本的資料會保留，隨時可以切回來。') }}</span></div>
      </label>

      <div v-if="result" class="result" :class="result.ok ? 'ok' : 'bad'">{{ result.message }}</div>
      <div class="actions">
        <button class="btn" :disabled="testing || !ready" @click="runTest"><span v-if="testing" class="spinner sm" /> {{ tr('測試連線') }}</button>
        <button class="btn primary" :disabled="saving || !ready || sameAsActive" @click="save">{{ tr('儲存並切換') }}</button>
      </div>
      <p class="muted small">
        {{ tr('切換後請重新啟動服務。第一次使用全新的資料庫時，會自動建立資料表；若沒有勾選複製，會匯入資料夾裡的範例資料。 刪除資料夾中的') }} <code>database.json</code> {{ tr('再重新啟動，會回到預設的本機 SQLite。') }}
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
.check { display: flex; gap: 10px; align-items: flex-start; padding: 10px 12px; border: 1px solid var(--line); background: #fff; font-size: 13px; line-height: 1.6; cursor: pointer; margin: 0 0 12px; }
.check input { margin-top: 4px; }
.check div { display: flex; flex-direction: column; }
.check span { color: var(--fg-2); font-size: 12px; }
.result { padding: 8px 12px; font-size: 13px; margin-bottom: 12px; }
.result.ok { background: #DFF6DD; color: #0B5A08; }
.result.bad { background: #FDE7E9; color: #A4262C; }
.actions { display: flex; gap: 8px; margin-bottom: 8px; }
@media (max-width: 700px) { .modes { grid-template-columns: 1fr; } .actions { flex-wrap: wrap; } }
</style>
