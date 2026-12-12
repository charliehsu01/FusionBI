<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import ErrorHint from '@/components/common/ErrorHint.vue'
import TableVisual from '@/components/visuals/TableVisual.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { kindIcon } from '@/utils/catalog'
import type { CatalogDataset, QueryResponse, WidgetSpec } from '@/api/types'

const app = useAppStore()
const current = ref<CatalogDataset>()
const argsText = ref('{}')
const sql = ref('SELECT * FROM data LIMIT 500')
const response = ref<QueryResponse>()
const error = ref<string>()
const loading = ref(false)
const search = ref('')

onMounted(() => { if (!app.catalog) void app.loadCatalog() })

const sources = computed(() => (app.catalog?.sources ?? []).map(s => ({
  ...s,
  datasets: s.datasets.filter(d => !search.value || (d.name + d.key).toLowerCase().includes(search.value.toLowerCase())),
})))

const tableWidget: WidgetSpec = { id: 'preview', type: 'table', title: '', sql: '', width: 12, height: 8 }

function select(d: CatalogDataset) {
  current.value = d
  argsText.value = JSON.stringify(d.defaultArgs ?? {}, null, 2)
  sql.value = 'SELECT * FROM data LIMIT 500'
  response.value = undefined
  void run()
}

async function run() {
  if (!current.value) return
  loading.value = true
  error.value = undefined
  try {
    const args = JSON.parse(argsText.value || '{}')
    response.value = await api.preview(current.value.source, current.value.fetchTool, args, sql.value)
    if (response.value.result.error) error.value = response.value.result.error
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="data-view">
    <aside class="tree">
      <div class="tree-head">
        <b>探索資料來源</b>
        <button class="btn-icon sm" title="重新整理" :disabled="app.catalogLoading" @click="app.loadCatalog(true)"><Icon name="refresh" :size="13" /></button>
      </div>
      <input v-model="search" placeholder="搜尋" class="search" />
      <div v-if="app.catalogLoading" class="muted small pad"><span class="spinner sm" /> 讀取中…</div>
      <div v-for="s in sources" :key="s.sourceId" class="group">
        <div class="src"><Icon :name="kindIcon[s.kind]" :size="14" /> {{ s.sourceName }}</div>
        <ErrorHint v-if="s.error" :error="s.error" compact />
        <div v-for="d in s.datasets" :key="d.key" class="item" :class="{ on: current === d }" :title="d.description" @click="select(d)">
          <Icon name="table" :size="13" /> {{ d.name }}
        </div>
      </div>
    </aside>

    <main v-if="current" class="main">
      <div class="title">
        <h1>{{ current.name }}</h1>
        <span class="muted small">{{ app.sourceName(current.source) }} · tool <code>{{ current.fetchTool }}</code></span>
      </div>
      <p v-if="current.description" class="muted small desc">{{ current.description }}</p>
      <div class="query">
        <label class="field">
          <span>tool 參數（JSON）</span>
          <textarea v-model="argsText" class="code" rows="5" spellcheck="false" />
        </label>
        <label class="field">
          <span>在取回的資料（資料表 <code>data</code>）上執行 SQL</span>
          <textarea v-model="sql" class="code" rows="5" spellcheck="false" @keydown.ctrl.enter="run" @keydown.meta.enter="run" />
        </label>
        <button class="btn primary" :disabled="loading" @click="run"><Icon name="play" :size="12" /> 執行</button>
      </div>
      <div v-if="current.fetchHint" class="hint small"><Icon name="info" :size="12" /> {{ current.fetchHint }}</div>
      <div v-if="error" class="error-box"><Icon name="warning" /> <pre>{{ error }}</pre></div>
      <div v-if="response" class="muted small">
        取回 {{ response.datasets[0]?.rowCount.toLocaleString() }} 列{{ response.datasets[0]?.fromCache ? '（快取）' : '' }}，
        耗時 {{ response.datasets[0]?.elapsedMs }} ms；顯示 {{ response.result.rows.length.toLocaleString() }} 列
      </div>
      <div class="grid-wrap">
        <span v-if="loading" class="spinner" />
        <TableVisual v-else-if="response && !response.result.error" :widget="tableWidget" :result="response.result" />
      </div>
    </main>
    <main v-else class="main empty">
      <Icon name="data" :size="48" />
      <p>從左側選擇一個資料集，即可預覽 MCP 資料來源回傳的資料。</p>
    </main>

    <aside v-if="current" class="fields">
      <b>欄位</b>
      <div v-for="f in current.fields" :key="f.name" class="f" :title="f.description">
        <span class="t">{{ f.role === 'measure' ? 'Σ' : f.type === 'date' ? '📅' : 'Aa' }}</span>
        <div><div>{{ f.name }}</div><div v-if="f.description" class="muted small">{{ f.description }}</div></div>
      </div>
      <div v-if="!current.fields.length" class="muted small">{{ current.error ?? '沒有欄位資訊' }}</div>
    </aside>
  </div>
</template>

<style scoped>
.data-view { flex: 1; display: flex; min-height: 0; background: #fff; }
.tree { width: 260px; border-right: 1px solid var(--line); overflow-y: auto; background: var(--pane-bg); flex-shrink: 0; }
.tree-head { display: flex; justify-content: space-between; align-items: center; padding: 12px 12px 6px; font-size: 13px; }
.search { margin: 0 12px 8px; width: calc(100% - 24px); box-sizing: border-box; }
.group { margin-bottom: 8px; }
.src { display: flex; align-items: center; gap: 6px; padding: 6px 12px; font-size: 12px; font-weight: 600; }
.item { display: flex; align-items: center; gap: 6px; padding: 5px 12px 5px 30px; font-size: 12px; cursor: pointer; }
.item:hover { background: #F3F2F1; }
.item.on { background: #EDEBE9; font-weight: 600; }
.pad { padding: 4px 12px; }
.main { flex: 1; display: flex; flex-direction: column; gap: 10px; padding: 16px 20px; min-width: 0; min-height: 0; }
.main.empty { align-items: center; justify-content: center; color: var(--fg-3); }
.title { display: flex; align-items: baseline; gap: 12px; }
.title h1 { margin: 0; font-size: 20px; font-weight: 600; }
.desc { margin: 0; }
.query { display: grid; grid-template-columns: 1fr 1fr auto; gap: 12px; align-items: end; }
.hint { background: #F3F9FF; border-left: 3px solid var(--accent); padding: 6px 10px; line-height: 1.6; }
.error-box { display: flex; gap: 8px; color: #A4262C; background: #FDE7E9; padding: 8px 12px; font-size: 12px; }
.error-box pre { margin: 0; white-space: pre-wrap; font-family: inherit; }
.grid-wrap { flex: 1; min-height: 0; display: flex; border: 1px solid var(--line); }
.fields { width: 220px; border-left: 1px solid var(--line); padding: 12px; overflow-y: auto; font-size: 12px; background: var(--pane-bg); flex-shrink: 0; }
.f { display: flex; gap: 8px; padding: 5px 0; border-bottom: 1px solid #F3F2F1; }
.t { width: 18px; color: var(--fg-3); font-size: 11px; flex-shrink: 0; }
.error { color: var(--danger); }
</style>
