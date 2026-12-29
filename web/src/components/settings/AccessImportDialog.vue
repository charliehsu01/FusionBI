<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, ref } from 'vue'
import Modal from '@/components/common/Modal.vue'
import Icon from '@/components/common/Icon.vue'
import { useAuthStore } from '@/stores/auth'
import { api, errorMessage } from '@/api/client'
import type { AccessImportPreview, AccessImportResult } from '@/api/types'

/** 從 CSV / Excel 匯入組織成員：建立角色、把人加進角色。工具仍在畫面上勾選。 */
const emit = defineEmits<{ close: []; done: [] }>()
const auth = useAuthStore()

const file = ref<File>()
const createAccounts = ref(true)
const preview = ref<AccessImportPreview>()
const result = ref<AccessImportResult>()
const busy = ref(false)
const error = ref<string>()

async function load() {
  if (!file.value) return
  busy.value = true
  error.value = undefined
  try {
    preview.value = await api.accessImportPreview(file.value)
  } catch (e) {
    preview.value = undefined
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
function pick(e: Event) {
  const input = e.target as HTMLInputElement
  file.value = input.files?.[0]
  input.value = '' // 修正名單後選同一個檔案也會重新檢查
  void load()
}

const totals = computed(() => {
  const p = preview.value
  if (!p) return undefined
  return {
    newRoles: p.roles.filter(r => r.isNew).length,
    add: p.roles.reduce((n, r) => n + r.add.length, 0),
  }
})
const willCreate = computed(() => auth.isAdmin && createAccounts.value && (preview.value?.newAccounts.length ?? 0) > 0)

async function apply() {
  if (!preview.value) return
  busy.value = true
  error.value = undefined
  try {
    result.value = await api.accessImportApply(preview.value.rows, auth.isAdmin && createAccounts.value)
    emit('done')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}

/** 新帳號的初始密碼只顯示這一次：可以下載成 CSV 交給同事（第一次登入會要求改密碼） */
function downloadAccounts() {
  const rows = [[tr('帳號'), tr('姓名'), tr('初始密碼')], ...(result.value?.created ?? []).map(c => [c.username, c.displayName, c.password])]
  const csv = '\uFEFF' + rows.map(r => r.map(v => `"${String(v).replace(/"/g, '""')}"`).join(',')).join('\r\n')
  const a = document.createElement('a')
  a.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }))
  a.download = tr('新帳號初始密碼.csv')
  a.click()
  URL.revokeObjectURL(a.href)
}
const names = (list: { displayName: string }[], max = 8) =>
  list.slice(0, max).map(p => p.displayName).join('、') + (list.length > max ? tr(' 等 {0} 人', list.length) : '')
</script>

