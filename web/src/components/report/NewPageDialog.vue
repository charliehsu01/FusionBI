<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref, watch } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'

/** 新增頁面：請 Copilot 協助建立、複製現有頁面再修改、或從空白頁開始 */
const emit = defineEmits<{ close: [] }>()
const report = useReportStore()
const app = useAppStore()

type Mode = 'copilot' | 'copy' | 'blank'
const pages = computed(() => report.spec?.pages ?? [])
const hasContent = computed(() => pages.value.some(p => p.widgets.length))
const aiReady = computed(() => !!app.status?.llm.configured)
/** 範例報表不能修改：不開放請 Copilot 產生新頁面 */
const sampleLocked = computed(() => app.isSample(report.spec?.id))
const mode = ref<Mode>(aiReady.value && !sampleLocked.value ? 'copilot' : hasContent.value ? 'copy' : 'blank')
// 預設複製目前這一頁（空白頁就挑第一個有內容的頁面）
const sourceId = ref(report.page?.widgets.length ? report.page.id : pages.value.find(p => p.widgets.length)?.id ?? pages.value[0]?.id ?? '')
const source = computed(() => pages.value.find(p => p.id === sourceId.value))
const name = ref('')
// 預設名稱和 duplicatePage 一樣：「原名（副本）」，重複時加編號
watch(source, s => {
  if (!s) { name.value = ''; return }
  const names = new Set(pages.value.map(p => p.name))
  const base = s.name.replace(/（副本(?: \d+)?）$/, '')
  let n = tr('{0}（副本）', base)
  for (let i = 2; names.has(n); i++) n = tr('{0}（副本 {1}）', base, i)
  name.value = n
}, { immediate: true })

function confirm() {
  if (mode.value === 'copy') {
    if (!source.value) return
    report.duplicatePage(source.value.id, name.value)
    app.notify('success', tr('已複製「{0}」，可以直接修改這一頁', source.value.name))
  } else if (mode.value === 'copilot') {
    report.newPage()
  } else {
    report.addPage()
  }
  emit('close')
}
</script>

<template>
  <Modal :title="tr('新增頁面')" width="620px" @close="emit('close')">
    <div class="options">
      <button type="button" class="opt" :class="{ on: mode === 'copilot' }" :disabled="!aiReady || sampleLocked" @click="mode = 'copilot'">
        <span class="ic ai"><Icon name="sparkle" :size="18" /></span>
        <b>{{ tr('請 Copilot 協助建立') }}</b>
        <span>{{ tr('描述這一頁的目的，挑版面風格，AI 會整理需求並產生這一頁') }}</span>
        <small v-if="sampleLocked" class="muted">{{ tr('範例報表請先另存副本') }}</small>
        <small v-else-if="!aiReady" class="warn">{{ tr('AI 模型尚未設定') }}</small>
      </button>
      <button type="button" class="opt" :class="{ on: mode === 'copy' }" :disabled="!hasContent" @click="mode = 'copy'">
        <span class="ic"><Icon name="copy" :size="18" /></span>
        <b>{{ tr('複製現有頁面再修改') }}</b>
        <span>{{ tr('整頁的視覺效果、版面與設定都複製一份，改成你要的樣子') }}</span>
        <small v-if="!hasContent" class="muted">{{ tr('還沒有可以複製的頁面') }}</small>
      </button>
      <button type="button" class="opt" :class="{ on: mode === 'blank' }" @click="mode = 'blank'">
        <span class="ic"><Icon name="page" :size="18" /></span>
        <b>{{ tr('空白頁') }}</b>
        <span>{{ tr('從空白開始，自己加入視覺效果') }}</span>
      </button>
    </div>

    <div v-if="mode === 'copy' && hasContent" class="copy-form">
      <label class="field"><span>{{ tr('要複製的頁面') }}</span>
        <select v-model="sourceId">
          <option v-for="p in pages" :key="p.id" :value="p.id" :disabled="!p.widgets.length">
            {{ tr('{0}（{1} 個視覺效果）', p.name, p.widgets.length) }}
          </option>
        </select>
      </label>
      <label class="field"><span>{{ tr('新頁面名稱') }}</span><input v-model="name" maxlength="60" /></label>
      <p class="muted small">{{ tr('複製的頁面會放在「{0}」後面。修改副本不會影響原本那一頁。', source?.name) }}</p>
    </div>

    <template #footer>
      <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
      <button class="btn primary" :disabled="mode === 'copy' && !source" @click="confirm">
        {{ mode === 'copilot' ? tr('下一步：描述這一頁') : mode === 'copy' ? tr('複製頁面') : tr('新增空白頁') }}
      </button>
    </template>
  </Modal>
</template>

<style scoped>
.options { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
.opt { display: flex; flex-direction: column; align-items: flex-start; gap: 6px; text-align: left; padding: 14px; border: 1.5px solid var(--line); border-radius: 10px; background: #fff; cursor: pointer; font: inherit; color: inherit; }
.opt:hover:not(:disabled) { border-color: #B9A6F7; }
.opt.on { border-color: #7A5AF8; background: #FAF8FF; box-shadow: 0 0 0 3px rgba(122, 90, 248, .12); }
.opt:disabled { opacity: .5; cursor: default; }
.opt b { font-size: 14px; }
.opt > span:not(.ic) { font-size: 12px; color: var(--fg-2); line-height: 1.45; }
.ic { width: 32px; height: 32px; border-radius: 8px; display: flex; align-items: center; justify-content: center; background: #F2F4F7; color: #475467; }
.ic.ai { background: #F1EDFC; color: #6941C6; }
.warn { color: #B54708; }
.copy-form { margin-top: 14px; display: flex; flex-direction: column; gap: 8px; }
.copy-form .field { margin: 0; }
@media (max-width: 640px) { .options { grid-template-columns: 1fr; } }
</style>
