<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import { api, migrationModel, setMigrationModel } from '@/api/client'
import type { LlmModelList } from '@/api/types'

/**
 * 轉移報表用的 AI 模型（計算欄位轉換、依截圖調整版面共用）：
 * 系統管理員可以選所有設定好的模型，記在這台瀏覽器，和 Copilot 的選擇分開。
 */
defineProps<{ disabled?: boolean }>()
const emit = defineEmits<{ ready: [hasModel: boolean] }>()

const models = ref<LlmModelList>()
const modelId = ref('')
onMounted(async () => {
  try {
    models.value = await api.aiModels()
  } catch {
    emit('ready', true) // 讀不到清單：讓後端決定（用預設模型）
    return
  }
  const list = models.value.models
  const saved = migrationModel()
  const def = models.value.defaultModel
  // 記住的模型還能用就用它；不然用預設模型
  modelId.value = list.some(m => m.id === saved) ? saved : def && list.some(m => m.id === def) ? def : list[0]?.id ?? ''
  if (saved && saved !== modelId.value) setMigrationModel(null)
  emit('ready', list.length > 0)
})
watch(modelId, id => { if (id) setMigrationModel(id) })
const label = computed(() => models.value?.models.find(m => m.id === modelId.value)?.label ?? '')
const none = computed(() => !!models.value && models.value.models.length === 0)
</script>

<template>
  <label v-if="models && models.models.length" class="model">
    <span class="muted small">{{ tr('這次轉移用的 AI 模型') }}</span>
    <select v-if="models.models.length > 1" v-model="modelId" :disabled="disabled" :title="tr('轉換計算欄位、調整版面都用這個模型：LOD 與表計算建議選比較好的模型。會記在這台瀏覽器，和 Copilot 的選擇分開。')">
      <option v-for="m in models.models" :key="m.id" :value="m.id">{{ m.label }}{{ m.id === models.defaultModel ? tr('（預設）') : '' }}</option>
    </select>
    <b v-else class="small one" :title="tr('「設定 → AI 模型」只設定了一個模型')">{{ label }}</b>
  </label>
  <div v-else-if="none" class="model">
    <span class="muted small">{{ tr('這次轉移用的 AI 模型') }}</span>
    <span class="small one warn">{{ tr('還沒有設定') }} · <RouterLink :to="{ name: 'settings', query: { tab: 'ai' } }">{{ tr('前往設定') }}</RouterLink></span>
  </div>
</template>

<style scoped>
.model { display: flex; flex-direction: column; gap: 3px; }
.model select { max-width: 260px; }
.one { line-height: 28px; }
.warn { color: #835B00; }
</style>