<template>
  <Modal :title="tr('匯入組織成員')" width="820px" @close="emit('close')">
    <!-- 完成 -->
    <div v-if="result" class="done">
      <p class="ok"><Icon name="check" :size="14" /> {{ tr('已匯入，角色與成員立即生效。角色能用的工具請在權限頁勾選。') }}</p>
      <div v-if="result.created.length" class="accounts">
        <p><b>{{ tr('已建立 {0} 個新帳號', result.created.length) }}</b>{{ tr('（一般員工）。初始密碼') }}<b>{{ tr('只顯示這一次') }}</b>{{ tr('，第一次登入會要求修改；用公司帳號或 Microsoft 帳號登入的人不需要這組密碼。') }}</p>
        <button class="btn sm" @click="downloadAccounts"><Icon name="download" :size="12" /> {{ tr('下載帳號與初始密碼（CSV）') }}</button>
        <table>
          <thead><tr><th>{{ tr('帳號') }}</th><th>{{ tr('姓名') }}</th><th>{{ tr('初始密碼') }}</th></tr></thead>
          <tbody><tr v-for="c in result.created.slice(0, 50)" :key="c.username"><td>{{ c.username }}</td><td>{{ c.displayName }}</td><td class="mono">{{ c.password }}</td></tr></tbody>
        </table>
        <p v-if="result.created.length > 50" class="muted small">{{ tr('還有 {0} 個，請下載 CSV 查看。', result.created.length - 50) }}</p>
      </div>
      <ul v-if="result.skipped.length" class="warn-list"><li v-for="s in result.skipped" :key="s">{{ s }}</li></ul>
    </div>

    <template v-else>
      <p class="muted">{{ tr('每一列代表「某個人屬於某個角色」，同一個人可以出現在多個角色。只需要') }}<b>{{ tr('角色') }}</b>{{ tr('與') }}<b>{{ tr('帳號') }}</b>{{ tr('兩欄，其他欄位都可以不放。支援 CSV 與 Excel（.xlsx）。') }}
        <a :href="api.accessImportTemplateUrl()" download>{{ tr('下載範本') }}</a></p>

      <div v-if="!preview" class="example">
        <div class="ex-head"><b>{{ tr('名單範例') }}</b><span class="muted small">{{ tr('一列 = 一個人屬於一個角色；同一個人屬於多個角色就寫多列（例如王小明）') }}</span></div>
        <table>
          <thead>
            <tr><th>{{ tr('角色') }} <span class="req">{{ tr('必填') }}</span></th><th>{{ tr('帳號') }} <span class="req">{{ tr('必填') }}</span></th><th>{{ tr('姓名') }} <span class="opt">{{ tr('選填') }}</span></th></tr>
          </thead>
          <tbody>
            <tr><td>{{ tr('業務') }}</td><td>E1001</td><td>{{ tr('王小明') }}</td></tr>
            <tr><td>{{ tr('業務') }}</td><td>E1002</td><td>{{ tr('林美華') }}</td></tr>
            <tr><td>{{ tr('財務') }}</td><td>E2001</td><td>{{ tr('陳大文') }}</td></tr>
            <tr><td>{{ tr('主管') }}</td><td>E1001</td><td>{{ tr('王小明') }}</td></tr>
          </tbody>
        </table>
        <p class="muted small">{{ tr('標題可以換成習慣的寫法：角色 → 部門、群組；帳號 → 工號、員編、email；姓名 → 名稱。「姓名」只在需要順便建立新帳號時用到，可以整欄不放。其他欄位會被忽略；角色說明請在權限頁填寫。') }}</p>
      </div>

      <div class="pick">
        <label class="btn"><Icon name="upload" :size="12" /> {{ tr('選擇檔案') }}<input type="file" accept=".csv,.tsv,.txt,.xlsx" hidden @change="pick" /></label>
        <span v-if="file" class="small">{{ file.name }}</span>
        <span v-if="busy" class="spinner sm" />
      </div>

      <p class="muted small rule">{{ tr('匯入只會') }}<b>{{ tr('把人加進角色') }}</b>{{ tr('，不會移除原本的成員；名單裡還沒有的角色會自動建立（工具之後再勾）。要移除成員請在權限頁手動取消勾選。') }}</p>

      <div v-if="error" class="error-box">{{ error }}</div>

      <template v-if="preview && totals">
        <div v-if="preview.conflicts?.length" class="conflicts">
          <b><Icon name="warning" :size="13" /> {{ tr('有 {0} 個帳號資料不一致，請先確認', preview.conflicts.length) }}</b>
          <ul><li v-for="c in preview.conflicts.slice(0, 30)" :key="c">{{ c }}</li><li v-if="preview.conflicts.length > 30">{{ tr('…還有 {0} 個', preview.conflicts.length - 30) }}</li></ul>
          <span class="muted small">{{ tr('可以修正名單後重新選擇檔案；確認沒問題也可以直接匯入。') }}</span>
        </div>
        <p class="summary">{{ tr('共 {0} 列、{1} 個角色：新角色 {2} 個，加入 {3} 人次。', preview.rows.length, preview.roles.length, totals.newRoles, totals.add) }}</p>
        <table class="plan">
          <thead><tr><th>{{ tr('角色') }}</th><th>{{ tr('加入') }}</th><th>{{ tr('已經是成員') }}</th><th>{{ tr('沒有帳號') }}</th></tr></thead>
          <tbody>
            <tr v-for="r in preview.roles" :key="r.name">
              <td><b>{{ r.name }}</b> <span v-if="r.isNew" class="tag" :title="tr('目前還沒有這個角色，匯入時會自動建立')">{{ tr('新角色，會自動建立') }}</span><div v-if="r.description" class="muted small">{{ r.description }}</div></td>
              <td :title="r.add.map(p => p.displayName).join('、')">{{ r.add.length || '—' }}<div v-if="r.add.length" class="muted small">{{ names(r.add, 4) }}</div></td>
              <td>{{ r.keep || '—' }}</td>
              <td>{{ r.newAccounts.length || '—' }}</td>
            </tr>
          </tbody>
        </table>

        <div v-if="preview.newAccounts.length" class="new">
          <b>{{ tr('{0} 位還沒有 FusionBI 帳號', preview.newAccounts.length) }}</b>：{{ names(preview.newAccounts) }}
          <label v-if="auth.isAdmin" class="check"><input v-model="createAccounts" type="checkbox" /> {{ tr('順便建立帳號（一般員工，產生初始密碼，第一次登入要修改）') }}</label>
          <p v-else class="muted small">{{ tr('建立帳號需要系統管理員。這些人這次會先略過；等他們用公司帳號登入過一次（或請系統管理員匯入）後再匯入即可。') }}</p>
        </div>
        <ul v-if="preview.warnings.length" class="warn-list"><li v-for="w in preview.warnings.slice(0, 20)" :key="w">{{ w }}</li><li v-if="preview.warnings.length > 20">{{ tr('…還有 {0} 則', preview.warnings.length - 20) }}</li></ul>
      </template>
    </template>

    <template #footer>
      <template v-if="result"><button class="btn primary" @click="emit('close')">{{ tr('完成') }}</button></template>
      <template v-else>
        <button class="btn" @click="emit('close')">{{ tr('取消') }}</button>
        <button class="btn primary" :disabled="!preview || busy" @click="apply">
          <span v-if="busy && preview" class="spinner sm light" /> {{ tr('匯入{0}', willCreate ? tr('並建立 {0} 個帳號', preview?.newAccounts.length) : '') }}
        </button>
      </template>
    </template>
  </Modal>
