<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { api, errorMessage } from '@/api/client'
import type { MigrationRecord, MigrationUpdate } from '@/api/migration'
import Icon from '@/components/common/Icon.vue'
import MigrationTables from './MigrationTables.vue'
import MigrationCalcs from './MigrationCalcs.vue'
import MigrationModelPicker from './MigrationModelPicker.vue'
import MigrationPagePreview from './MigrationPagePreview.vue'
import { imageToDataUrl } from '@/utils/image'
import { connectionLabel, issueKindLabel, statusLabel } from './labels'
import { useAppStore } from '@/stores/app'

const props = defineProps<{ id: string }>()
const emit = defineEmits<{ close: [] }>()
const router = useRouter()
const app = useAppStore()

const record = ref<MigrationRecord>()
const error = ref<string>()
const saving = ref(false)

const steps = computed(() => [
  { n: 1, label: tr('上傳工作簿') },
  { n: 2, label: tr('檢視內容') },
  { n: 3, label: tr('對應資料表') },
  { n: 4, label: tr('計算欄位') },
  { n: 5, label: tr('選擇儀表板') },
  { n: 6, label: tr('產生報表') },
])
const step = ref(2)

async function load() {
  error.value = undefined
  try {
    record.value = await api.migration(props.id)
    step.value = Math.max(2, record.value.step)
    title.value = record.value.reportTitle ?? (record.value.isSample ? tr('{0}（範例練習）', record.value.workbookName) : record.value.workbookName)
  } catch (e) {
    error.value = errorMessage(e)
  }
}
onMounted(() => { void load(); if (!app.catalog) void app.loadCatalog() })
watch(() => props.id, load)

/** 存檔（每一步的修改都馬上存，離開再回來可以接著做） */
async function save(body: MigrationUpdate) {
  if (!record.value) return
  saving.value = true
  try {
    record.value = await api.updateMigration(record.value.id, body)
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    saving.value = false
  }
}

function goto(n: number) {
  if (n < 2 || n > 6) return
  step.value = n
  if (record.value && n > record.value.step) void save({ step: n })
}

const m = computed(() => record.value?.manifest)
const calcCount = computed(() => m.value?.datasources.reduce((s, d) => s + d.calcs.length, 0) ?? 0)
const tableCount = computed(() => m.value?.datasources.reduce((s, d) => s + d.tables.length, 0) ?? 0)
const unmapped = computed(() => record.value?.tables.filter(t => !t.source).length ?? 0)
const pendingCalcs = computed(() => record.value?.calcs.filter(c => c.status === 'needsAi').length ?? 0)
const unconfirmed = computed(() => record.value?.calcs.filter(c => c.status === 'ai' && !c.confirmed).length ?? 0)

// ── 儀表板 ──
const dashboards = computed(() => m.value?.dashboards ?? [])
const sheetsOf = (name: string) => dashboards.value.find(d => d.name === name)?.zones.filter(z => z.type === 'worksheet' && z.name).map(z => z.name!) ?? []
const onAnyDashboard = computed(() => new Set(dashboards.value.filter(d => !d.isStory).flatMap(d => sheetsOf(d.name))))
const looseSheets = computed(() => m.value?.worksheets.filter(w => !onAnyDashboard.value.has(w.name)) ?? [])
function toggleDashboard(name: string, on: boolean) {
  if (!record.value) return
  const set = new Set(record.value.dashboards)
  if (on) set.add(name)
  else set.delete(name)
  void save({ dashboards: dashboards.value.filter(d => set.has(d.name)).map(d => d.name) })
}
const sizeLabel = (w?: number | null, h?: number | null) => w && h ? `${w} × ${h}` : tr('自動大小')

// ── 原儀表板截圖：並排比對、請 AI 依截圖調整版面 ──
const shotInput = ref<HTMLInputElement>()
const shotTarget = ref(-1)
const shotBusy = ref(-1)
const hasShot = (name: string) => record.value?.screenshots.includes(name) ?? false
const shotUrl = (i: number) => record.value ? api.migrationScreenshotUrl(record.value.id, i, record.value.updatedAt) : ''
function pickShot(i: number) {
  shotTarget.value = i
  shotInput.value?.click()
}
async function uploadShot(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || !record.value || shotTarget.value < 0) return
  shotBusy.value = shotTarget.value
  try {
    record.value = await api.saveMigrationScreenshot(record.value.id, shotTarget.value, await imageToDataUrl(file))
  } catch (err) {
    app.notify('error', errorMessage(err))
  } finally {
    shotBusy.value = -1
  }
}
async function removeShot(i: number) {
  if (!record.value) return
  shotBusy.value = i
  try {
    record.value = await api.deleteMigrationScreenshot(record.value.id, i)
  } catch (err) {
    app.notify('error', errorMessage(err))
  } finally {
    shotBusy.value = -1
  }
}

