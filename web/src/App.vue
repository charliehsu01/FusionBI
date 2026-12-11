<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'

const app = useAppStore()
const report = useReportStore()
const route = useRoute()
const router = useRouter()

onMounted(() => {
  void app.loadStatus()
  void app.loadReports()
})

const inReport = computed(() => route.name === 'report' && !!report.spec)

const nav = [
  { name: 'home', icon: 'home', label: '首頁' },
  { name: 'report', icon: 'report', label: '報表' },
  { name: 'data', icon: 'data', label: '資料' },
  { name: 'model', icon: 'model', label: '模型' },
]

function go(name: string) {
  if (name === 'report') {
    const id = report.spec && !report.isNew ? report.spec.id : app.reports[0]?.id
    void router.push(id ? { name: 'report', params: { id } } : { name: 'report', params: { id: 'new' } })
  } else {
    void router.push({ name })
  }
}
</script>

<template>
  <router-view v-if="route.meta.bare" />
  <div v-else class="shell">
    <header class="titlebar">
      <div class="brand" @click="router.push('/')">
        <svg width="18" height="18" viewBox="0 0 16 16"><rect x="1" y="8" width="3.5" height="7" rx=".6" fill="#F2C811" /><rect x="6.2" y="4" width="3.5" height="11" rx=".6" fill="#F2C811" opacity=".85" /><rect x="11.4" y="1" width="3.5" height="14" rx=".6" fill="#F2C811" opacity=".7" /></svg>
        <span>FusionBI</span>
      </div>
      <div class="doc">
        <template v-if="inReport">
          <input v-model="report.spec!.title" class="title-input" :disabled="report.mode === 'read'" title="報表名稱" />
          <span v-if="report.dirty" class="dirty">{{ report.isNew ? '草稿 · 尚未儲存' : '已修改' }}</span>
        </template>
        <span v-else class="crumb">{{ route.meta.title }}</span>
      </div>
      <div class="status">
        <span class="chip" :class="app.status?.llm.configured ? 'ok' : 'warn'" :title="app.status?.llm.model ?? '尚未設定 AI 模型'" @click="router.push({ name: 'settings', query: { tab: 'ai' } })">
          <Icon name="sparkle" :size="12" /> {{ app.status?.llm.configured ? app.status.llm.model : '未設定 AI' }}
        </span>
        <span class="chip" @click="router.push({ name: 'settings', query: { tab: 'sources' } })">
          <Icon name="plug" :size="12" /> {{ app.status?.sources.filter(s => s.enabled).length ?? 0 }} 個資料來源
        </span>
      </div>
    </header>

    <div class="body">
      <nav class="rail">
        <button v-for="n in nav" :key="n.name" :class="{ on: route.name === n.name }" :title="n.label" @click="go(n.name)">
          <Icon :name="n.icon" :size="20" /><span>{{ n.label }}</span>
        </button>
        <div class="grow" />
        <button :class="{ on: route.name === 'settings' }" title="設定" @click="go('settings')">
          <Icon name="settings" :size="20" /><span>設定</span>
        </button>
      </nav>
      <router-view />
    </div>

  </div>
  <div class="toasts">
    <div v-for="t in app.toasts" :key="t.id" class="toast" :class="t.kind">{{ t.text }}</div>
  </div>
</template>

<style scoped>
.shell { height: 100vh; display: flex; flex-direction: column; }
.titlebar { height: 40px; background: #252423; color: #fff; display: flex; align-items: center; gap: 16px; padding: 0 12px; flex-shrink: 0; }
.brand { display: flex; align-items: center; gap: 8px; font-weight: 600; font-size: 15px; cursor: pointer; width: 160px; }
.doc { flex: 1; display: flex; align-items: center; justify-content: center; gap: 10px; min-width: 0; }
.title-input { background: transparent; border: 1px solid transparent; color: #fff; font-size: 13px; text-align: center; width: min(420px, 100%); padding: 3px 8px; }
.title-input:hover:not(:disabled), .title-input:focus { border-color: #605E5C; background: #3B3A39; outline: none; }
.dirty { font-size: 11px; color: #F2C811; white-space: nowrap; }
.crumb { font-size: 13px; color: #C8C6C4; }
.status { display: flex; gap: 8px; }
.chip { display: flex; align-items: center; gap: 5px; font-size: 11px; padding: 3px 10px; border-radius: 12px; background: #3B3A39; cursor: pointer; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; }
.chip.ok :deep(svg) { color: #92C353; }
.chip.warn :deep(svg) { color: #F2C811; }
.body { flex: 1; display: flex; min-height: 0; }
.rail { width: 64px; background: #fff; border-right: 1px solid var(--line); display: flex; flex-direction: column; align-items: stretch; padding: 6px 0; flex-shrink: 0; }
.rail button { border: none; background: none; display: flex; flex-direction: column; align-items: center; gap: 3px; padding: 8px 0; font-size: 10px; color: var(--fg-2); cursor: pointer; position: relative; }
.rail button:hover { background: #F3F2F1; color: var(--fg-1); }
.rail button.on { color: var(--fg-1); font-weight: 600; }
.rail button.on::before { content: ''; position: absolute; left: 0; top: 8px; bottom: 8px; width: 3px; background: var(--brand); }
.grow { flex: 1; }
.toasts { position: fixed; bottom: 48px; left: 50%; transform: translateX(-50%); display: flex; flex-direction: column; gap: 8px; z-index: 200; }
.toast { background: #252423; color: #fff; padding: 10px 16px; font-size: 13px; box-shadow: 0 6px 20px rgba(0, 0, 0, 0.25); white-space: pre-wrap; max-width: 560px; }
.toast.success { border-left: 4px solid #92C353; }
.toast.error { border-left: 4px solid #E81123; }
.toast.info { border-left: 4px solid #118DFF; }
</style>
