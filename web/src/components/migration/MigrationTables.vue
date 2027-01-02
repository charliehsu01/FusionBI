<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref } from 'vue'
import { api, errorMessage } from '@/api/client'
import type { CatalogDataset } from '@/api/types'
import type { MigrationRecord, MigrationUpdate, TabTable, TableMapping } from '@/api/migration'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { tabOf, dataTabs } from '@/utils/dataTabs'
import { connectionLabel } from './labels'

const props = defineProps<{ record: MigrationRecord }>()
const emit = defineEmits<{ save: [body: MigrationUpdate]; 'update:record': [r: MigrationRecord] }>()
const app = useAppStore()

const keyOf = (source?: string | null, tool?: string | null) => source && tool ? `${source}|${tool}` : ''

/** 可以對應的資料集：依「加入資料集」的頁籤分組（公司資料來源排最前面） */
const groups = computed(() => {
  const order = dataTabs()
  const out: { label: string; items: { key: string; d: CatalogDataset; source: string }[] }[] = []
  for (const tab of order) {
    const items = (app.catalog?.sources ?? []).flatMap(s => s.datasets.filter(d => tabOf(s.sourceId, d) === tab.id)
      .map(d => ({ key: keyOf(s.sourceId, d.fetchTool), d, source: s.sourceName })))
    if (items.length) out.push({ label: tab.label, items })
  }
  return out
})
const byKey = computed(() => new Map(groups.value.flatMap(g => g.items).map(i => [i.key, i])))

const mappingOf = (ds: string, t: string) => props.record.tables.find(x => x.datasource === ds && x.table === t)
const open = ref<Record<string, boolean>>({})
const sqlOpen = ref<Record<string, boolean>>({})

function matched(t: TabTable, m?: TableMapping) {
  if (!m?.source) return { ok: 0, all: t.columns.length }
  return { ok: t.columns.filter(c => m.columns[c.remote]).length, all: t.columns.length }
}

/** 選了資料集：欄位依名稱自動對應（大小寫不分） */
function pick(ds: string, t: TabTable, key: string) {
  const m = mappingOf(ds, t.id)
  if (!m) return
  const hit = byKey.value.get(key)
  const next: TableMapping = hit
    ? {
        ...m, source: hit.d.source, tool: hit.d.fetchTool, args: hit.d.defaultArgs, dataPath: null, datasetLabel: hit.d.name, suggested: false,
        columns: Object.fromEntries(t.columns.map(c => [c.remote, (hit.d.fields.find(f => f.name === c.remote) ?? hit.d.fields.find(f => f.name.toLowerCase() === c.remote.toLowerCase()))?.name ?? ''])),
      }
    : { ...m, source: null, tool: null, args: null, datasetLabel: null, suggested: false, columns: {} }
  emit('save', { tables: [next] })
  if (next.source && Object.values(next.columns).some(v => !v)) open.value[`${ds}|${t.id}`] = true
}

function setColumn(ds: string, t: TabTable, remote: string, value: string) {
  const m = mappingOf(ds, t.id)
  if (!m) return
  emit('save', { tables: [{ ...m, columns: { ...m.columns, [remote]: value } }] })
}

const fieldsOf = (m?: TableMapping) => byKey.value.get(keyOf(m?.source, m?.tool))?.d.fields ?? []

const suggesting = ref(false)
async function suggest() {
  suggesting.value = true
  try {
    await app.loadCatalog(true)
    emit('update:record', await api.suggestMigration(props.record.id))
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    suggesting.value = false
  }
}

const copySql = (sql: string) => navigator.clipboard?.writeText(sql).then(() => app.notify('success', tr('已複製 SQL')))
</script>