// 逐頁比對：左邊截圖、右邊新報表的這一頁（嵌入畫面）
const comparePages = computed(() => dashboards.value
  .map((d, i) => ({ d, i, pageId: record.value?.pageIds[d.name] }))
  .filter((x): x is { d: typeof x.d; i: number; pageId: string } => !!x.pageId))
const cmpIndex = ref(-1)
const cmp = computed(() => comparePages.value.find(x => x.i === cmpIndex.value) ?? comparePages.value[0])
const frameKey = ref(0)
// 這一頁的調整說明：切換頁籤時帶出上次輸入的
const instruction = ref('')
watch(() => cmp.value?.pageId, id => { instruction.value = (id && record.value?.layoutInstructions[id]) || '' }, { immediate: true })
const adjusting = ref(false)
const hasModel = ref(true)
async function adjustLayout() {
  if (!record.value || !cmp.value) return
  adjusting.value = true
  try {
    const r = await api.adjustMigrationLayout(record.value.id, cmp.value.i, instruction.value)
    record.value = r.record
    frameKey.value++
    app.notify('success', r.changed ? tr('已調整「{0}」的版面。', cmp.value.d.name) : tr('沒有需要調整的地方。'))
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    adjusting.value = false
  }
}
async function undoLayout() {
  if (!record.value || !cmp.value) return
  try {
    record.value = await api.undoMigrationLayout(record.value.id, cmp.value.i)
    frameKey.value++
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}

// ── 產生報表 ──
const title = ref('')
const generating = ref(false)
const todo = computed(() => record.value?.issues.filter(i => i.severity === 'todo') ?? [])
const check = computed(() => record.value?.issues.filter(i => i.severity === 'check') ?? [])

async function generate() {
  if (!record.value) return
  if (record.value.reportId && !confirm(tr('重新產生會覆蓋報表「{0}」：在報表裡用 Copilot 或手動做的修改、AI 調整的版面都會不見。確定嗎？', record.value.reportTitle ?? ''))) return
  generating.value = true
  try {
    const r = await api.generateMigration(record.value.id, record.value.reportId ? (record.value.reportTitle ?? title.value) : title.value)
    record.value = r.record
    void app.loadReports()
    app.notify('success', tr('已產生報表「{0}」。', r.record.reportTitle ?? ''))
  } catch (e) {
    app.notify('error', errorMessage(e))
  } finally {
    generating.value = false
  }
}

async function complete() {
  if (!record.value) return
  try {
    record.value = await api.completeMigration(record.value.id)
  } catch (e) {
    app.notify('error', errorMessage(e))
  }
}
</script>

<template>
  <section class="wizard">
    <div class="top">
      <button class="btn-icon" :title="tr('回到轉移紀錄')" @click="emit('close')"><Icon name="left" :size="18" /></button>
      <div class="ttl">
        <h2>{{ record?.workbookName ?? tr('轉移報表') }}</h2>
        <span v-if="record" class="muted small">{{ record.fileName }} · <span class="status" :class="record.status">{{ statusLabel(record.status) }}</span><template v-if="record.isSample"> · <span class="status sample">{{ tr('範例練習') }}</span></template></span>
      </div>
      <span v-if="saving" class="muted small"><span class="spinner sm" /> {{ tr('儲存中…') }}</span>
      <!-- 這次轉移用的 AI 模型：一開始就決定，計算欄位與版面調整都用它 -->
      <MigrationModelPicker v-if="record" :disabled="adjusting" @ready="ok => hasModel = ok" />
    </div>

    <div v-if="error" class="error-box">{{ error }}</div>
    <div v-else-if="!record" class="muted"><span class="spinner sm" /> {{ tr('讀取中…') }}</div>
    <template v-else>
      <ol class="stepper">
        <li v-for="s in steps" :key="s.n" :class="{ on: s.n === step, done: s.n < step || s.n === 1 }">
          <button :disabled="s.n === 1" @click="goto(s.n)">
            <span class="num"><Icon v-if="s.n < step || s.n === 1" name="check" :size="12" /><template v-else>{{ s.n }}</template></span>
            <span class="lbl">{{ s.label }}</span>
          </button>
        </li>
      </ol>

      <div v-if="record.isSample" class="note sample-note"><Icon name="info" /> <span>{{ tr('這是用內建測試工作簿建立的練習：資料表已經對應到內建的「範例：Tableau 轉移練習」資料，可以直接一路走到產生報表。正式轉移時請上傳自己的工作簿，並對應到公司的資料來源。') }}</span></div>

      <!-- 2. 檢視內容 -->
      <div v-if="step === 2" class="card">
        <h3>{{ tr('工作簿內容') }}</h3>
        <p class="muted">{{ tr('系統讀出了工作簿的結構。下一步要把每張資料表對應到 FusionBI 的資料集，新報表才會每天查到最新的資料。') }}</p>
        <div class="stats">
          <div><b>{{ m!.datasources.length }}</b><span>{{ tr('資料來源') }}</span></div>
          <div><b>{{ tableCount }}</b><span>{{ tr('資料表') }}</span></div>
          <div><b>{{ calcCount }}</b><span>{{ tr('計算欄位') }}</span></div>
          <div><b>{{ m!.parameters.length }}</b><span>{{ tr('參數') }}</span></div>
          <div><b>{{ m!.worksheets.length }}</b><span>{{ tr('工作表') }}</span></div>
          <div><b>{{ dashboards.filter(d => !d.isStory).length }}</b><span>{{ tr('儀表板') }}</span></div>
        </div>
        <div v-for="n in m!.notes" :key="n" class="note"><Icon name="info" /> {{ n }}</div>

        <h4>{{ tr('資料來源') }}</h4>
        <div v-for="ds in m!.datasources" :key="ds.name" class="ds">
          <div class="ds-head">
            <b>{{ ds.caption }}</b>
            <span class="muted small">{{ connectionLabel(ds.connectionClass) }}<template v-if="ds.server"> · {{ ds.server }}</template><template v-if="ds.database"> / {{ ds.database }}</template></span>
          </div>
          <div class="muted small">
            {{ tr('資料表：{0}', ds.tables.map(t => t.customSql ? tr('自訂 SQL') : (t.table ?? t.id)).join('、')) }}
            <template v-if="ds.joins.length"> · {{ tr('{0} 個關聯', ds.joins.length) }}</template>
            · {{ tr('{0} 個欄位、{1} 個計算欄位', ds.fields.length, ds.calcs.length) }}
          </div>
          <div v-if="ds.filters.length" class="muted small warn">{{ tr('資料來源篩選：{0}（不會轉移）', ds.filters.join('、')) }}</div>
        </div>

        <h4>{{ tr('儀表板') }}</h4>
        <ul class="plain">
          <li v-for="d in dashboards" :key="d.name">
            <b>{{ d.name }}</b>
            <span v-if="d.isStory" class="muted small"> · {{ tr('故事，{0} 個故事點（不會轉移）', d.storyPoints.length) }}</span>
            <span v-else class="muted small"> · {{ sizeLabel(d.width, d.height) }} · {{ sheetsOf(d.name).join('、') }}</span>
          </li>
        </ul>
        <template v-if="m!.parameters.length">
          <h4>{{ tr('參數') }}</h4>
          <ul class="plain">
            <li v-for="p in m!.parameters" :key="p.name">{{ p.caption }} <span class="muted small">{{ p.dataType }}<template v-if="p.value"> · {{ tr('預設 {0}', p.value) }}</template></span></li>
          </ul>
        </template>
        <div class="nav"><span /><button class="btn primary" @click="goto(3)">{{ tr('下一步：對應資料表') }} <Icon name="right" /></button></div>
      </div>

      <!-- 3. 對應資料表 -->
      <div v-else-if="step === 3" class="card">
        <MigrationTables :record="record" @save="save" @update:record="r => record = r" />
        <div class="nav">
          <button class="btn" @click="goto(2)"><Icon name="left" /> {{ tr('上一步') }}</button>
          <span v-if="unmapped" class="muted small">{{ tr('還有 {0} 張資料表沒有對應', unmapped) }}</span>
          <button class="btn primary" @click="goto(4)">{{ tr('下一步：計算欄位') }} <Icon name="right" /></button>
        </div>
      </div>

      <!-- 4. 計算欄位 -->
      <div v-else-if="step === 4" class="card">
        <MigrationCalcs :record="record" :has-model="hasModel" @save="save" @update:record="r => record = r" />
        <div class="nav">
          <button class="btn" @click="goto(3)"><Icon name="left" /> {{ tr('上一步') }}</button>
          <span class="muted small">
            <template v-if="pendingCalcs">{{ tr('還有 {0} 個計算欄位沒有轉換', pendingCalcs) }}</template>
            <template v-if="pendingCalcs && unconfirmed"> · </template>
            <template v-if="unconfirmed">{{ tr('{0} 個 AI 轉換還沒確認', unconfirmed) }}</template>
          </span>
          <button class="btn primary" @click="goto(5)">{{ tr('下一步：選擇儀表板') }} <Icon name="right" /></button>
        </div>
      </div>

      <!-- 5. 選擇儀表板 -->
      <div v-else-if="step === 5" class="card">
        <h3>{{ tr('選擇儀表板') }}</h3>
        <p class="muted">{{ tr('每個儀表板會變成報表的一頁，版面依原本的位置排成 12 欄格線。故事（Story）不會轉移。') }}</p>
        <div v-for="d in dashboards" :key="d.name" class="dash" :class="{ disabled: d.isStory }">
          <label class="pick">
            <input type="checkbox" :checked="record.dashboards.includes(d.name)" :disabled="d.isStory" @change="toggleDashboard(d.name, ($event.target as HTMLInputElement).checked)" />
            <div>
              <b>{{ d.name }}</b>
              <div v-if="d.isStory" class="muted small">{{ tr('故事不會轉移：可以把每個故事點改成報表的一頁。') }}</div>
              <div v-else class="muted small">{{ sizeLabel(d.width, d.height) }} · {{ tr('{0} 張工作表：{1}', sheetsOf(d.name).length, sheetsOf(d.name).join('、')) }}</div>
            </div>
          </label>
        </div>
        <label v-if="looseSheets.length" class="dash">
          <input type="checkbox" :checked="record.includeLooseSheets" @change="save({ includeLooseSheets: ($event.target as HTMLInputElement).checked })" />
          <div>
            <b>{{ tr('沒有放在儀表板的工作表') }}</b>
            <div class="muted small">{{ tr('另外放成一頁「其他工作表」：{0}', looseSheets.map(w => w.name).join('、')) }}</div>
          </div>
        </label>
        <div class="nav">
          <button class="btn" @click="goto(4)"><Icon name="left" /> {{ tr('上一步') }}</button>
          <span />
          <button class="btn primary" :disabled="!record.dashboards.length && !record.includeLooseSheets" @click="goto(6)">{{ tr('下一步：產生報表') }} <Icon name="right" /></button>
        </div>
      </div>

      <!-- 6. 產生報表 -->
      <div v-else class="card">
        <h3>{{ tr('產生報表') }}</h3>
        <p class="muted">{{ tr('系統會照前面的設定產生第一版報表，建在你的名下；細節請打開報表用 Copilot 或手動修改，之後可以用「分享」給其他人看或編輯。') }}</p>
        <div v-if="!record.reportId" class="gen">
          <label class="field">{{ tr('報表名稱') }}<input v-model="title" maxlength="100" /></label>
          <button class="btn primary" :disabled="generating || !title.trim()" @click="generate">
            <span v-if="generating" class="spinner sm light" /><Icon v-else name="sparkle" /> {{ tr('產生報表') }}
          </button>
        </div>
        <div v-else-if="record.settingsChanged" class="note changed">
          <Icon name="info" />
          <span class="grow">{{ tr('產生報表之後，前面的設定（資料表對應、計算欄位或儀表板）改過了。要反映到報表，需要依新設定重新產生。') }}</span>
          <button class="btn sm" :disabled="generating" @click="generate"><span v-if="generating" class="spinner sm" /><Icon v-else name="refresh" /> {{ tr('依新設定重新產生') }}</button>
        </div>
        <div v-if="!record.reportId && (unmapped || pendingCalcs)" class="note"><Icon name="warning" />
          <span v-if="unmapped">{{ tr('還有 {0} 張資料表沒有對應。', unmapped) }}</span>
          <span v-if="pendingCalcs">{{ tr('還有 {0} 個計算欄位沒有轉換，用到它們的圖表不會轉過來。', pendingCalcs) }}</span>
        </div>

        <template v-if="record.reportId">
          <div class="done-box">
            <Icon name="check" :size="18" />
            <div>
              <b>{{ tr('已產生「{0}」', record.reportTitle ?? '') }}</b>
              <div class="muted small">{{ tr('這是第一版：請和原本的 Tableau 儀表板比對數字與圖表，細節在報表裡修改。') }}</div>
            </div>
            <button class="btn primary" @click="router.push({ name: 'report', params: { id: record.reportId } })"><Icon name="edit" /> {{ tr('開啟報表開始修改') }}</button>
          </div>

          <template v-if="comparePages.length && cmp">
            <h4>{{ tr('逐頁比對') }}</h4>
            <p class="muted small cmp-hint">{{ tr('左邊放原本的儀表板截圖（選填），右邊是新報表的這一頁。可以請 AI 依截圖、或依你寫的說明調整排列、寬高、圖表類型與標題，調整後可以還原；換資料欄位、顏色這類細節，請開啟報表用 Copilot 或手動修改。') }}</p>
            <input ref="shotInput" type="file" accept="image/*" hidden @change="uploadShot" />
            <div class="cmp-tabs" role="tablist">
              <button v-for="x in comparePages" :key="x.i" role="tab" :class="{ on: x.i === cmp.i }" @click="cmpIndex = x.i">
                {{ x.d.name }}<Icon v-if="hasShot(x.d.name)" name="image" :size="12" />
              </button>
            </div>
            <div class="ask">
              <textarea v-model="instruction" rows="2" maxlength="2000" :disabled="adjusting"
                :placeholder="tr('想怎麼調整這一頁？（選填）例如：KPI 放最上面一列、兩張圖並排、第一張改成直條圖、標題改成英文')" />
              <div class="cmp-bar">
                <button class="btn primary" :disabled="adjusting || !hasModel || (!hasShot(cmp.d.name) && !instruction.trim())"
                  :title="hasShot(cmp.d.name) || instruction.trim() ? '' : tr('請上傳截圖，或寫下想怎麼調整這一頁')" @click="adjustLayout">
                  <span v-if="adjusting" class="spinner sm light" /><Icon v-else name="sparkle" />
                  {{ hasShot(cmp.d.name) && instruction.trim() ? tr('依截圖和說明調整') : hasShot(cmp.d.name) ? tr('依截圖調整版面') : tr('依說明調整版面') }}
                </button>
                <button v-if="record.layoutBackups[cmp.pageId]" class="btn" :disabled="adjusting" @click="undoLayout"><Icon name="undo" /> {{ tr('還原調整') }}</button>
                <span class="grow" />
                <button class="btn" @click="router.push({ name: 'report', params: { id: record.reportId }, query: { page: cmp.pageId } })"><Icon name="edit" /> {{ tr('編輯這一頁') }}</button>
              </div>
            </div>
            <div v-if="record.layoutNotes[cmp.pageId]" class="note"><Icon name="sparkle" /> <span>{{ record.layoutNotes[cmp.pageId] }}</span></div>
            <div class="cmp">
              <div class="side">
                <div class="cap muted small">
                  <span>{{ tr('原本的 Tableau 儀表板') }}</span>
                  <span v-if="hasShot(cmp.d.name)" class="cap-actions">
                    <span v-if="shotBusy === cmp.i" class="spinner sm" />
                    <button class="linkish" :disabled="shotBusy >= 0" @click="pickShot(cmp.i)">{{ tr('更換截圖') }}</button>
                    <button class="linkish" :disabled="shotBusy >= 0" @click="removeShot(cmp.i)">{{ tr('移除') }}</button>
                  </span>
                </div>
                <img v-if="hasShot(cmp.d.name)" :src="shotUrl(cmp.i)" :alt="tr('「{0}」的截圖', cmp.d.name)" />
                <div v-else class="no-shot muted small">
                  <span>{{ tr('上傳原本儀表板的截圖，方便比對，也可以讓 AI 照著調整版面。') }}</span>
                  <span>{{ tr('截圖會送給你選的 AI 模型。') }}</span>
                  <button class="btn sm" :disabled="shotBusy >= 0" @click="pickShot(cmp.i)"><span v-if="shotBusy === cmp.i" class="spinner sm" /><Icon v-else name="upload" /> {{ tr('上傳截圖') }}</button>
                </div>
              </div>
              <div class="side">
                <div class="cap muted small"><span>{{ tr('新報表') }}</span></div>
                <MigrationPagePreview :report-id="record.reportId" :page-id="cmp.pageId" :reload-key="frameKey" />
              </div>
            </div>
          </template>

          <template v-if="todo.length">
            <h4>{{ tr('沒有轉過來、需要另外處理（{0}）', todo.length) }}</h4>
            <div v-for="(i, k) in todo" :key="'t' + k" class="issue todo">
              <span class="kind">{{ issueKindLabel(i.kind) }}</span><b>{{ i.item }}</b><span>{{ i.detail }}</span>
            </div>
          </template>
          <template v-if="check.length">
            <h4>{{ tr('已經轉過來，請確認（{0}）', check.length) }}</h4>
            <div v-for="(i, k) in check" :key="'c' + k" class="issue check">
              <span class="kind">{{ issueKindLabel(i.kind) }}</span><b>{{ i.item }}</b><span>{{ i.detail }}</span>
            </div>
          </template>
          <div v-if="record.status !== 'done'" class="complete">
            <span class="muted small">{{ tr('比對完、處理好上面的項目後，把這筆轉移標記為完成。') }}</span>
            <button class="btn" @click="complete"><Icon name="check" /> {{ tr('標記為完成') }}</button>
          </div>
        </template>
        <div class="nav">
          <button class="btn" @click="goto(5)"><Icon name="left" /> {{ tr('上一步') }}</button>
          <span />
          <button class="btn" @click="emit('close')">{{ tr('回到轉移紀錄') }}</button>
        </div>
      </div>
    </template>
  </section>
</template>

<style scoped>
.wizard { max-width: 1100px; margin: 0 auto; }
.top { display: flex; align-items: center; gap: 10px; margin-bottom: 14px; flex-wrap: wrap; }
.ttl { flex: 1; min-width: 0; }
.ttl h2 { margin: 0; font-size: 20px; }
.status { font-size: 12px; padding: 0 8px; border-radius: 8px; background: #F3F2F1; color: var(--fg-2); }
.status.review { background: #FFF4CE; color: #835B00; }
.status.done { background: #DFF6DD; color: #107C10; }
.status.sample { background: #EBF3FC; color: #0F6CBD; }
.note.sample-note { margin: 0 0 12px; flex-wrap: nowrap; align-items: center; }

.stepper { display: flex; list-style: none; padding: 0; margin: 0 0 14px; gap: 4px; }
.stepper li { flex: 1; min-width: 0; }
.stepper button { width: 100%; display: flex; align-items: center; gap: 8px; border: none; background: none; padding: 8px 6px; border-bottom: 3px solid var(--line); cursor: pointer; color: var(--fg-2); font: inherit; text-align: left; }
.stepper button:disabled { cursor: default; }
.stepper li.done button { border-bottom-color: #8A8886; color: var(--fg-1); }
.stepper li.on button { border-bottom-color: var(--accent); color: var(--fg-1); font-weight: 600; }
.num { width: 22px; height: 22px; border-radius: 50%; display: grid; place-items: center; font-size: 12px; background: #F3F2F1; flex: none; }
.stepper li.done .num { background: #252423; color: #fff; }
.stepper li.on .num { background: var(--accent); color: #fff; }
.lbl { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

.card { background: #fff; border: 1px solid var(--line); border-radius: 6px; padding: 18px 20px; }
.card h3 { margin: 0 0 6px; }
.card h4 { margin: 18px 0 8px; font-size: 14px; }
.card > p { margin: 0 0 12px; line-height: 1.6; }
.stats { display: grid; grid-template-columns: repeat(6, 1fr); gap: 8px; margin: 12px 0; }
.stats div { border: 1px solid var(--line); border-radius: 6px; padding: 10px 12px; display: flex; flex-direction: column; gap: 2px; }
.stats b { font-size: 22px; font-variant-numeric: tabular-nums; }
.stats span { font-size: 12px; color: var(--fg-2); }
.note { display: flex; gap: 8px; align-items: flex-start; background: #F3F2F1; border-radius: 4px; padding: 8px 10px; margin-top: 8px; line-height: 1.5; font-size: 13px; flex-wrap: wrap; }
.ds { border-left: 3px solid var(--line); padding: 4px 0 4px 10px; margin-bottom: 8px; display: flex; flex-direction: column; gap: 2px; }
.ds-head { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; }
.warn { color: #835B00; }
.plain { margin: 0; padding-left: 18px; line-height: 1.8; }
.nav { display: flex; justify-content: space-between; align-items: center; gap: 10px; margin-top: 20px; padding-top: 14px; border-top: 1px solid var(--line); }
.dash { display: flex; gap: 14px; align-items: center; padding: 10px 12px; border: 1px solid var(--line); border-radius: 6px; margin-bottom: 8px; }
.dash .pick { display: flex; gap: 10px; align-items: flex-start; flex: 1; min-width: 0; cursor: pointer; }
.dash .pick input { margin-top: 3px; }
.dash.disabled { opacity: 0.7; }
.dash.disabled .pick { cursor: default; }
.ask { display: flex; flex-direction: column; gap: 8px; }
.ask textarea { width: 100%; }
.cap { display: flex; justify-content: space-between; align-items: center; gap: 8px; }
.cap-actions { display: inline-flex; gap: 10px; align-items: center; }
.linkish { border: none; background: none; color: var(--accent); cursor: pointer; padding: 0; font: inherit; }
.linkish:disabled { color: var(--fg-3); cursor: default; }
.note.changed { background: #EBF3FC; align-items: center; flex-wrap: nowrap; }
.note .grow { flex: 1; }
.cmp-hint { margin: 0 0 8px; line-height: 1.5; }
.cmp-tabs { display: flex; gap: 2px; border-bottom: 1px solid var(--line); margin-bottom: 10px; overflow-x: auto; }
.cmp-tabs button { border: none; background: none; padding: 7px 12px; font: inherit; cursor: pointer; color: var(--fg-2); border-bottom: 2px solid transparent; margin-bottom: -1px; display: inline-flex; gap: 5px; align-items: center; white-space: nowrap; }
.cmp-tabs button.on { color: var(--fg-1); font-weight: 600; border-bottom-color: var(--accent); }
.cmp-bar { display: flex; gap: 8px; align-items: flex-end; flex-wrap: wrap; }
.cmp-bar .grow { flex: 1; }
.cmp { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 10px; }
.cmp .side { display: flex; flex-direction: column; gap: 4px; min-width: 0; }
.cmp img { width: 100%; border: 1px solid var(--line); border-radius: 4px; }
.no-shot { display: flex; flex-direction: column; gap: 8px; align-items: center; justify-content: center; text-align: center; padding: 16px; border: 1px dashed var(--line); border-radius: 4px; min-height: 240px; line-height: 1.5; }
.gen { display: flex; gap: 10px; align-items: flex-end; flex-wrap: wrap; }
.gen .field { display: flex; flex-direction: column; gap: 4px; font-size: 12px; color: var(--fg-2); flex: 1; max-width: 420px; }
.done-box { display: flex; gap: 12px; align-items: center; background: #DFF6DD; color: #0E700E; border-radius: 6px; padding: 12px 14px; margin-top: 16px; }
.done-box > div { flex: 1; }
.done-box b { color: var(--fg-1); }
.issue { display: grid; grid-template-columns: 76px minmax(120px, 220px) 1fr; gap: 10px; padding: 7px 10px; border-bottom: 1px solid #F3F2F1; font-size: 13px; line-height: 1.5; align-items: baseline; }
.issue .kind { font-size: 12px; color: var(--fg-2); }
.issue.todo { border-left: 3px solid #C19C00; }
.issue.check { border-left: 3px solid #8A8886; }
.complete { display: flex; justify-content: space-between; align-items: center; gap: 10px; margin-top: 14px; }
.error-box { background: #FDE7E9; color: #A4262C; border-radius: 4px; padding: 10px 12px; }
@media (max-width: 900px) {
  .stats { grid-template-columns: repeat(3, 1fr); }
  .lbl { display: none; }
  .stepper li.on .lbl { display: inline; }
  .stepper li.on { flex: 3; }
}
@media (max-width: 900px) {
  .cmp { grid-template-columns: 1fr; }
}
@media (max-width: 600px) {
  .card { padding: 14px; }
  .dash { flex-direction: column; align-items: stretch; }
  .issue { grid-template-columns: 1fr; gap: 2px; }
  .nav { flex-wrap: wrap; }
  .complete { flex-direction: column; align-items: stretch; }
}
</style>
