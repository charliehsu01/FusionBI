<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, reactive, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { api, errorMessage } from '@/api/client'
import type { DataSourceConnection, DatabaseObject, DatabasePreview, DatabaseQuery, DatabaseSourceSettings } from '@/api/types'

/**
 * 資料庫直接連線（SQL Server / Oracle）的設定：連線、開放的資料表 / 檢視表、自訂查詢。
 * 直接修改 source.database；列出資料表與預覽用畫面上還沒存檔的設定（密碼沿用已存的）。
 */
const props = defineProps<{ source: DataSourceConnection; current: () => DataSourceConnection }>()

const db = computed(() => props.source.database as DatabaseSourceSettings)
const isOracle = computed(() => db.value.engine === 'oracle')
const paramPrefix = computed(() => (isOracle.value ? ':' : '@'))

// ── 資料表 / 檢視表 ──
const objects = ref<DatabaseObject[]>()
const loadingObjects = ref(false)
const objectsError = ref<string>()
const search = ref('')
const manualTable = ref('')
const fullName = (o: DatabaseObject) => (o.schema ? `${o.schema}.${o.name}` : o.name)
const selected = computed(() => new Set(db.value.tables.map(t => t.name.toLowerCase())))
const filtered = computed(() => {
  const q = search.value.trim().toLowerCase()
  const list = objects.value ?? []
  return (q ? list.filter(o => fullName(o).toLowerCase().includes(q)) : list).slice(0, 300)
})

async function loadObjects() {
  loadingObjects.value = true
  objectsError.value = undefined
  try {
    objects.value = await api.dbObjects(props.current())
  } catch (e) {
    objectsError.value = errorMessage(e)
  } finally {
    loadingObjects.value = false
  }
}

function toggleTable(name: string, on: boolean) {
  const i = db.value.tables.findIndex(t => t.name.toLowerCase() === name.toLowerCase())
  if (on && i < 0) db.value.tables.push({ name })
  if (!on && i >= 0) db.value.tables.splice(i, 1)
}

function addManual() {
  const n = manualTable.value.trim()
  if (n) toggleTable(n, true)
  manualTable.value = ''
}

// ── 自訂查詢 ──
function addQuery() {
  let n = db.value.queries.length + 1
  while (db.value.queries.some(q => q.name === `query_${n}`)) n++
  db.value.queries.push({
    name: `query_${n}`, label: '', description: '', parameters: [],
    sql: isOracle.value ? tr('SELECT *\nFROM 結構描述.資料表\nWHERE 日期欄位 >= :start_date') : tr('SELECT *\nFROM dbo.資料表\nWHERE 日期欄位 >= @start_date'),
  })
  detectParams(db.value.queries[db.value.queries.length - 1]!)
}

/** 去掉字串與註解後，找出 SQL 裡的參數（SQL Server @名稱、Oracle :名稱） */
function paramsIn(sql: string): string[] {
  const code = sql.replace(/--[^\n]*/g, ' ').replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/'(?:[^']|'')*'/g, "''")
  const re = isOracle.value ? /(?<![:\w]):([A-Za-z_]\w*)/g : /(?<![@\w])@(?!@)([A-Za-z_]\w*)/g
  return [...new Set([...code.matchAll(re)].map(m => m[1]!))]
}

/** 從 SQL 補上還沒設定的參數（日期、數字用名稱猜型別） */
function detectParams(q: DatabaseQuery) {
  for (const name of paramsIn(q.sql)) {
    if (q.parameters.some(p => p.name.toLowerCase() === name.toLowerCase())) continue
    const type = /date|day|from|to$|start|end|日期/i.test(name) ? 'date' : /amt|amount|qty|min|max|num|count|limit/i.test(name) ? 'number' : 'string'
    q.parameters.push({ name, type, required: false, default: '' })
  }
}

const unusedParams = (q: DatabaseQuery) => {
  const used = new Set(paramsIn(q.sql).map(x => x.toLowerCase()))
  return q.parameters.filter(p => p.name && !used.has(p.name.toLowerCase())).map(p => p.name)
}
const missingParams = (q: DatabaseQuery) => paramsIn(q.sql).filter(n => !q.parameters.some(p => p.name.toLowerCase() === n.toLowerCase()))

