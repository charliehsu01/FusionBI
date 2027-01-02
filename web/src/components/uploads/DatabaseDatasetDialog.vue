<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import SharingEditor from './SharingEditor.vue'
import { api, errorMessage } from '@/api/client'
import type { DatabaseObject, DatabasePreview, PersonalDbConnectionChoice, PersonalDbInput, UploadedDataset, UploadVisibility } from '@/api/types'

/**
 * 個人資料庫連線：連線（或沿用自己的連線）→ 選資料表或寫查詢、預覽 → 命名與分享。
 * 傳入 target 時是修改既有資料集的連線或查詢（名稱與分享在「設定與分享」改）。
 * 報表執行時用擁有者的帳號即時查詢，不存資料副本。
 */
const props = defineProps<{ target?: UploadedDataset }>()
const emit = defineEmits<{ close: []; done: [dataset: UploadedDataset] }>()

const editing = computed(() => !!props.target)
const step = ref<'connect' | 'data'>('connect')
const choices = ref<PersonalDbConnectionChoice[]>([])
const from = ref('') // 沿用的連線（自己另一個資料集的 id）；'' = 新連線

const t = props.target?.database
const conn = reactive<PersonalDbInput>({
  engine: t?.engine ?? 'sqlServer', host: t?.host ?? '', port: t?.port ?? null, database: t?.database ?? '',
  user: t?.user ?? '', password: '', options: t?.options ?? '',
})
const hasSavedPassword = ref(!!t?.hasPassword)
const showAdvanced = ref(!!t?.options)
const isOracle = computed(() => conn.engine === 'oracle')

const kind = ref<'table' | 'sql'>(t?.sql ? 'sql' : 'table')
const table = ref(t?.table ?? '')
const sql = ref(t?.sql ?? '')
const objects = ref<DatabaseObject[]>([])
const search = ref('')
const preview = ref<DatabasePreview>()

const name = ref('')
const tableName = ref('')
const description = ref('')
const visibility = ref<UploadVisibility>('private')
const sharedWith = ref<string[]>([])

const busy = ref<'' | 'connect' | 'preview' | 'save'>('')
const error = ref<string>()

onMounted(async () => {
  if (editing.value) return
  try { choices.value = await api.dbConnections() } catch { /* 沒有可以沿用的連線也能新增 */ }
})

// 選了沿用的連線：帶入設定（密碼由伺服器沿用，不會傳到畫面）
watch(from, id => {
  const c = choices.value.find(x => x.datasetId === id)
  if (!c) { hasSavedPassword.value = false; return }
  Object.assign(conn, { engine: c.engine, host: c.host, port: c.port ?? null, database: c.database ?? '', user: c.user, options: c.options ?? '', password: '' })
  showAdvanced.value = !!c.options
  hasSavedPassword.value = true
})

const input = (): PersonalDbInput => ({
  ...conn,
  port: conn.port || null,
  password: conn.password || null,
  table: kind.value === 'table' ? table.value.trim() || null : null,
  sql: kind.value === 'sql' ? sql.value.trim() || null : null,
  from: editing.value ? null : from.value || null,
})

const canConnect = computed(() => !!conn.host.trim() && !!conn.user.trim() && (!!conn.password || hasSavedPassword.value) && (!isOracle.value || !!conn.database?.trim()))
const canPreview = computed(() => (kind.value === 'table' ? !!table.value.trim() : !!sql.value.trim()))
const tableNameError = computed(() => tableName.value && !/^[a-z_][a-z0-9_]*$/.test(tableName.value) ? tr('只能用小寫英文、數字、底線，開頭不能是數字') : '')

const full = (o: DatabaseObject) => (o.schema ? `${o.schema}.${o.name}` : o.name)
const filtered = computed(() => {
  const q = search.value.trim().toLowerCase()
  return objects.value.filter(o => !q || full(o).toLowerCase().includes(q)).slice(0, 300)
})

async function connect() {
  busy.value = 'connect'
  error.value = undefined
  try {
    objects.value = await api.dbDatasetObjects({ ...input(), table: null, sql: null }, props.target?.id)
    step.value = 'data'
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = ''
  }
}

async function runPreview() {
  busy.value = 'preview'
  error.value = undefined
  try {
    preview.value = await api.dbDatasetPreview(input(), props.target?.id)
    if (!name.value) name.value = kind.value === 'table' ? table.value.split('.').pop() ?? '' : ''
  } catch (e) {
    preview.value = undefined
    error.value = errorMessage(e)
  } finally {
    busy.value = ''
  }
}

