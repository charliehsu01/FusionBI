<script setup lang="ts">
import { computed } from 'vue'
import { brand, brandIconUrl, presetSvg, type Branding } from '@/utils/brand'

/** 網站圖示（品牌設定）。不給 value 時顯示目前的品牌。 */
const props = withDefaults(defineProps<{ size?: number; value?: Branding }>(), { size: 18 })
const b = computed(() => props.value ?? brand)
const custom = computed(() => b.value.icon === 'custom' && !!b.value.logoVersion)
</script>

<template>
  <img v-if="custom" class="brand-logo" :src="brandIconUrl(b)" :width="size" :height="size" alt="" />
  <!-- 內建圖示是程式裡固定的 SVG（不是使用者輸入），可以直接插入 -->
  <span v-else class="brand-logo" :style="{ width: size + 'px', height: size + 'px' }" v-html="presetSvg(b.icon)" />
</template>

<style scoped>
.brand-logo { display: inline-block; flex-shrink: 0; object-fit: contain; }
.brand-logo :deep(svg) { width: 100%; height: 100%; display: block; }
</style>
