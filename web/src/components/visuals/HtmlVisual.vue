<script setup lang="ts">
import { tr } from '@/i18n'
import type { VisualResult } from '@/api/types'

/**
 * HTML 區塊：顯示後端套好資料的文件。
 * 放在沙箱 iframe 裡：不允許執行 script、表單或導覽報表頁，文件本身也有內容安全政策，只能載入 https 圖片。
 */
defineProps<{ result: VisualResult }>()
</script>

<template>
  <iframe class="html-visual" sandbox="allow-popups" referrerpolicy="no-referrer" :srcdoc="result.html ?? ''" :title="tr('HTML 區塊')" />
</template>

<style scoped>
.html-visual { width: 100%; height: 100%; border: 0; display: block; background: transparent; }
</style>