// ── 預覽（資料表或查詢共用） ──
interface PreviewState { loading: boolean; result?: DatabasePreview; error?: string; args: Record<string, string> }
const previews = reactive<Record<string, PreviewState>>({})
function state(key: string): PreviewState {
  return (previews[key] ??= { loading: false, args: {} })
}

async function preview(key: string, target: { table?: string; query?: DatabaseQuery }) {
  const st = state(key)
  st.loading = true
  st.error = undefined
  st.result = undefined
  try {
    const args: Record<string, string> = {}
    for (const p of target.query?.parameters ?? []) {
      const v = st.args[p.name] ?? p.default ?? ''
      if (v) args[p.name] = v
    }
    st.result = await api.dbPreview(props.current(), target, args)
  } catch (e) {
    st.error = errorMessage(e)
  } finally {
    st.loading = false
  }
}

function closePreview(key: string) {
  delete previews[key]
}
</script>

<template>
  <div class="db-form">
    <!-- 連線 -->
    <section>
      <h4>{{ tr('連線') }}</h4>
      <div class="field">
        <span>{{ tr('資料庫') }}</span>
        <div class="seg">
          <button type="button" :class="{ on: db.engine === 'sqlServer' }" @click="db.engine = 'sqlServer'">SQL Server</button>
          <button type="button" :class="{ on: db.engine === 'oracle' }" @click="db.engine = 'oracle'">Oracle</button>
        </div>
      </div>
      <div class="grid3">
        <label class="field host"><span>{{ tr('主機名稱或 IP') }}</span><input v-model.trim="db.host" :placeholder="isOracle ? 'oracle01.company.local' : tr('sql01.company.local（具名執行個體：sql01\\SQLEXPRESS）')" /></label>
        <label class="field"><span>{{ tr('連接埠') }}</span><input v-model.number="db.port" type="number" min="1" max="65535" :placeholder="isOracle ? '1521' : '1433'" /></label>
      </div>
      <div class="grid2">
        <label class="field"><span>{{ isOracle ? tr('服務名稱（必填）') : tr('資料庫名稱') }}</span><input v-model.trim="db.database" :placeholder="isOracle ? 'ORCLPDB1' : tr('SalesDW（留空用帳號的預設資料庫）')" /></label>
        <label class="field"><span>{{ tr('每次最多取回列數') }}</span><input v-model.number="db.maxRows" type="number" min="1" max="1000000" /></label>
      </div>
      <div class="grid2">
        <label class="field"><span>{{ tr('帳號{0}', isOracle ? '' : tr('（留空 = Windows 驗證）')) }}</span><input v-model.trim="db.user" autocomplete="off" placeholder="report_readonly" /></label>
        <label class="field"><span>{{ tr('密碼') }}</span><input v-model="db.password" type="password" autocomplete="new-password" :placeholder="tr('也可以寫 ${DB_PASSWORD}')" /></label>
      </div>
      <div class="grid2">
        <label class="field"><span>{{ tr('其他連線參數（選填）') }}</span><input v-model.trim="db.options" :placeholder="isOracle ? tr('例如：Pooling=true') : tr('例如：Encrypt=True;TrustServerCertificate=True')" /></label>
        <label class="field"><span>{{ tr('查詢逾時（秒）') }}</span><input v-model.number="source.timeoutSeconds" type="number" min="5" /></label>
      </div>
      <p class="note"><Icon name="key" :size="12" /> {{ tr('建議使用') }}<b>{{ tr('唯讀帳號') }}</b>{{ tr('。密碼加密後才存檔、畫面上只顯示遮罩；只會執行讀取資料的 SELECT。') }}
        <template v-if="!isOracle">{{ tr('SQL Server 的憑證若是自行簽發，請在其他連線參數加上') }} <code>TrustServerCertificate=True</code>。</template></p>
    </section>

    <!-- 資料表 / 檢視表 -->
    <section>
      <div class="sec-head">
        <h4>{{ tr('開放的資料表 / 檢視表') }} <span class="count">{{ db.tables.length }}</span></h4>
        <button type="button" class="btn sm" :disabled="loadingObjects || !db.host" @click="loadObjects">
          <span v-if="loadingObjects" class="spinner sm" /><Icon v-else name="refresh" :size="12" /> {{ tr('從資料庫讀取清單') }}
        </button>
      </div>
      <p class="muted small">{{ tr('勾選的資料表會整張取回（最多 {0} 列）。資料量大的表建議改用下面的自訂查詢先篩選或彙總。', db.maxRows?.toLocaleString()) }}</p>
      <div v-if="objectsError" class="bad-box">{{ objectsError }}</div>
      <template v-if="objects">
        <input v-model="search" class="search" :placeholder="tr('搜尋 {0} 個資料表 / 檢視表', objects.length)" />
        <div class="objects">
          <label v-for="o in filtered" :key="fullName(o)" class="obj">
            <input type="checkbox" :checked="selected.has(fullName(o).toLowerCase())" @change="toggleTable(fullName(o), ($event.target as HTMLInputElement).checked)" />
            <span class="nm">{{ fullName(o) }}</span><span class="tag">{{ o.type === 'VIEW' ? tr('檢視表') : tr('資料表') }}</span>
          </label>
          <p v-if="!filtered.length" class="muted small">{{ tr('找不到符合的資料表。') }}</p>
        </div>
      </template>
      <div class="manual">
        <input v-model="manualTable" :placeholder="tr('或直接輸入名稱，例如 dbo.Orders')" @keydown.enter.prevent="addManual" />
        <button type="button" class="btn sm" :disabled="!manualTable.trim()" @click="addManual"><Icon name="plus" :size="12" /> {{ tr('加入') }}</button>
      </div>
      <div v-for="t in db.tables" :key="t.name" class="item">
        <div class="item-head">
          <Icon name="database" :size="14" />
          <b>{{ t.name }}</b>
          <input v-model="t.description" class="desc" :placeholder="tr('說明（選填，AI 與使用者會看到）')" />
          <button type="button" class="btn sm" :disabled="state('t:' + t.name).loading" @click="preview('t:' + t.name, { table: t.name })">{{ tr('預覽') }}</button>
          <button type="button" class="btn-icon sm" :title="tr('移除')" @click="toggleTable(t.name, false)"><Icon name="close" :size="12" /></button>
        </div>
        <div v-if="previews['t:' + t.name]" class="preview-wrap">
          <div v-if="previews['t:' + t.name]!.loading" class="muted small"><span class="spinner sm" /> {{ tr('查詢中…') }}</div>
          <div v-else-if="previews['t:' + t.name]!.error" class="bad-box">{{ previews['t:' + t.name]!.error }}</div>
          <template v-else-if="previews['t:' + t.name]!.result">
            <div class="pv-meta">{{ tr('{0} 列{1} · {2} ms', previews['t:' + t.name]!.result!.rows.length, previews['t:' + t.name]!.result!.truncated ? tr('（只顯示前 50 列）') : '', previews['t:' + t.name]!.result!.elapsedMs) }}
              <button type="button" class="btn-icon sm" :title="tr('關閉預覽')" @click="closePreview('t:' + t.name)"><Icon name="close" :size="10" /></button></div>
            <div class="pv"><table><thead><tr><th v-for="c in previews['t:' + t.name]!.result!.columns" :key="c.name">{{ c.name }}<small>{{ c.type }}</small></th></tr></thead>
              <tbody><tr v-for="(r, i) in previews['t:' + t.name]!.result!.rows" :key="i"><td v-for="c in previews['t:' + t.name]!.result!.columns" :key="c.name">{{ r[c.name] ?? '' }}</td></tr></tbody></table></div>
          </template>
        </div>
      </div>
    </section>

    <!-- 自訂查詢 -->
    <section>
      <div class="sec-head">
        <h4>{{ tr('自訂查詢') }} <span class="count">{{ db.queries.length }}</span></h4>
        <button type="button" class="btn sm" @click="addQuery"><Icon name="plus" :size="12" /> {{ tr('新增查詢') }}</button>
      </div>
      <p class="muted small">{{ tr('每個查詢就是一個資料集，只能用') }} <code>SELECT</code> {{ tr('或') }} <code>WITH</code> {{ tr('開頭。參數寫成') }} <code>{{ tr('{0}名稱', paramPrefix) }}</code>{{ tr('（例如') }} <code>{{ paramPrefix }}start_date</code>{{ tr('），報表可以把篩選條件傳進來，只取需要的資料。') }}</p>
      <div v-for="(q, qi) in db.queries" :key="qi" class="item query">
        <div class="grid3q">
          <label class="field"><span>{{ tr('顯示名稱') }}</span><input v-model="q.label" :placeholder="tr('例如：每月銷售')" /></label>
          <label class="field"><span>{{ tr('識別碼（小寫英數與 _）') }}</span><input v-model.trim="q.name" placeholder="monthly_sales" /></label>
          <button type="button" class="btn-icon sm rm" :title="tr('刪除這個查詢')" @click="db.queries.splice(qi, 1)"><Icon name="trash" :size="14" /></button>
        </div>
        <label class="field"><span>{{ tr('說明（選填）') }}</span><input v-model="q.description" :placeholder="tr('這個查詢回傳什麼，AI 會參考')" /></label>
        <label class="field"><span>SQL</span><textarea v-model="q.sql" class="code" rows="5" spellcheck="false" @blur="detectParams(q)" /></label>

        <div class="params">
          <div class="params-head">
            <span>{{ tr('參數') }}</span>
            <button type="button" class="btn sm" @click="detectParams(q)">{{ tr('從 SQL 找出參數') }}</button>
            <button type="button" class="btn sm" @click="q.parameters.push({ name: '', type: 'string', required: false, default: '' })"><Icon name="plus" :size="12" /> {{ tr('新增') }}</button>
          </div>
          <div v-for="(p, pi) in q.parameters" :key="pi" class="param">
            <input v-model.trim="p.name" :placeholder="tr('名稱')" />
            <select v-model="p.type"><option value="string">{{ tr('文字') }}</option><option value="number">{{ tr('數字') }}</option><option value="date">{{ tr('日期') }}</option></select>
            <input v-model="p.default" :placeholder="p.type === 'date' ? tr('預設值 yyyy-MM-dd') : tr('預設值（選填）')" />
            <label class="check sm"><input v-model="p.required" type="checkbox" /> {{ tr('必填') }}</label>
            <button type="button" class="btn-icon sm" @click="q.parameters.splice(pi, 1)"><Icon name="close" :size="12" /></button>
          </div>
          <p v-if="missingParams(q).length" class="warn small">{{ tr('SQL 用到但還沒設定：{0}', missingParams(q).join('、')) }}</p>
          <p v-if="unusedParams(q).length" class="warn small">{{ tr('沒有在 SQL 中使用：{0}', unusedParams(q).join('、')) }}</p>
        </div>

        <div class="pv-row">
          <template v-for="p in q.parameters.filter(x => x.name)" :key="p.name">
            <label class="pv-arg">{{ p.name }}<input v-model="state('q:' + qi).args[p.name]" :placeholder="p.default || (p.type === 'date' ? 'yyyy-MM-dd' : '')" /></label>
          </template>
          <button type="button" class="btn sm" :disabled="state('q:' + qi).loading || !q.sql.trim()" @click="preview('q:' + qi, { query: q })">
            <span v-if="state('q:' + qi).loading" class="spinner sm" /><Icon v-else name="play" :size="12" /> {{ tr('預覽結果') }}
          </button>
        </div>
        <div v-if="previews['q:' + qi]?.error" class="bad-box">{{ previews['q:' + qi]!.error }}</div>
        <template v-else-if="previews['q:' + qi]?.result">
          <div class="pv-meta">{{ tr('{0} 列{1} · {2} ms', previews['q:' + qi]!.result!.rows.length, previews['q:' + qi]!.result!.truncated ? tr('（只顯示前 50 列）') : '', previews['q:' + qi]!.result!.elapsedMs) }}
            <button type="button" class="btn-icon sm" :title="tr('關閉預覽')" @click="closePreview('q:' + qi)"><Icon name="close" :size="10" /></button></div>
          <div class="pv"><table><thead><tr><th v-for="c in previews['q:' + qi]!.result!.columns" :key="c.name">{{ c.name }}<small>{{ c.type }}</small></th></tr></thead>
            <tbody><tr v-for="(r, i) in previews['q:' + qi]!.result!.rows" :key="i"><td v-for="c in previews['q:' + qi]!.result!.columns" :key="c.name">{{ r[c.name] ?? '' }}</td></tr></tbody></table></div>
        </template>
      </div>
      <p v-if="!db.queries.length && !db.tables.length" class="warn small">{{ tr('至少開放一個資料表或一個查詢，報表才有資料可用。') }}</p>
    </section>
  </div>
