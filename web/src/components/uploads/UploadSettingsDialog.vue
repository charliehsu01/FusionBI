<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import SharingEditor from './SharingEditor.vue'
import { api, errorMessage } from '@/api/client'
import type { UploadedDataset, UploadVisibility } from '@/api/types'

/** 自訂資料集的名稱、說明與分享設定。 */
const props = defineProps<{ dataset: UploadedDataset }>()
const emit = defineEmits<{ close: []; done: [dataset: UploadedDataset] }>()

const name = ref(props.dataset.name)
const tableName = ref(props.dataset.tableName)
const description = ref(props.dataset.description ?? '')
const visibility = ref<UploadVisibility>(props.dataset.visibility)
const sharedWith = ref<string[]>([...props.dataset.sharedWith])
const busy = ref(false)
const error = ref<string>()

const tableNameError = computed(() => tableName.value && !/^[a-z_][a-z0-9_]*$/.test(tableName.value) ? tr('只能用小寫英文、數字、底線，開頭不能是數字') : '')

async function save() {
  busy.value = true
  error.value = undefined
  try {
    emit('done', await api.uploadUpdate(props.dataset.id, {
      name: name.value.trim(), tableName: tableName.value.trim(), description: description.value,
      visibility: visibility.value, sharedWith: sharedWith.value,
    }))
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Modal :title="tr('設定：{0}', dataset.name)" width="520px" @close="emit('close')">
    <div class="form">
      <label class="field"><span>{{ tr('資料集名稱') }}</span><input v-model="name" /></label>
      <label class="field"><span>{{ tr('報表中的資料表名稱') }}</span><input v-model="tableName" />
        <span v-if="tableNameError" class="err small">{{ tableNameError }}</span>
        <span v-else class="muted small">{{ tr('只影響之後新加進報表的名稱；已經在用的報表不會變') }}</span>
      </label>
      <label class="field"><span>{{ tr('說明（AI 也會參考）') }}</span><textarea v-model="description" rows="3" /></label>
      <div class="field"><span>{{ tr('誰可以使用') }}</span><SharingEditor v-model:visibility="visibility" v-model:shared-with="sharedWith" /></div>
      <p v-if="dataset.database && visibility !== 'private'" class="warn-box">{{ tr('被分享的人使用時，是用你的資料庫帳號查詢：他們會看到你的帳號查得到的資料，但看不到連線設定和密碼，也不能再分享給別人。') }}</p>
      <div v-if="error" class="err small">{{ error }}</div>
    </div>
    <template #footer>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="busy || !name.trim() || !!tableNameError" @click="save">{{ tr('儲存') }}</button>
    </template>
  </Modal>
</template>

<style scoped>
.form { display: flex; flex-direction: column; gap: 12px; }
.field { display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
.field > span:first-child { font-weight: 600; }
.err { color: var(--danger); }
.warn-box { background: #FFF8E6; color: #7A4B00; border-radius: 6px; padding: 8px 10px; font-size: 12.5px; line-height: 1.6; margin: 0; }
</style>
