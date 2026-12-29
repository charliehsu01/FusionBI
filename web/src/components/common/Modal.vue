<script setup lang="ts">
import { tr } from '@/i18n'
import Icon from './Icon.vue'

withDefaults(defineProps<{ title: string; width?: string; closable?: boolean }>(), { width: '640px', closable: true })
const emit = defineEmits<{ close: [] }>()
</script>

<template>
  <Teleport to="body">
    <div class="overlay" @mousedown.self="emit('close')">
      <div class="modal" :style="{ width }" role="dialog" :aria-label="title">
        <header>
          <h2>{{ title }}</h2>
          <button v-if="closable" class="btn-icon" :title="tr('關閉')" @click="emit('close')"><Icon name="close" /></button>
        </header>
        <div class="body"><slot /></div>
        <footer v-if="$slots.footer"><slot name="footer" /></footer>
      </div>
    </div>
  </Teleport>
</template>

<style scoped>
.overlay { position: fixed; inset: 0; background: rgba(0, 0, 0, 0.4); display: flex; align-items: center; justify-content: center; z-index: 100; }
.modal { background: #fff; max-width: calc(96 * var(--vw, 1vw)); max-height: calc(92 * var(--vh, 1vh)); display: flex; flex-direction: column; box-shadow: 0 16px 48px rgba(0, 0, 0, 0.25); border-radius: 4px; }
header { display: flex; align-items: center; justify-content: space-between; padding: 16px 20px 8px; }
h2 { margin: 0; font-size: 18px; font-weight: 600; }
.body { padding: 8px 20px 16px; overflow: auto; }
footer { display: flex; justify-content: flex-end; gap: 8px; padding: 12px 20px 16px; border-top: 1px solid var(--line); }
</style>