<template>
  <div class="head">
    <div>
      <h3>{{ tr('對應資料表') }}</h3>
      <p class="muted">{{ tr('為工作簿的每張資料表選一個 FusionBI 的資料集（通常是資料庫連線開放的資料表）。欄位名稱一樣的會自動對應，名稱不同的可以手動選。') }}</p>
    </div>
    <button class="btn" :disabled="suggesting" @click="suggest"><span v-if="suggesting" class="spinner sm" /><Icon v-else name="refresh" /> {{ tr('重新自動對應') }}</button>
  </div>
  <div v-if="app.catalogLoading && !app.catalog" class="muted"><span class="spinner sm" /> {{ tr('讀取資料目錄…') }}</div>

  <div v-for="ds in record.manifest.datasources" :key="ds.name" class="ds">
    <div class="ds-head">
      <b>{{ ds.caption }}</b>
      <span class="muted small">{{ connectionLabel(ds.connectionClass) }}<template v-if="ds.server"> · {{ ds.server }}</template><template v-if="ds.database"> / {{ ds.database }}</template></span>
    </div>
    <div v-for="t in ds.tables" :key="t.id" class="tbl">
      <div class="line">
        <div class="src">
          <Icon :name="t.customSql ? 'sql' : 'table'" />
          <div>
            <b>{{ t.customSql ? tr('自訂 SQL') : (t.table ?? t.id) }}</b>
            <div class="muted small">{{ tr('{0} 個欄位', t.columns.length) }}<template v-if="t.customSql"> · <a href="#" @click.prevent="sqlOpen[ds.name + t.id] = !sqlOpen[ds.name + t.id]">{{ sqlOpen[ds.name + t.id] ? tr('收起 SQL') : tr('查看 SQL') }}</a></template></div>
          </div>
        </div>
        <Icon name="right" class="arrow" />
        <div class="dst">
          <select :value="keyOf(mappingOf(ds.name, t.id)?.source, mappingOf(ds.name, t.id)?.tool)" @change="pick(ds.name, t, ($event.target as HTMLSelectElement).value)">
            <option value="">{{ tr('（不對應）') }}</option>
            <option v-if="mappingOf(ds.name, t.id)?.source && !byKey.has(keyOf(mappingOf(ds.name, t.id)?.source, mappingOf(ds.name, t.id)?.tool))"
              :value="keyOf(mappingOf(ds.name, t.id)?.source, mappingOf(ds.name, t.id)?.tool)">{{ mappingOf(ds.name, t.id)?.datasetLabel ?? mappingOf(ds.name, t.id)?.tool }}</option>
            <optgroup v-for="g in groups" :key="g.label" :label="g.label">
              <option v-for="i in g.items" :key="i.key" :value="i.key">{{ i.d.name }}（{{ i.source }}）</option>
            </optgroup>
          </select>
          <div class="muted small status-line">
            <template v-if="mappingOf(ds.name, t.id)?.source">
              <span :class="matched(t, mappingOf(ds.name, t.id)).ok === matched(t, mappingOf(ds.name, t.id)).all ? 'ok' : 'warn'">
                {{ tr('欄位 {0} / {1} 對應', matched(t, mappingOf(ds.name, t.id)).ok, matched(t, mappingOf(ds.name, t.id)).all) }}
              </span>
              <span v-if="mappingOf(ds.name, t.id)?.suggested"> · {{ tr('自動對應') }}</span>
              · <a href="#" @click.prevent="open[ds.name + '|' + t.id] = !open[ds.name + '|' + t.id]">{{ open[ds.name + '|' + t.id] ? tr('收起欄位') : tr('檢查欄位') }}</a>
            </template>
            <template v-else>
              <span class="warn">{{ tr('還沒有對應：用到這張表的工作表不會轉過來') }}</span>
              <div>{{ tr('清單裡找不到？先到資料來源開放這張表，再回來按「重新自動對應」。') }}
                <RouterLink :to="{ name: 'settings', query: { tab: 'sources' } }" target="_blank">{{ tr('開放資料表') }}</RouterLink></div>
            </template>
          </div>
        </div>
      </div>
      <div v-if="t.customSql && sqlOpen[ds.name + t.id]" class="sql">
        <p class="muted small">{{ tr('自訂 SQL 要在資料庫連線設定裡加成「自訂查詢」，再回來選它。SQL 是原本資料庫的語法，不會在 FusionBI 執行。') }}
          <a href="#" @click.prevent="copySql(t.customSql!)">{{ tr('複製 SQL') }}</a></p>
        <pre class="code">{{ t.customSql }}</pre>
      </div>
      <div v-if="open[ds.name + '|' + t.id] && mappingOf(ds.name, t.id)?.source" class="cols">
        <div v-for="c in t.columns" :key="c.remote" class="col" :class="{ miss: !mappingOf(ds.name, t.id)!.columns[c.remote] }">
          <code>{{ c.remote }}</code>
          <span class="muted small">{{ c.dataType }}</span>
          <Icon name="right" class="arrow" />
          <select :value="mappingOf(ds.name, t.id)!.columns[c.remote] ?? ''" @change="setColumn(ds.name, t, c.remote, ($event.target as HTMLSelectElement).value)">
            <option value="">{{ tr('（找不到）') }}</option>
            <option v-for="f in fieldsOf(mappingOf(ds.name, t.id))" :key="f.name" :value="f.name">{{ f.name }}</option>
          </select>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.head { display: flex; justify-content: space-between; gap: 16px; align-items: flex-start; }
.head h3 { margin: 0 0 6px; }
.head p { margin: 0 0 12px; line-height: 1.6; max-width: 760px; }
.ds { margin-top: 14px; }
.ds-head { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; margin-bottom: 6px; }
.tbl { border: 1px solid var(--line); border-radius: 6px; padding: 10px 12px; margin-bottom: 8px; }
.line { display: grid; grid-template-columns: minmax(180px, 1fr) 20px minmax(240px, 1.4fr); gap: 10px; align-items: center; }
.src { display: flex; gap: 8px; align-items: flex-start; min-width: 0; }
.src b { word-break: break-all; }
.arrow { color: var(--fg-3); }
.dst { display: flex; flex-direction: column; gap: 4px; min-width: 0; }
.dst select { width: 100%; }
.status-line { line-height: 1.5; }
.ok { color: #107C10; }
.warn { color: #835B00; }
.sql { margin-top: 10px; }
.sql p { margin: 0 0 6px; line-height: 1.5; }
.sql pre { margin: 0; background: #FAF9F8; border: 1px solid var(--line); border-radius: 4px; padding: 8px 10px; white-space: pre-wrap; max-height: 240px; overflow: auto; }
.cols { margin-top: 10px; display: grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr)); gap: 6px 16px; }
.col { display: grid; grid-template-columns: minmax(0, 1fr) auto 16px minmax(0, 1fr); gap: 6px; align-items: center; padding: 3px 6px; border-radius: 4px; }
.col.miss { background: #FFF4CE; }
.col code { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
@media (max-width: 700px) {
  .head { flex-direction: column; }
  .line { grid-template-columns: 1fr; }
  .line > .arrow { display: none; }
}
</style>