function pickTable(o: DatabaseObject) {
  table.value = full(o)
  preview.value = undefined
}
watch([kind, sql], () => { preview.value = undefined })

async function save() {
  busy.value = 'save'
  error.value = undefined
  try {
    const ds = editing.value
      ? await api.dbDatasetUpdate(props.target!.id, input())
      : await api.dbDatasetCreate({
          connection: input(), name: name.value.trim(), tableName: tableName.value.trim() || undefined,
          description: description.value.trim() || undefined, visibility: visibility.value, sharedWith: sharedWith.value,
        })
    emit('done', ds)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = ''
  }
}
</script>

<template>
  <Modal :title="editing ? tr('修改資料庫連線：{0}', target!.name) : tr('連線資料庫')" width="980px" @close="emit('close')">
    <ol class="steps">
      <li :class="{ on: step === 'connect', done: step === 'data' }"><button type="button" :disabled="!!busy" @click="step = 'connect'">{{ tr('連線') }}</button></li>
      <li :class="{ on: step === 'data' }">{{ tr('選擇資料') }}</li>
    </ol>

    <!-- 1. 連線 -->
    <div v-if="step === 'connect'" class="form">
      <label v-if="choices.length" class="field"><span>{{ tr('連線') }}</span>
        <select v-model="from">
          <option value="">{{ tr('新的連線') }}</option>
          <option v-for="c in choices" :key="c.datasetId" :value="c.datasetId">{{ tr('沿用「{0}」的連線（{1} · {2}）', c.datasetName, c.engine === 'oracle' ? 'Oracle' : 'SQL Server', c.host) }}</option>
        </select>
      </label>
      <div class="field"><span>{{ tr('資料庫') }}</span>
        <div class="seg">
          <button type="button" :class="{ on: conn.engine === 'sqlServer' }" @click="conn.engine = 'sqlServer'">SQL Server</button>
          <button type="button" :class="{ on: conn.engine === 'oracle' }" @click="conn.engine = 'oracle'">Oracle</button>
        </div>
      </div>
      <div class="grid-host">
        <label class="field"><span>{{ tr('主機名稱或 IP') }}</span><input v-model.trim="conn.host" :placeholder="isOracle ? 'oracle01.dept.local' : tr('sql01.dept.local（具名執行個體：sql01\\SQLEXPRESS）')" /></label>
        <label class="field"><span>{{ tr('連接埠') }}</span><input v-model.number="conn.port" type="number" min="1" max="65535" :placeholder="isOracle ? '1521' : '1433'" /></label>
      </div>
      <label class="field"><span>{{ isOracle ? tr('服務名稱（必填）') : tr('資料庫名稱') }}</span><input v-model.trim="conn.database" :placeholder="isOracle ? 'ORCLPDB1' : tr('SalesDW（留空用帳號的預設資料庫）')" /></label>
      <div class="grid2">
        <label class="field"><span>{{ tr('帳號') }}</span><input v-model.trim="conn.user" autocomplete="off" placeholder="report_readonly" /></label>
        <label class="field"><span>{{ tr('密碼') }}</span><input v-model="conn.password!" type="password" autocomplete="new-password" :placeholder="hasSavedPassword ? tr('已設定（留空沿用；換了主機或帳號要重新輸入）') : ''" /></label>
      </div>
      <button type="button" class="link" @click="showAdvanced = !showAdvanced"><Icon :name="showAdvanced ? 'chevronDown' : 'chevronRight'" :size="12" /> {{ tr('其他連線參數') }}</button>
      <label v-if="showAdvanced" class="field"><span>{{ tr('其他連線參數（選填）') }}</span>
        <input v-model.trim="conn.options!" :placeholder="isOracle ? 'Connection Timeout=30' : 'Encrypt=True;TrustServerCertificate=True'" />
        <span class="muted small">{{ isOracle ? tr('可以使用：Connection Timeout') : tr('可以使用：Encrypt、TrustServerCertificate、ApplicationIntent、MultiSubnetFailover、Connect Timeout、HostNameInCertificate') }}</span>
      </label>
      <p class="note"><Icon name="key" :size="12" /> {{ tr('請使用') }}<b>{{ tr('唯讀帳號') }}</b>{{ tr('。密碼加密後才存檔，不會顯示在畫面上，也不會給被分享的人；只會執行讀取資料的 SELECT。連線是從 FusionBI 伺服器發出的，你電腦上的 localhost 連不到。') }}</p>
    </div>

    <!-- 2. 選擇資料 -->
    <div v-else class="data">
      <div class="pick">
        <div class="seg">
          <button type="button" :class="{ on: kind === 'table' }" @click="kind = 'table'">{{ tr('資料表 / 檢視表') }}</button>
          <button type="button" :class="{ on: kind === 'sql' }" @click="kind = 'sql'">{{ tr('自訂查詢') }}</button>
        </div>
        <template v-if="kind === 'table'">
          <input v-model="search" class="search" :placeholder="tr('搜尋 {0} 個資料表 / 檢視表', objects.length)" />
          <div class="objects">
            <button v-for="o in filtered" :key="full(o)" type="button" class="obj" :class="{ on: table === full(o) }" @click="pickTable(o)">
              <span class="nm">{{ full(o) }}</span><span class="tag">{{ o.type === 'VIEW' ? tr('檢視表') : tr('資料表') }}</span>
            </button>
            <p v-if="!filtered.length" class="muted small">{{ objects.length ? tr('找不到符合的資料表。') : tr('這個帳號看不到任何資料表，可以改用自訂查詢。') }}</p>
          </div>
          <p class="muted small">{{ tr('整張表會在每次開報表時取回。資料量大的表，建議改用自訂查詢先篩選或彙總。') }}</p>
        </template>
        <template v-else>
          <textarea v-model="sql" class="code" rows="10" spellcheck="false" :placeholder="'SELECT region, SUM(amount) AS amount\nFROM dbo.Orders\nWHERE order_date >= \'2026-01-01\'\nGROUP BY region'" />
          <p class="muted small">{{ tr('只能用 SELECT 或 WITH 開頭的單一查詢，不支援參數。') }}</p>
        </template>
        <button type="button" class="btn" :disabled="!canPreview || !!busy" @click="runPreview"><span v-if="busy === 'preview'" class="spinner sm" /><Icon v-else name="eye" :size="12" /> {{ tr('預覽') }}</button>
      </div>

      <div class="right">
        <div v-if="preview" class="pv-wrap">
          <div class="pv-meta">{{ tr('{0} 列{1} · {2} ms', preview.rows.length, preview.truncated ? tr('（只顯示前 100 列）') : '', preview.elapsedMs) }}</div>
          <div class="pv"><table>
            <thead><tr><th v-for="c in preview.columns" :key="c.name">{{ c.name }}<small>{{ c.type }}</small></th></tr></thead>
            <tbody><tr v-for="(r, i) in preview.rows.slice(0, 100)" :key="i"><td v-for="c in preview.columns" :key="c.name">{{ r[c.name] }}</td></tr></tbody>
          </table></div>
        </div>
        <div v-else class="pv-empty muted small">{{ kind === 'table' ? tr('選一個資料表，按「預覽」確認資料。') : tr('寫好查詢後按「預覽」確認資料。') }}</div>

        <div v-if="!editing" class="form">
          <div class="grid2">
            <label class="field"><span>{{ tr('資料集名稱') }}</span><input v-model="name" :placeholder="tr('例如：本單位訂單')" /></label>
            <label class="field"><span>{{ tr('報表中的資料表名稱（選填）') }}</span><input v-model.trim="tableName" placeholder="dept_orders" />
              <span v-if="tableNameError" class="err small">{{ tableNameError }}</span></label>
          </div>
          <label class="field"><span>{{ tr('說明（AI 也會參考）') }}</span><input v-model="description" /></label>
          <div class="field"><span>{{ tr('誰可以使用') }}</span><SharingEditor v-model:visibility="visibility" v-model:shared-with="sharedWith" /></div>
          <p v-if="visibility !== 'private'" class="warn-box"><Icon name="key" :size="12" /> {{ tr('被分享的人使用時，是用你的資料庫帳號查詢：他們會看到你的帳號查得到的資料，但看不到連線設定和密碼，也不能再分享給別人。') }}</p>
        </div>
      </div>
    </div>

    <div v-if="error" class="bad-box">{{ error }}</div>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button v-if="step === 'connect'" class="btn primary" :disabled="!canConnect || !!busy" @click="connect">
        <span v-if="busy === 'connect'" class="spinner sm" /> {{ tr('測試連線並繼續') }}
      </button>
      <button v-else class="btn primary" :disabled="!canPreview || !!busy || (!editing && (!name.trim() || !!tableNameError))" @click="save">
        <span v-if="busy === 'save'" class="spinner sm" /> {{ editing ? tr('儲存') : tr('建立資料集') }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.steps { display: flex; gap: 18px; list-style: none; padding: 0; margin: 0 0 14px; font-size: 13px; color: var(--fg-2); counter-reset: s; }
.steps li { display: flex; align-items: center; gap: 6px; counter-increment: s; }
.steps li::before { content: counter(s); width: 20px; height: 20px; border-radius: 50%; display: grid; place-items: center; font-size: 11px; background: #EDEBE9; color: var(--fg-2); }
.steps li.on { color: var(--fg-1); font-weight: 600; }
.steps li.on::before { background: #252423; color: #fff; }
.steps li.done::before { background: #107C10; color: #fff; }
.steps button { background: none; border: 0; padding: 0; font: inherit; color: inherit; cursor: pointer; }
.form { display: flex; flex-direction: column; gap: 4px; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
.grid-host { display: grid; grid-template-columns: 1fr 140px; gap: 10px; }
.seg { display: inline-flex; border: 1px solid var(--line); border-radius: 4px; overflow: hidden; align-self: flex-start; }
.seg button { background: #fff; border: 0; border-right: 1px solid var(--line); padding: 5px 12px; font-size: 12.5px; cursor: pointer; }
.seg button:last-child { border-right: 0; }
.seg button.on { background: #252423; color: #fff; font-weight: 600; }
.link { background: none; border: 0; padding: 2px 0; color: var(--fg-2); font-size: 12.5px; display: inline-flex; align-items: center; gap: 4px; cursor: pointer; align-self: flex-start; margin-bottom: 6px; }
.note { font-size: 12px; color: var(--fg-2); margin: 6px 0 0; line-height: 1.6; }
.data { display: grid; grid-template-columns: 340px 1fr; gap: 16px; align-items: start; }
.pick { display: flex; flex-direction: column; gap: 8px; }
.pick > .btn { align-self: flex-start; }
.search { width: 100%; }
.objects { height: 300px; overflow: auto; border: 1px solid var(--line); border-radius: 6px; padding: 4px; }
.obj { display: flex; width: 100%; align-items: center; gap: 8px; font-size: 12.5px; padding: 5px 6px; border: 0; background: none; border-radius: 4px; cursor: pointer; text-align: left; }
.obj:hover { background: #F3F2F1; }
.obj.on { background: #EBF3FC; color: #0F6CBD; font-weight: 600; }
.obj .nm { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-family: var(--mono, monospace); }
.tag { font-size: 11px; color: #475467; background: #F2F4F7; border-radius: 6px; padding: 0 6px; flex: none; }
.code { font-family: var(--mono, ui-monospace, monospace); font-size: 12.5px; width: 100%; }
.right { display: flex; flex-direction: column; gap: 14px; min-width: 0; }
.pv-meta { font-size: 12.5px; color: var(--fg-2); margin-bottom: 4px; }
.pv { max-height: 260px; overflow: auto; border: 1px solid var(--line); border-radius: 6px; }
.pv table { border-collapse: collapse; font-size: 12px; width: 100%; }
.pv th { position: sticky; top: 0; background: #F9FAFB; text-align: left; padding: 4px 8px; border-bottom: 1px solid var(--line); white-space: nowrap; }
.pv th small { display: block; font-weight: 400; color: #98A2B3; font-size: 11px; }
.pv td { padding: 3px 8px; border-bottom: 1px solid #F2F4F7; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
.pv-empty { height: 120px; display: grid; place-items: center; border: 1px dashed var(--line); border-radius: 6px; }
.warn-box { background: #FFF8E6; color: #7A4B00; border-radius: 6px; padding: 8px 10px; font-size: 12.5px; line-height: 1.6; margin: 4px 0 0; }
.bad-box { background: #FEF3F2; color: #B42318; border-radius: 6px; padding: 8px 10px; font-size: 12.5px; white-space: pre-wrap; margin-top: 12px; }
.err { color: var(--danger); }
@media (max-width: 800px) {
  .data { grid-template-columns: 1fr; }
  .grid2, .grid-host { grid-template-columns: 1fr; }
  .objects { height: 220px; }
}
</style>