</template>

<style scoped>
p { line-height: 1.6; }
.example { border: 1px solid var(--line); background: #FAF9F8; padding: 10px 12px; margin: 10px 0; }
.ex-head { display: flex; gap: 10px; align-items: baseline; margin-bottom: 6px; flex-wrap: wrap; }
.example table { background: #fff; }
.example p { margin: 6px 0 0; }
.req { font-size: 10px; background: #FDE7E9; color: #A4262C; padding: 0 5px; border-radius: 6px; font-weight: 500; }
.opt { font-size: 10px; background: #EDEBE9; color: #605E5C; padding: 0 5px; border-radius: 6px; font-weight: 500; }
.pick { display: flex; gap: 10px; align-items: center; margin: 10px 0; }
.rule { margin: 0 0 12px; }
.conflicts { background: #FDF3F4; border: 1px solid #F1C5CA; padding: 8px 12px; margin-bottom: 10px; font-size: 13px; }
.conflicts b { display: flex; gap: 6px; align-items: center; color: #A4262C; }
.conflicts ul { margin: 6px 0; padding-left: 20px; line-height: 1.6; }
.summary { font-weight: 600; margin: 8px 0; }
table { width: 100%; border-collapse: collapse; font-size: 13px; }
th, td { border-bottom: 1px solid var(--line); padding: 6px 8px; text-align: left; vertical-align: top; }
th { background: #FAF9F8; font-weight: 600; }
.plan { max-height: 320px; }
.tag { font-size: 11px; background: #DFF6DD; color: #107C10; padding: 0 6px; border-radius: 8px; }
.bad { color: var(--danger); }
.new { margin-top: 12px; background: #FFF8E5; border: 1px solid #F2D58A; padding: 8px 12px; font-size: 13px; display: flex; flex-direction: column; gap: 6px; }
.check { display: flex; gap: 6px; align-items: center; }
.warn-list { margin: 10px 0 0; padding-left: 20px; color: #8A6100; font-size: 12px; line-height: 1.6; }
.done .ok { color: #107C10; display: flex; gap: 6px; align-items: center; }
.accounts { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
.mono { font-family: ui-monospace, monospace; }
</style>
