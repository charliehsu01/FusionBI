<script setup lang="ts">
import Icon from '@/components/common/Icon.vue'

/** 設定頁的預覽用：模擬一個瀏覽器視窗（分頁、網址列），裡面放要預覽的畫面。 */
withDefaults(defineProps<{ tabTitle: string; address: string; height?: number }>(), { height: 290 })
</script>

<template>
  <div class="browser" aria-hidden="true">
    <div class="chrome">
      <div class="tabs">
        <span class="dots"><i /><i /><i /></span>
        <div class="tab"><slot name="icon" /><span class="tt">{{ tabTitle }}</span><em>×</em></div>
        <span class="plus">+</span>
      </div>
      <div class="bar">
        <span class="nav">‹ › ↻</span>
        <div class="addr"><Icon name="shield" :size="10" /> {{ address }}</div>
      </div>
    </div>
    <div class="page" :style="{ height: height + 'px' }"><slot /></div>
  </div>
</template>

<style scoped>
.browser { border: 1px solid #C8C6C4; border-radius: 8px; overflow: hidden; box-shadow: 0 10px 28px rgba(37, 36, 35, 0.12); max-width: 760px; user-select: none; }
.chrome { background: #DEE1E6; }
.tabs { display: flex; align-items: flex-end; gap: 8px; padding: 8px 10px 0; height: 36px; }
.dots { display: flex; gap: 6px; align-self: center; margin-right: 6px; }
.dots i { width: 11px; height: 11px; border-radius: 50%; background: #FF5F57; }
.dots i:nth-child(2) { background: #FEBC2E; }
.dots i:nth-child(3) { background: #28C840; }
.tab { display: flex; align-items: center; gap: 7px; background: #fff; border-radius: 8px 8px 0 0; padding: 0 10px; height: 28px; width: 230px; font-size: 12px; color: #3C4043; }
.tab .tt { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.tab em { font-style: normal; color: #80868B; }
.plus { color: #5F6368; font-size: 16px; align-self: center; }
.bar { display: flex; align-items: center; gap: 10px; background: #fff; padding: 5px 10px; border-bottom: 1px solid #DADCE0; }
.nav { color: #80868B; font-size: 13px; letter-spacing: 6px; }
.addr { flex: 1; display: flex; align-items: center; gap: 6px; background: #F1F3F4; border-radius: 14px; padding: 4px 12px; font-size: 12px; color: #3C4043; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
.page { position: relative; background: #F3F2F1; overflow: hidden; }
@media (max-width: 640px) { .tab { width: 150px; } }
</style>
