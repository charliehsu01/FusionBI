<script setup lang="ts">
import UploadedDatasetsPanel from '@/components/uploads/UploadedDatasetsPanel.vue'

/** 個人資料：管理自己上傳的 CSV / Excel（上傳、更新、分享、刪除） */
</script>

<template>
  <div class="page"><UploadedDatasetsPanel mode="mine" /></div>
</template>

<style scoped>
.page { flex: 1; overflow: auto; padding: 24px 32px; }
.page > section { max-width: 1440px; margin: 0 auto; }
@media (max-width: 600px) { .page { padding: 16px 12px; } }
</style>
