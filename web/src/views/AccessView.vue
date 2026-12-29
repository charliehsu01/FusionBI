<script setup lang="ts">
import AccessPanel from '@/components/settings/AccessPanel.vue'
</script>

<template>
  <div class="page"><AccessPanel /></div>
</template>

<style scoped>
.page { flex: 1; overflow: auto; padding: 24px 32px; background: var(--bg-2, #FAF9F8); }
/* 寬螢幕：內容限制寬度並置中 */
.page > :deep(*) { max-width: 1400px; margin-left: auto; margin-right: auto; }
@media (max-width: 600px) { .page { padding: 16px 12px; } }
</style>
