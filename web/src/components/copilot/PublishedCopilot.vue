<script setup lang="ts">
import { tr } from '@/i18n'
import Icon from '@/components/common/Icon.vue'
import CopilotPane from '@/components/copilot/CopilotPane.vue'
import { useReportStore } from '@/stores/report'

/**
 * 發佈畫面（常駐 / 快照 / iframe 嵌入）的唯讀 Copilot：右下角按鈕，打開後從右邊滑出。
 * 只能詢問這份報表的資料（快照畫面只根據快照回答），不會修改報表。
 * 點圖表上的「問 Copilot」也會打開這裡（共用 report.pane）。
 */
const report = useReportStore()
const open = () => { report.pane = 'copilot' }
const close = () => { report.pane = null }
</script>

<template>
  <button v-if="report.pane !== 'copilot'" class="fab" :title="tr('問 Copilot（Ask 模式：只能詢問這份報表的資料）')" :aria-label="tr('問 Copilot')" @click="open">
    <Icon name="sparkle" :size="20" />
  </button>
  <aside v-show="report.pane === 'copilot'" class="panel" aria-label="Copilot">
    <div class="head">
      <Icon name="sparkle" :size="14" /> <b>Copilot</b><span class="muted small">{{ tr('Ask 模式') }}</span>
      <span class="spacer" />
      <button class="x" :title="tr('關閉')" @click="close"><Icon name="close" :size="12" /></button>
    </div>
    <CopilotPane class="pane" />
  </aside>
</template>

<style scoped>
.fab { position: fixed; right: 18px; bottom: 18px; z-index: 40; display: inline-flex; align-items: center; justify-content: center; border: none; border-radius: 50%;
  width: 46px; height: 46px; padding: 0; color: #fff; transition: transform .15s; background: #744EC2; box-shadow: 0 4px 14px rgba(0, 0, 0, .18); cursor: pointer; }
.fab:hover { background: #6340AE; transform: scale(1.06); }
.panel { position: fixed; top: 0; right: 0; bottom: 0; z-index: 41; width: min(420px, calc(100 * var(--vw, 1vw))); background: #fff; border-left: 1px solid var(--line);
  box-shadow: -6px 0 18px rgba(0, 0, 0, .12); display: flex; flex-direction: column; }
.head { display: flex; align-items: center; gap: 6px; padding: 8px 10px; border-bottom: 1px solid var(--line); color: #744EC2; flex-shrink: 0; }
.head b { color: var(--fg-1); font-size: 13px; }
.spacer { flex: 1; }
.x { border: none; background: none; padding: 5px; cursor: pointer; border-radius: 4px; display: flex; color: var(--fg-2); }
.x:hover { background: #F3F2F1; }
.pane { flex: 1; min-height: 0; }
</style>
