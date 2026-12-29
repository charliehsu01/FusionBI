<script setup lang="ts">
import { tr, dateLocale } from '@/i18n'
import { ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'

const report = useReportStore()
const renaming = ref<string>()

function rename(id: string, name: string) {
  const p = report.spec?.pages.find(x => x.id === id)
  if (p && name.trim()) p.name = name.trim()
  renaming.value = undefined
}
</script>

<template>
  <div class="tabs">
    <div class="scroller">
      <div
        v-for="p in report.spec?.pages ?? []"
        :key="p.id"
        class="tab"
        :class="{ active: report.page?.id === p.id }"
        @click="report.pageId = p.id"
        @dblclick="report.mode === 'edit' && (renaming = p.id)"
      >
        <input
          v-if="renaming === p.id"
          class="rename"
          :value="p.name"
          autofocus
          @blur="e => rename(p.id, (e.target as HTMLInputElement).value)"
          @keydown.enter="e => rename(p.id, (e.target as HTMLInputElement).value)"
          @click.stop
        />
        <span v-else>{{ p.name }}</span>
        <button v-if="report.mode === 'edit' && report.page?.id === p.id && p.widgets.length"
                class="x" :title="tr('複製這一頁（放在後面）')" @click.stop="report.duplicatePage(p.id)"><Icon name="copy" :size="10" /></button>
        <button v-if="report.mode === 'edit' && (report.spec?.pages.length ?? 0) > 1 && report.page?.id === p.id"
                class="x" :title="tr('刪除頁面')" @click.stop="report.removePage(p.id)"><Icon name="close" :size="10" /></button>
      </div>
      <button v-if="report.mode === 'edit'" class="add" :title="tr('新增頁面')" @click="report.showNewPage = true"><Icon name="plus" :size="14" /></button>
    </div>
    <div class="status">
      <span v-if="report.running" class="spinner sm" />
      <template v-else-if="report.result">
        {{ tr('第 {0} 頁，共 {1} 頁 · 資料更新於 {2}', (report.spec?.pages.findIndex(p => p.id === report.page?.id) ?? 0) + 1, report.spec?.pages.length, new Date(report.result.ranAt).toLocaleTimeString(dateLocale)) }}
      </template>
    </div>
  </div>
</template>

<style scoped>
.tabs { height: 34px; background: #fff; border-top: 1px solid var(--line); display: flex; align-items: stretch; flex-shrink: 0; }
.scroller { display: flex; align-items: stretch; overflow-x: auto; flex: 1; padding-left: 8px; }
.tab { display: flex; align-items: center; gap: 6px; padding: 0 16px; font-size: 13px; cursor: pointer; color: var(--fg-2); border-bottom: 3px solid transparent; white-space: nowrap; }
.tab:hover { background: #F3F2F1; }
.tab.active { color: var(--fg-1); font-weight: 600; border-bottom-color: var(--brand); background: #FAF9F8; }
.rename { font-size: 13px; padding: 1px 4px; width: 120px; }
.x { border: none; background: none; padding: 2px; color: var(--fg-2); cursor: pointer; display: flex; }
.add { border: none; background: none; padding: 0 12px; cursor: pointer; color: var(--fg-2); }
.add:hover { background: #F3F2F1; }
.status { display: flex; align-items: center; padding: 0 14px; font-size: 12px; color: var(--fg-2); white-space: nowrap; }
</style>
