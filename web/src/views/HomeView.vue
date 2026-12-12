<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Icon from '@/components/common/Icon.vue'
import { useAppStore } from '@/stores/app'
import { useReportStore } from '@/stores/report'
import { useAuthStore } from '@/stores/auth'
import { api } from '@/api/client'
import { kindIcon, kindLabel } from '@/utils/catalog'
import { timeAgo } from '@/utils/format'

const app = useAppStore()
const report = useReportStore()
const router = useRouter()
const auth = useAuthStore()
const prompt = ref('')

onMounted(() => { if (!auth.user?.mustChangePassword) { void app.loadReports(); void app.loadStatus() } })

/** 先選資料來源：帶著需求進入「選擇資料集」精靈，選完後 Copilot 只用選定的資料集組報表 */
function generate() {
  if (!prompt.value.trim()) return
  report.pendingPrompt = prompt.value.trim()
  void router.push({ name: 'report', params: { id: 'new' } })
}

async function remove(id: string, title: string) {
  if (!confirm(`確定刪除報表「${title}」？此動作無法復原。`)) return
  await api.deleteReport(id)
  await app.loadReports()
  app.notify('success', '已刪除')
}
</script>

<template>
  <div class="home">
    <div class="hero">
      <div>
        <h1>歡迎使用 FusionBI</h1>
        <p>連接 Google MCP Toolbox、Tableau 等 MCP 資料來源，跨來源融合成報表；用自然語言提問或讓 AI 組合報表，存檔後每次固定產生。</p>
      </div>
    </div>

    <section class="create">
      <div class="ai-card">
        <div class="ai-head"><Icon name="sparkle" :size="20" /> 用 Copilot 建立報表</div>
        <div class="muted small">先描述需求，下一步挑選要用的 MCP 資料集，Copilot 只會用你選的資料組報表。</div>
        <textarea v-model="prompt" rows="3" :disabled="!app.status?.llm.configured"
                  placeholder="例如：整合 BigQuery 訂單與 Tableau 的客戶資料，做一份各區域、各客群的營收與毛利分析，可以選日期區間"
                  @keydown.meta.enter="generate" @keydown.ctrl.enter="generate" />
        <div class="row">
          <button class="btn primary" :disabled="!prompt.trim() || !app.status?.llm.configured" @click="generate">
            下一步：選擇資料來源 <Icon name="right" :size="12" />
          </button>
          <span v-if="!app.status?.llm.configured" class="muted small">
            <template v-if="auth.isAdmin">需要先在 <a href="#" @click.prevent="router.push({ name: 'settings', query: { tab: 'ai' } })">設定</a> 選擇 AI 模型</template>
            <template v-else>AI 模型尚未設定，請聯絡系統管理員</template>
          </span>
        </div>
      </div>

      <button class="tile" @click="router.push({ name: 'report', params: { id: 'new' } })">
        <Icon name="report" :size="28" />
        <b>建立報表</b>
        <span>先從既有的 MCP 資料來源挑選資料集，再手動或用 Copilot 組合報表</span>
      </button>
      <button v-if="auth.isAdmin" class="tile" @click="router.push({ name: 'settings', query: { tab: 'sources' } })">
        <Icon name="plug" :size="28" />
        <b>連接資料來源</b>
        <span>新增 Google Toolbox、Tableau 或其他 MCP server（管理員）</span>
      </button>
      <button v-else class="tile" @click="router.push({ name: 'data' })">
        <Icon name="data" :size="28" />
        <b>探索資料</b>
        <span>瀏覽系統管理員已設定好的 MCP 資料集，先預覽內容再做報表</span>
      </button>
    </section>

    <div class="cols">
      <section class="panel">
        <h2>報表</h2>
        <table v-if="app.reports.length" class="list">
          <thead><tr><th>名稱</th><th>頁面</th><th>視覺效果</th><th>更新</th><th /></tr></thead>
          <tbody>
            <tr v-for="r in app.reports" :key="r.id" @click="router.push({ name: 'report', params: { id: r.id } })">
              <td><div class="name"><Icon name="report" class="ic" /><div><b>{{ r.title }}</b><div class="muted small">{{ r.description }}</div></div></div></td>
              <td>{{ r.pageCount }}</td>
              <td>{{ r.visualCount }}</td>
              <td class="muted">{{ timeAgo(r.updatedAt) }}</td>
              <td class="acts">
                <button class="btn-icon sm" title="常駐顯示（即時）" @click.stop="router.push({ name: 'view', params: { id: r.id } })"><Icon name="focus" :size="14" /></button>
                <button class="btn-icon sm" title="刪除" @click.stop="remove(r.id, r.title)"><Icon name="trash" :size="14" /></button>
              </td>
            </tr>
          </tbody>
        </table>
        <p v-else class="muted">還沒有報表。</p>
      </section>

      <section class="panel side">
        <h2>資料來源</h2>
        <div v-for="s in app.status?.sources ?? []" :key="s.id" class="source">
          <Icon :name="kindIcon[s.kind]" :size="18" />
          <div class="grow">
            <b>{{ s.name }}</b>
            <div class="muted small">{{ kindLabel[s.kind] }}</div>
          </div>
          <span class="pill" :class="s.enabled ? 'ok' : 'off'">{{ s.enabled ? '啟用' : '停用' }}</span>
        </div>
        <button v-if="auth.isAdmin" class="btn sm" @click="router.push({ name: 'settings', query: { tab: 'sources' } })"><Icon name="plus" :size="12" /> 新增資料來源</button>
        <p v-else class="muted small">資料來源連線由系統管理員設定。需要新的資料請聯絡管理員。</p>

        <h2 class="mt">AI 模型</h2>
        <div class="source">
          <Icon name="sparkle" :size="18" />
          <div class="grow"><b>{{ app.status?.llm.model ?? '尚未設定' }}</b></div>
          <span class="pill" :class="app.status?.llm.configured ? 'ok' : 'off'">{{ app.status?.llm.configured ? '可用' : '未設定' }}</span>
        </div>
      </section>
    </div>
  </div>
