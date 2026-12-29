<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref } from 'vue'
import Icon from '@/components/common/Icon.vue'
import AccessImportDialog from '@/components/settings/AccessImportDialog.vue'
import { useAppStore } from '@/stores/app'
import { api, errorMessage } from '@/api/client'
import { sourceKindIcon } from '@/utils/catalog'
import { useCollapsed } from '@/utils/collapse'
import type { AccessOverview, AccessRole, AccessSource, AccessUser, DataSourceKind } from '@/api/types'

/**
 * 角色與工具權限（RBAC）：系統管理員與工具管理員使用。
 * 一般員工只看得到自己角色開放的工具；沒加入任何角色就看不到工具（內建範例與上傳的資料集除外）。
 */
const app = useAppStore()
const data = ref<AccessOverview>()
const roles = ref<AccessRole[]>([])
const selectedId = ref<string>()
const loading = ref(false)
const saving = ref(false)
const dirty = ref(false)
const error = ref<string>()
const importing = ref(false)
function onImported() {
  dirty.value = false
  void load()
}

async function load(refresh = false) {
  loading.value = true
  error.value = undefined
  try {
    data.value = await api.access(refresh)
    if (!dirty.value) {
      roles.value = JSON.parse(JSON.stringify(data.value.roles))
      if (!roles.value.some(r => r.id === selectedId.value)) selectedId.value = roles.value[0]?.id
    }
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(() => load())

const role = computed(() => roles.value.find(r => r.id === selectedId.value))
const users = computed(() => (data.value?.users ?? []).filter(u => !u.disabled))
const sources = computed(() => (data.value?.sources ?? []).filter(s => !s.builtIn))
const builtIns = computed(() => (data.value?.sources ?? []).filter(s => s.builtIn))
const seesAll = (u: AccessUser) => u.role === 'admin' || u.role === 'toolAdmin'
const roleLabel = (u: AccessUser) => (u.role === 'admin' ? tr('系統管理員') : u.role === 'toolAdmin' ? tr('工具管理員') : '')

function changed() { dirty.value = true }

let seq = 0
function addRole() {
  const id = `new-${Date.now().toString(36)}-${seq++}`
  roles.value.push({ id, name: tr('新角色 {0}', roles.value.length + 1), description: '', members: [], tools: [] })
  selectedId.value = id
  changed()
}
function removeRole(r: AccessRole) {
  if (!confirm(tr('刪除角色「{0}」？屬於這個角色的人會失去它開放的工具（存檔後生效）。', r.name))) return
  roles.value = roles.value.filter(x => x !== r)
  selectedId.value = roles.value[0]?.id
  changed()
}

// ---- 成員 ----
const view = ref<'roles' | 'tools'>('roles')
const onlyMembers = ref(false)
const memberSearch = ref('')
const shownUsers = computed(() => {
  const q = memberSearch.value.trim().toLowerCase()
  return users.value.filter(u =>
    (!onlyMembers.value || role.value?.members.includes(u.id)) &&
    (!q || (u.displayName + ' ' + u.username + ' ' + (u.email ?? '')).toLowerCase().includes(q)))
})
function toggleMember(u: AccessUser) {
  const r = role.value!
  r.members = r.members.includes(u.id) ? r.members.filter(m => m !== u.id) : [...r.members, u.id]
  changed()
}

// ---- 工具 ----
const toolSearch = ref('')
const toolSource = ref('')
// 依資料來源折疊；搜尋或選了來源時一律展開
const fold = useCollapsed('access-tools')
const toolFiltering = computed(() => !!toolSearch.value.trim() || !!toolSource.value)
const shownIds = computed(() => shownSources.value.map(s => s.id))
const wholeSource = (s: AccessSource) => !!role.value?.tools.some(t => t.source === s.id && !t.tool)
const hasTool = (s: AccessSource, tool: string) => wholeSource(s) || !!role.value?.tools.some(t => t.source === s.id && t.tool === tool)
function toggleWhole(s: AccessSource) {
  const r = role.value!
  r.tools = wholeSource(s) ? r.tools.filter(t => t.source !== s.id) : [...r.tools.filter(t => t.source !== s.id), { source: s.id, tool: null }]
  changed()
}
function toggleTool(s: AccessSource, tool: string) {
  const r = role.value!
  r.tools = r.tools.some(t => t.source === s.id && t.tool === tool)
    ? r.tools.filter(t => !(t.source === s.id && t.tool === tool))
    : [...r.tools, { source: s.id, tool }]
  changed()
}
/** 角色裡有、但目前目錄已經沒有的工具（來源刪掉、工具改名）：列出來方便移除 */
const missing = computed(() => {
  if (!role.value) return []
  const all = data.value?.sources ?? []
  const ids = new Set(all.map(s => s.id))
  const keys = new Set(all.flatMap(s => s.tools.map(t => `${s.id}|${t.tool}`)))
  const pending = new Set(all.filter(s => s.loading || s.error).map(s => s.id)) // 還在讀或讀取失敗：先不判斷
  return role.value.tools.filter(t => !pending.has(t.source) && (t.tool ? !keys.has(`${t.source}|${t.tool}`) : !ids.has(t.source)))
})
function dropGrant(i: number) {
  const g = missing.value[i]
  role.value!.tools = role.value!.tools.filter(t => t !== g)
  changed()
}
const shownSources = computed(() => {
  const q = toolSearch.value.trim().toLowerCase()
  return sources.value
    .filter(s => !toolSource.value || s.id === toolSource.value)
    .map(s => ({ ...s, tools: q ? s.tools.filter(t => (t.tool + ' ' + t.datasets.join(' ') + ' ' + s.name).toLowerCase().includes(q)) : s.tools }))
    .filter(s => !q || s.tools.length > 0 || s.name.toLowerCase().includes(q))
})
const grantedIn = (s: AccessSource) => s.tools.filter(t => role.value?.tools.some(g => g.source === s.id && g.tool === t.tool)).length
const toolCount = (r: AccessRole) => r.tools.reduce((n, t) => n + (t.tool ? 1 : (sources.value.find(s => s.id === t.source)?.tools.length ?? 0)), 0)

// ---- 使用者總覽：還沒加入任何角色的一般員工看不到工具 ----
const rolesOf = (u: AccessUser) => roles.value.filter(r => r.members.includes(u.id)).map(r => r.name)
const noRole = computed(() => users.value.filter(u => !seesAll(u) && rolesOf(u).length === 0))
const showNoRole = ref(false)


async function save() {
  saving.value = true
  try {
    const res = await api.saveAccess(roles.value.map(r => ({ ...r, id: r.id.startsWith('new-') ? '' : r.id })))
    const pickedName = role.value?.name
    roles.value = JSON.parse(JSON.stringify(res.roles))
    selectedId.value = roles.value.find(r => r.name === pickedName)?.id ?? roles.value[0]?.id
    dirty.value = false
    app.notify('success', tr('已儲存角色與工具權限，立即生效'))
    void app.loadCatalog(true)
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    saving.value = false
  }
}
function discard() {
  if (!data.value) return
  roles.value = JSON.parse(JSON.stringify(data.value.roles))
  selectedId.value = roles.value[0]?.id
  dirty.value = false
}
</script>

<template>
  <section class="access" :class="{ 'has-bar': dirty }">
    <header class="head">
      <h2>{{ tr('角色與權限') }}</h2>
      <p>{{ tr('一般員工只看得到自己角色開放的工具，') }}<b>{{ tr('還沒加入任何角色的人看不到任何工具') }}</b>{{ tr('。系統管理員與工具管理員看得到全部；內建範例與上傳的 CSV / Excel 不受角色限制。') }}</p>
    </header>

    <nav class="steps" :aria-label="tr('設定步驟')">
      <button :class="{ on: view === 'roles' }" @click="view = 'roles'">
        <span class="num">1</span>
        <span class="txt"><b>{{ tr('角色與成員') }}</b><small>{{ tr('建立角色，把人加進去') }}</small></span>
        <span class="badge">{{ tr('{0} 個角色', roles.length) }}</span>
      </button>
      <span class="link" aria-hidden="true" />
      <button :class="{ on: view === 'tools' }" @click="view = 'tools'">
        <span class="num">2</span>
        <span class="txt"><b>{{ tr('工具權限') }}</b><small>{{ tr('勾選每個角色能用的工具') }}</small></span>
      </button>
    </nav>

    <div v-if="error" class="error-box">{{ error }}</div>
    <div v-else-if="!data" class="muted"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>

    <template v-else>
      <div v-if="view === 'roles' && noRole.length" class="notice">
        <Icon name="warning" :size="14" />
        <span>{{ tr('{0} 位一般員工還沒有加入任何角色，目前看不到任何工具。', noRole.length) }}</span>
        <button class="linkbtn" @click="showNoRole = !showNoRole">{{ showNoRole ? tr('收起名單') : tr('查看名單') }}</button>
        <div v-if="showNoRole" class="norole">
          <table>
            <thead><tr><th>{{ tr('姓名') }}</th><th>{{ tr('帳號') }}</th><th>Email</th></tr></thead>
            <tbody>
              <tr v-for="u in noRole" :key="u.id"><td>{{ u.displayName }}</td><td class="mono">{{ u.username }}</td><td>{{ u.email || '—' }}</td></tr>
            </tbody>
          </table>
        </div>
      </div>

      <div v-if="view === 'tools' && !roles.length" class="empty-state">
        <Icon name="user" :size="28" />
        <p>{{ tr('還沒有角色。先建立角色並加入成員，再回來設定工具。') }}</p>
        <button class="btn primary" @click="view = 'roles'">{{ tr('前往角色與成員') }}</button>
      </div>

      <div v-else class="workspace">
        <!-- 角色清單（兩個步驟共用） -->
        <aside class="rolebar">
          <div class="rolebar-head">
            <span>{{ tr('角色') }}</span>
            <template v-if="view === 'roles'">
              <button class="icon-btn" :title="tr('從 CSV / Excel 匯入角色與成員')" :disabled="dirty" @click="importing = true"><Icon name="upload" :size="14" /></button>
              <button class="icon-btn" :title="tr('新增角色')" @click="addRole"><Icon name="plus" :size="14" /></button>
            </template>
          </div>
          <button v-for="r in roles" :key="r.id" class="role" :class="{ on: r.id === selectedId }" @click="selectedId = r.id">
            <span class="avatar">{{ (r.name || '?').slice(0, 1) }}</span>
            <span class="role-name">{{ r.name || tr('未命名角色') }}</span>
            <span class="role-meta">{{ view === 'roles' ? tr('{0} 人', r.members.length) : tr('{0} 個工具', toolCount(r)) }}</span>
          </button>
          <div v-if="!roles.length" class="rolebar-empty">
            <p>{{ tr('還沒有角色') }}</p>
            <button class="btn sm" @click="addRole"><Icon name="plus" :size="12" /> {{ tr('新增角色') }}</button>
            <button class="btn sm" @click="importing = true"><Icon name="upload" :size="12" /> {{ tr('匯入成員') }}</button>
          </div>
        </aside>

        <!-- ① 角色與成員 -->
        <div v-if="view === 'roles' && role" class="panel">
          <div class="role-form">
            <label class="field name"><span>{{ tr('角色名稱') }}</span><input v-model="role.name" maxlength="40" :placeholder="tr('例如：業務、財務、主管')" @input="changed" /></label>
            <label class="field desc"><span>{{ tr('說明（選填）') }}</span><input v-model="role.description" maxlength="200" :placeholder="tr('例如：業務部門，看訂單與客戶資料')" @input="changed" /></label>
            <button class="icon-btn danger" :title="tr('刪除角色')" @click="removeRole(role)"><Icon name="trash" :size="15" /></button>
          </div>

          <div class="section-head">
            <h3>{{ tr('成員') }}</h3>
            <span class="pill">{{ tr('{0} 人', role.members.length) }}</span>
            <span class="grow" />
            <input v-model="memberSearch" class="search" :placeholder="tr('搜尋姓名、帳號或 email')" />
            <label class="toggle"><input v-model="onlyMembers" type="checkbox" /> {{ tr('只看成員') }}</label>
          </div>
          <div class="people">
            <label v-for="u in shownUsers" :key="u.id" class="person" :class="{ on: role.members.includes(u.id), all: seesAll(u) }">
              <input type="checkbox" :checked="role.members.includes(u.id)" @change="toggleMember(u)" />
              <span class="avatar sm">{{ u.displayName.slice(0, 1) }}</span>
              <span class="who"><b>{{ u.displayName }}</b><small>{{ u.email || u.username }}</small></span>
              <span v-if="seesAll(u)" class="pill soft" :title="tr('這個帳號本來就看得到全部工具')">{{ roleLabel(u) }}</span>
            </label>
            <p v-if="!shownUsers.length" class="muted small pad">{{ onlyMembers ? tr('這個角色還沒有成員。') : tr('沒有符合的使用者。') }}</p>
          </div>
          <div class="panel-foot">
            <span class="muted small">{{ tr('成員設定好後，下一步是決定這個角色能用哪些工具。') }}</span>
            <button class="btn sm" @click="view = 'tools'">{{ tr('設定「{0}」的工具', role.name || tr('未命名角色')) }}</button>
          </div>
        </div>

        <!-- ② 工具權限 -->
        <div v-else-if="view === 'tools' && role" class="panel">
          <div class="section-head">
            <h3>{{ tr('「{0}」能用的工具', role.name || tr('未命名角色')) }}</h3>
            <span class="pill">{{ tr('{0} 個', toolCount(role)) }}</span>
            <span class="grow" />
            <input v-model="toolSearch" class="search" :placeholder="tr('搜尋工具或資料集')" />
            <select v-model="toolSource" class="source-pick">
              <option value="">{{ tr('全部資料來源') }}</option>
              <option v-for="s in sources" :key="s.id" :value="s.id">{{ s.name }}</option>
            </select>
            <button class="icon-btn" :title="tr('重新讀取各資料來源的工具清單')" :disabled="loading" @click="load(true)"><Icon name="refresh" :size="14" /></button>
          </div>
          <div v-if="shownIds.length > 1 && !toolFiltering" class="fold-all small">
            <a href="#" @click.prevent="fold.setAll(shownIds, fold.allClosed(shownIds))">{{ fold.allClosed(shownIds) ? tr('全部展開') : tr('全部收合') }}</a>
          </div>

          <div class="sources">
            <section v-for="s in shownSources" :key="s.id" class="source" :class="{ whole: wholeSource(s) }">
              <div class="source-head" :class="{ folded: !fold.isOpen(s.id, toolFiltering) }">
                <button class="fold-btn" :aria-expanded="fold.isOpen(s.id, toolFiltering)" :title="fold.isOpen(s.id, toolFiltering) ? tr('收合') : tr('展開')" @click="fold.toggle(s.id)">
                  <Icon :name="fold.isOpen(s.id, toolFiltering) ? 'chevronDown' : 'chevronRight'" :size="13" />
                  <Icon :name="sourceKindIcon(s.kind as DataSourceKind, s.id)" :size="16" />
                  <b>{{ s.name }}</b>
                </button>
                <span class="muted small">{{ wholeSource(s) ? tr('全部開放') : tr('已開放 {0} / {1}', grantedIn(s), s.tools.length) }}</span>
                <span class="grow" />
                <label class="switch" :title="tr('開放整個來源，之後新增的工具也會自動開放')">
                  <input type="checkbox" :checked="wholeSource(s)" @change="toggleWhole(s)" />
                  <span class="track"><span class="knob" /></span>
                  {{ tr('整個來源') }}
                </label>
              </div>
              <template v-if="fold.isOpen(s.id, toolFiltering)">
              <div v-if="s.loading" class="muted small tool-row"><span class="spinner sm" /> {{ tr('正在讀取工具清單…') }}</div>
              <div v-else-if="s.error && !s.tools.length" class="small tool-row bad">{{ tr('讀取工具清單失敗：{0}', s.error) }}</div>
              <label v-for="t in s.tools" :key="t.tool" class="tool-row" :class="{ on: hasTool(s, t.tool), locked: wholeSource(s) }">
                <input type="checkbox" :checked="hasTool(s, t.tool)" :disabled="wholeSource(s)" @change="toggleTool(s, t.tool)" />
                <Icon name="tool" :size="13" />
                <span class="tool-name">{{ t.datasets.length === 1 ? t.datasets[0] : t.tool }}</span>
                <span v-if="t.datasets.length > 1" class="muted small" :title="t.datasets.join('、')">{{ tr('{0} 個資料集', t.datasets.length) }}</span>
                <code v-if="!(t.datasets.length === 1 && t.datasets[0] === t.tool)" class="tool-id">{{ t.tool }}</code>
              </label>
              </template>
            </section>
            <p v-if="!shownSources.length" class="muted small pad">{{ sources.length ? tr('沒有符合的工具。') : tr('還沒有資料來源。系統管理員在「設定 → 資料來源」新增後，就能在這裡開放給角色。') }}</p>
          </div>

          <div v-if="missing.length" class="missing small">
            <b>{{ tr('已不存在的工具') }}</b>{{ tr('（資料來源被刪除或工具改名），可以移除：') }}
            <span v-for="(g, i) in missing" :key="g.source + (g.tool ?? '')" class="chip">{{ g.source }}{{ g.tool ? ' / ' + g.tool : tr('（整個來源）') }} <button :title="tr('移除')" @click="dropGrant(i)"><Icon name="close" :size="10" /></button></span>
          </div>
          <p class="muted small foot-note">{{ tr('分享給別人的報表，對方的角色沒有開放的工具，那些圖會顯示「沒有權限」。') }}<template v-if="builtIns.length">{{ tr('內建範例（{0}）所有人都能用，不需要設定。', builtIns.map(s => s.name).join('、')) }}</template></p>
        </div>

        <div v-else-if="roles.length" class="panel empty-state"><p>{{ tr('從左邊選一個角色。') }}</p></div>
      </div>
    </template>

    <!-- 有修改時固定在底部 -->
    <div v-if="dirty" class="savebar">
      <Icon name="info" :size="14" />
      <span>{{ tr('有未儲存的變更') }}</span>
      <span class="grow" />
      <button class="btn" :disabled="saving" @click="discard">{{ tr('復原') }}</button>
      <button class="btn primary" :disabled="saving" @click="save"><span v-if="saving" class="spinner sm light" /> {{ tr('儲存變更') }}</button>
    </div>

    <AccessImportDialog v-if="importing" @close="importing = false" @done="onImported" />
  </section>
</template>

<style scoped>
.access { max-width: 1200px; }
.access.has-bar { padding-bottom: 72px; }

.head h2 { margin: 0 0 6px; font-size: 22px; font-weight: 600; }
.head p { margin: 0 0 18px; color: var(--fg-2); line-height: 1.65; max-width: 760px; }

/* 兩個步驟：真的有先後順序，所以用編號 */
.steps { display: flex; align-items: center; gap: 0; margin-bottom: 16px; }
.steps button { display: flex; align-items: center; gap: 12px; padding: 12px 16px; border: 1px solid var(--line); background: #fff; cursor: pointer; font: inherit; text-align: left; min-width: 280px; border-radius: 6px; }
.steps button:hover { border-color: #C8C6C4; }
.steps button:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.steps button.on { border-color: var(--accent); box-shadow: inset 0 0 0 1px var(--accent); }
.steps .num { width: 28px; height: 28px; border-radius: 50%; display: grid; place-items: center; font-weight: 600; font-size: 13px; background: #EDEBE9; color: var(--fg-2); flex: none; }
.steps button.on .num { background: var(--accent); color: #fff; }
.steps .txt { display: flex; flex-direction: column; gap: 2px; }
.steps .txt b { font-size: 14px; }
.steps .txt small { color: var(--fg-2); font-size: 12px; }
.steps .badge { margin-left: auto; font-size: 12px; color: var(--fg-2); }
.steps .link { width: 28px; height: 1px; background: var(--line); }

.notice { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 9px 14px; margin-bottom: 14px; background: #FFF9E6; border-left: 3px solid #E6A700; font-size: 13px; }
.linkbtn { border: none; background: none; color: var(--accent); cursor: pointer; font: inherit; padding: 0; text-decoration: underline; }
.norole { flex-basis: 100%; background: #fff; border: 1px solid var(--line); max-height: 320px; overflow: auto; margin-top: 4px; }
.norole table { width: 100%; border-collapse: collapse; font-size: 13px; }
.norole th, .norole td { text-align: left; padding: 6px 10px; border-bottom: 1px solid #F3F2F1; white-space: nowrap; }
.norole th { background: #FAF9F8; font-weight: 600; position: sticky; top: 0; }

.workspace { display: grid; grid-template-columns: 240px 1fr; gap: 16px; align-items: start; }

/* 角色清單 */
.rolebar { background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 6px; position: sticky; top: 0; }
.rolebar-head { display: flex; align-items: center; gap: 2px; padding: 6px 8px 8px; font-size: 12px; color: var(--fg-2); font-weight: 600; }
.rolebar-head span { flex: 1; }
.role { width: 100%; display: flex; align-items: center; gap: 10px; padding: 8px; border: none; background: none; border-radius: 4px; cursor: pointer; font: inherit; text-align: left; position: relative; }
.role:hover { background: #F5F5F5; }
.role:focus-visible { outline: 2px solid var(--accent); outline-offset: -2px; }
.role.on { background: #EBF3FC; }
.role.on::before { content: ''; position: absolute; left: 0; top: 8px; bottom: 8px; width: 3px; border-radius: 2px; background: var(--accent); }
.role-name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-weight: 500; }
.role-meta { font-size: 12px; color: var(--fg-2); flex: none; }
.rolebar-empty { padding: 16px 8px; display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
.rolebar-empty p { margin: 0; color: var(--fg-2); font-size: 13px; }

.avatar { width: 28px; height: 28px; border-radius: 6px; display: grid; place-items: center; background: #EDEBE9; color: var(--fg-1); font-size: 13px; font-weight: 600; flex: none; }
.role.on .avatar { background: var(--accent); color: #fff; }
.avatar.sm { width: 26px; height: 26px; border-radius: 50%; font-size: 12px; }

.icon-btn { width: 28px; height: 28px; display: grid; place-items: center; border: 1px solid transparent; background: none; border-radius: 4px; cursor: pointer; color: var(--fg-2); }
.icon-btn:hover:not(:disabled) { background: #F3F2F1; color: var(--fg-1); }
.icon-btn:disabled { opacity: .4; cursor: default; }
.icon-btn.danger:hover:not(:disabled) { color: var(--danger); background: #FDF3F4; }

/* 右側面板 */
.panel { background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 18px 20px; min-width: 0; }
.role-form { display: grid; grid-template-columns: minmax(180px, 1fr) 2fr auto; gap: 12px; align-items: end; padding-bottom: 18px; border-bottom: 1px solid #F3F2F1; margin-bottom: 16px; }
.field { display: flex; flex-direction: column; gap: 5px; }
.field span { font-size: 12px; color: var(--fg-2); }

.section-head { display: flex; align-items: center; gap: 8px; margin-bottom: 12px; flex-wrap: wrap; }
.section-head h3 { margin: 0; font-size: 15px; font-weight: 600; }
.grow { flex: 1; }
.search { width: 240px; }
.source-pick { width: auto; max-width: 200px; }
.pill { font-size: 12px; background: #F3F2F1; color: var(--fg-2); padding: 1px 8px; border-radius: 10px; }
.pill.soft { background: #F1ECFA; color: #5B3BA8; font-size: 11px; }
.toggle { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; color: var(--fg-2); cursor: pointer; }

/* 成員：一人一格，勾選後整格變色 */
.people { display: grid; grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); gap: 8px; max-height: 460px; overflow: auto; padding: 2px; }
.person { display: flex; align-items: center; gap: 10px; padding: 8px 10px; border: 1px solid var(--line); border-radius: 6px; cursor: pointer; min-width: 0; }
.person:hover { border-color: #C8C6C4; }
.person:focus-within { outline: 2px solid var(--accent); outline-offset: 1px; }
.person.on { border-color: #8CBDEB; background: #F3F9FF; }
.person.on .avatar { background: var(--accent); color: #fff; }
.person.all { opacity: .7; }
.person input { margin: 0; }
.who { display: flex; flex-direction: column; min-width: 0; flex: 1; }
.who b { font-weight: 500; font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.who small { font-size: 12px; color: var(--fg-2); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.panel-foot { display: flex; align-items: center; gap: 12px; justify-content: space-between; margin-top: 16px; padding-top: 14px; border-top: 1px solid #F3F2F1; }

/* 工具：每個資料來源一區 */
.sources { display: flex; flex-direction: column; gap: 10px; max-height: 560px; overflow: auto; }
.source { border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.source.whole { border-color: #8CBDEB; }
.source-head { display: flex; align-items: center; gap: 8px; padding: 10px 12px; background: #FAF9F8; border-bottom: 1px solid var(--line); }
.source-head :deep(svg) { color: var(--fg-2); }
.source-head.folded { border-bottom: none; }
.fold-btn { display: inline-flex; align-items: center; gap: 8px; border: none; background: none; font: inherit; color: inherit; cursor: pointer; padding: 2px 4px; margin-left: -4px; border-radius: 4px; min-width: 0; text-align: left; }
.fold-btn:hover { background: #F0EFEE; }
.fold-btn:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; }
.fold-btn b { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.fold-all { text-align: right; margin: -4px 0 6px; }
.tool-row { display: flex; align-items: center; gap: 10px; padding: 8px 12px 8px 14px; border-bottom: 1px solid #F3F2F1; cursor: pointer; font-size: 13px; }
.tool-row:last-child { border-bottom: none; }
.tool-row:hover { background: #FAFAFA; }
.tool-row.on { background: #F3F9FF; }
.tool-row.locked { cursor: default; }
.tool-row :deep(svg) { color: var(--fg-3); flex: none; }
.tool-row.on :deep(svg) { color: var(--accent); }
.tool-name { font-weight: 500; }
.tool-id { margin-left: auto; font-size: 12px; color: var(--fg-3); background: none; }
.bad { color: var(--danger); }

.switch { display: inline-flex; align-items: center; gap: 8px; font-size: 12px; color: var(--fg-2); cursor: pointer; user-select: none; }
.switch input { position: absolute; opacity: 0; width: 0; height: 0; }
.switch .track { width: 32px; height: 18px; border-radius: 9px; background: #C8C6C4; position: relative; transition: background .15s; }
.switch .knob { position: absolute; top: 2px; left: 2px; width: 14px; height: 14px; border-radius: 50%; background: #fff; transition: transform .15s; }
.switch input:checked + .track { background: var(--accent); }
.switch input:checked + .track .knob { transform: translateX(14px); }
.switch input:focus-visible + .track { outline: 2px solid var(--accent); outline-offset: 2px; }

.missing { margin-top: 12px; background: #FDF3F4; border: 1px solid #F1C5CA; border-radius: 6px; padding: 8px 12px; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.chip { display: inline-flex; gap: 4px; align-items: center; background: #fff; border: 1px solid var(--line); padding: 1px 6px; border-radius: 10px; }
.chip button { border: none; background: none; cursor: pointer; padding: 0; display: inline-flex; }
.foot-note { margin: 14px 0 0; line-height: 1.6; }

.empty-state { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 48px 20px; text-align: center; color: var(--fg-2); background: #fff; border: 1px dashed var(--line); border-radius: 6px; }
.empty-state p { margin: 0; }
.pad { padding: 8px; }
.mono { font-family: ui-monospace, monospace; }

/* 儲存列：有修改時固定在畫面底部 */
.savebar { position: fixed; left: 64px; right: 0; bottom: 0; z-index: 20; display: flex; align-items: center; gap: 10px; padding: 12px 32px; background: #fff; border-top: 1px solid var(--line); box-shadow: 0 -4px 12px rgba(0, 0, 0, .06); font-size: 13px; }
.savebar :deep(svg) { color: var(--accent); }

@media (max-width: 900px) {
  .workspace { grid-template-columns: 1fr; }
  .rolebar { position: static; }
  .steps { flex-direction: column; align-items: stretch; }
  .steps .link { display: none; }
  .steps button { min-width: 0; }
  .role-form { grid-template-columns: 1fr; }
  .search { width: 100%; }
  .savebar { left: 0; padding: 12px 16px; }
}
@media (prefers-reduced-motion: reduce) {
  .switch .track, .switch .knob { transition: none; }
}
</style>