</template>

<style scoped>
.db-form { display: flex; flex-direction: column; gap: 14px; }
section { border: 1px solid var(--line); border-radius: 10px; padding: 12px 14px; display: flex; flex-direction: column; gap: 8px; }
h4 { margin: 0; font-size: 14px; display: flex; align-items: center; gap: 6px; }
.count { font-size: 11px; font-weight: 600; background: #F2F4F7; color: #475467; border-radius: 10px; padding: 0 7px; }
.sec-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.field { margin: 0; }
.grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
.grid3 { display: grid; grid-template-columns: 1fr 140px; gap: 10px; }
.grid3q { display: grid; grid-template-columns: 1fr 1fr auto; gap: 10px; align-items: end; }
.rm { margin-bottom: 4px; }
.note { font-size: 12px; color: var(--fg-2); margin: 0; line-height: 1.5; }
.search { width: 100%; }
.objects { max-height: 220px; overflow: auto; border: 1px solid var(--line); border-radius: 8px; padding: 4px 8px; }
.obj { display: flex; align-items: center; gap: 8px; font-size: 12.5px; padding: 3px 0; cursor: pointer; }
.obj .nm { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-family: var(--mono, monospace); }
.tag { font-size: 10.5px; color: #475467; background: #F2F4F7; border-radius: 6px; padding: 0 6px; flex: none; }
.manual { display: flex; gap: 6px; }
.manual input { flex: 1; }
.item { border-top: 1px solid var(--line); padding-top: 8px; display: flex; flex-direction: column; gap: 6px; }
.item-head { display: flex; align-items: center; gap: 8px; }
.item-head b { font-family: var(--mono, monospace); font-size: 12.5px; white-space: nowrap; }
.item-head .desc { flex: 1; min-width: 0; }
.query { border: 1px solid var(--line); border-radius: 8px; padding: 10px; }
.code { font-family: var(--mono, ui-monospace, monospace); font-size: 12.5px; width: 100%; }
.params { display: flex; flex-direction: column; gap: 4px; }
.params-head { display: flex; align-items: center; gap: 6px; font-size: 12.5px; font-weight: 600; }
.params-head span { flex: 1; }
.param { display: grid; grid-template-columns: 1.1fr 90px 1.2fr auto 24px; gap: 6px; align-items: center; }
.pv-row { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 8px; }
.pv-arg { display: flex; flex-direction: column; font-size: 11px; color: var(--fg-2); gap: 2px; }
.pv-arg input { width: 130px; }
.pv-meta { font-size: 11.5px; color: var(--fg-2); display: flex; align-items: center; gap: 6px; }
.pv { max-height: 220px; overflow: auto; border: 1px solid var(--line); border-radius: 8px; }
.pv table { border-collapse: collapse; font-size: 12px; width: 100%; }
.pv th { position: sticky; top: 0; background: #F9FAFB; text-align: left; padding: 4px 8px; border-bottom: 1px solid var(--line); white-space: nowrap; }
.pv th small { display: block; font-weight: 400; color: #98A2B3; font-size: 10px; }
.pv td { padding: 3px 8px; border-bottom: 1px solid #F2F4F7; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
.bad-box { background: #FEF3F2; color: #B42318; border-radius: 8px; padding: 8px 10px; font-size: 12.5px; white-space: pre-wrap; }
.warn { color: #B54708; margin: 0; }
.check.sm { font-size: 12px; white-space: nowrap; }
@media (max-width: 760px) { .grid2, .grid3, .grid3q { grid-template-columns: 1fr; } .param { grid-template-columns: 1fr 1fr; } }
/* 窄螢幕：欄位改成一欄，參數列換行 */
@media (max-width: 700px) {
  .grid2, .grid3, .grid3q { grid-template-columns: 1fr; }
  .param { grid-template-columns: 1fr 1fr; }
  .manual { flex-wrap: wrap; }
}
</style>