</template>

<style scoped>
.home { flex: 1; overflow: auto; padding: 28px 36px; background: #FAF9F8; }
.hero h1 { margin: 0; font-size: 26px; font-weight: 600; }
.hero p { margin: 8px 0 0; color: var(--fg-2); max-width: 760px; line-height: 1.6; }
.create { display: grid; grid-template-columns: 2fr 1fr 1fr; gap: 16px; margin: 24px 0; }
.ai-card { background: #fff; border: 1px solid var(--line); padding: 16px; display: flex; flex-direction: column; gap: 10px; border-top: 3px solid #744EC2; }
.ai-head { display: flex; align-items: center; gap: 8px; font-weight: 600; color: #744EC2; }
.ai-card textarea { font: inherit; font-size: 14px; padding: 8px 10px; resize: vertical; }
.row { display: flex; align-items: center; gap: 10px; }
.tile { background: #fff; border: 1px solid var(--line); padding: 16px; display: flex; flex-direction: column; align-items: flex-start; gap: 8px; cursor: pointer; text-align: left; font: inherit; }
.tile:hover { border-color: #8A8886; box-shadow: 0 2px 8px rgba(0, 0, 0, 0.08); }
.tile span { font-size: 12px; color: var(--fg-2); line-height: 1.5; }
.tile :deep(svg) { color: var(--accent); }
.cols { display: grid; grid-template-columns: 2fr 1fr; gap: 16px; }
.panel { background: #fff; border: 1px solid var(--line); padding: 16px 20px; }
.panel h2 { margin: 0 0 12px; font-size: 16px; font-weight: 600; }
.mt { margin-top: 20px !important; }
.list { width: 100%; border-collapse: collapse; font-size: 13px; }
.list th { text-align: left; font-weight: 600; font-size: 12px; color: var(--fg-2); padding: 6px 8px; border-bottom: 1px solid var(--line); }
.list td { padding: 10px 8px; border-bottom: 1px solid #F3F2F1; }
.list tbody tr { cursor: pointer; }
.list tbody tr:hover { background: #F3F2F1; }
.name { display: flex; gap: 10px; align-items: flex-start; }
.ic { color: #E8A317; margin-top: 2px; }
.source { display: flex; align-items: center; gap: 10px; padding: 8px 0; border-bottom: 1px solid #F3F2F1; font-size: 13px; }
.grow { flex: 1; min-width: 0; }
.pill { font-size: 11px; padding: 2px 8px; border-radius: 10px; }
.pill.ok { background: #DFF6DD; color: #107C10; }
.pill.off { background: #F3F2F1; color: var(--fg-2); }
.error { color: var(--danger); white-space: pre-wrap; }
.acts { white-space: nowrap; }
@media (max-width: 1000px) { .create, .cols { grid-template-columns: 1fr; } }
</style>
