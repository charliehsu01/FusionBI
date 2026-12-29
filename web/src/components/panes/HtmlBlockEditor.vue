<script lang="ts">
const appliedTemplates = new Map<string, { name: string; html: string }>()
</script>

<script setup lang="ts">
import { tr } from '@/i18n'
import { computed, defineAsyncComponent, onBeforeUnmount, ref, watch } from 'vue'
import { DEFAULT_HTML, useReportStore } from '@/stores/report'
import { useAppStore } from '@/stores/app'
import Icon from '@/components/common/Icon.vue'
import HtmlVisual from '@/components/visuals/HtmlVisual.vue'
import HtmlCopilotBar from './HtmlCopilotBar.vue'
import { api, errorMessage } from '@/api/client'
import type { WidgetSpec } from '@/api/types'

/** HTML 區塊的範本編輯器：樣板、插入欄位、語法說明，修改時即時預覽（不重新查詢資料） */
const props = defineProps<{ widget: WidgetSpec }>()
/** 每個 HTML 區塊最後套用的樣板（換頁面、換選取時仍記得） */
const applied = appliedTemplates
const report = useReportStore()
// 程式碼編輯器（行號、語法上色）比較大，用到時才載入
const CodeEditor = defineAsyncComponent(() => import('@/components/common/CodeEditor.vue'))
type EditorApi = { insert: (text: string) => void }
const bigEditor = ref<EditorApi>()
const aiReady = computed(() => !!useAppStore().status?.llm.configured)
/** 放大編輯：左邊程式碼、右邊即時預覽 */
const expanded = ref(false)
const warnings = ref<string[]>([])
const previewError = ref<string>()

const result = computed(() => report.results[props.widget.id])
const columns = computed(() => result.value?.columns ?? [])
const textCol = computed(() => columns.value.find(c => c.type !== 'number')?.name ?? columns.value[0]?.name ?? tr('名稱'))
const numCols = computed(() => columns.value.filter(c => c.type === 'number').map(c => c.name))
const numCol = computed(() => numCols.value.find(n => !/(^|_)id$/i.test(n)) ?? numCols.value[0] ?? tr('數值'))

/** 比率欄位（0–1，例如達成率、利潤率）與日期欄位，給進度條與時間軸樣板用 */
const ratioCol = computed(() => numCols.value.find(c => /率|ratio|rate|pct|percent|share|margin|attain/i.test(c)))
const dateCol = computed(() => columns.value.find(c => c.type === 'date' || /date|日期|月份|month|time|時間/i.test(c.name))?.name)

/** 依目前查詢結果的欄位產生的樣板 */
const templates = computed(() => {
  const t = textCol.value, n = numCol.value
  const n2 = numCols.value.find(x => x !== n) ?? n
  const r = ratioCol.value
  const d = dateCol.value ?? t
  return [
    {
      name: tr('KPI 卡片組'),
      html: `<div class="grid-3">
  <div class="card kpi"><div class="label">${n} 合計</div><div class="value">{{sum ${n} | int}}</div></div>
  <div class="card kpi"><div class="label">平均</div><div class="value">{{avg ${n} | int}}</div></div>
  <div class="card kpi"><div class="label">筆數</div><div class="value">{{count}}</div></div>
</div>`,
    },
    {
      name: tr('排行榜（含長條）'),
      html: `<h3>前 10 名</h3>
<table>
  {{#each rows limit=10}}
  <tr>
    <td style="width:28px" class="muted">{{@number}}</td>
    <td>{{${t}}}</td>
    <td style="width:45%"><div class="bar"><span style="width:{{pct ${n}}}%"></span></div></td>
    <td class="num">{{${n} | number}}</td>
  </tr>
  {{/each}}
</table>`,
    },
    {
      name: tr('狀態燈號'),
      html: `<table>
  <tr><th>${t}</th><th class="num">${n}</th><th>狀態</th></tr>
  {{#each rows limit=15}}
  <tr>
    <td>{{${t}}}</td>
    <td class="num">{{${n} | number}}</td>
    <td>{{#if ${n} > 0}}<span class="dot green"></span>正常{{else}}<span class="dot red"></span>注意{{/if}}</td>
  </tr>
  {{/each}}
</table>`,
    },
    {
      name: tr('圖文說明'),
      html: `<div class="row" style="align-items:center">
  <div style="flex:1">
    <h2>本期重點</h2>
    <p>共 <b>{{count}}</b> 筆資料，${n} 合計 <b>{{sum ${n} | number}}</b>。</p>
    <p class="muted small">最高是「{{${t}}}」。（依查詢排序的第一列）</p>
  </div>
  <div class="card kpi center" style="min-width:140px"><div class="label">最大值</div><div class="value">{{max ${n} | number}}</div></div>
</div>`,
    },
    {
      name: tr('雙欄比較'),
      html: `<div class="grid-2">
  {{#each rows limit=2}}
  <div class="card">
    <div class="muted small">{{${t}}}</div>
    <div class="big">{{${n} | number}}</div>
    <div class="small">${n2}：{{${n2} | number}}</div>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: tr('直條圖'),
      html: `<h3>${n}（依 ${t}）</h3>
<div class="cols">
  {{#each rows limit=12}}
  <div class="col">
    <div class="v">{{${n} | int}}</div>
    <div class="track"><span style="height:{{pct ${n}}}%"></span></div>
    <div class="l" title="{{${t}}}">{{${t}}}</div>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: r ? tr('目標達成進度（{0}）', r) : tr('進度條（占最大值）'),
      html: r
        ? `<h3>達成進度</h3>
{{#each rows limit=8}}
<div style="margin-bottom:10px">
  <div class="row" style="justify-content:space-between"><span>{{${t}}}</span><b>{{${r} | percent}}</b></div>
  <div class="bar lg"><span style="width:{{${r} | ratio}}%;{{#if ${r} < 0.8}}background:#D13438{{/if}}"></span></div>
</div>
{{/each}}
<p class="muted small">未達 80% 顯示紅色。</p>`
        : `<h3>${n} 進度</h3>
{{#each rows limit=8}}
<div style="margin-bottom:10px">
  <div class="row" style="justify-content:space-between"><span>{{${t}}}</span><b>{{${n} | number}}</b></div>
  <div class="bar lg"><span style="width:{{pct ${n}}}%"></span></div>
</div>
{{/each}}
<p class="muted small">長度是占最大值的比例。若 SQL 有 0–1 的比率欄位（例如「達成率」），可改用 {{達成率 | ratio}}。</p>`,
    },
    {
      name: tr('本期 vs. 上期（漲跌箭頭）'),
      html: `<div class="grid-3">
  {{#each rows limit=6}}
  <div class="card kpi">
    <div class="label">{{${t}}}</div>
    <div class="value">{{${n} | number}}</div>
    <div class="small">
      {{#if ${n} >= ${n2}}}<span class="up">▲</span>{{else}}<span class="down">▼</span>{{/if}}
      <span class="muted">比較：{{${n2} | number}}</span>
    </div>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: tr('熱度格子'),
      html: `<h3>${n} 熱度</h3>
<div class="heat" style="grid-template-columns:repeat(6,minmax(0,1fr))">
  {{#each rows limit=36}}
  <div style="background:color-mix(in srgb, var(--fb-accent,#118DFF) {{pct ${n}}}%, #F3F2F1)">
    <div>{{${t}}}</div><b>{{${n} | int}}</b>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: tr('標題橫幅'),
      html: `<div class="banner row" style="align-items:center;justify-content:space-between">
  <div>
    <h2 style="margin:0">本期營運摘要</h2>
    <div class="muted small">共 {{count}} 筆資料</div>
  </div>
  <div class="right">
    <div class="muted small">${n} 合計</div>
    <div class="big" style="color:#fff">{{sum ${n} | int}}</div>
  </div>
</div>`,
    },
    {
      name: tr('時間軸 / 重點清單'),
      html: `<div class="timeline">
  {{#each rows limit=8}}
  <div>
    <div class="muted small">{{${d}${d === t ? '' : ' | date'}}}</div>
    <b>{{${t}}}</b> <span class="badge blue">{{${n} | number}}</span>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: tr('卡片牆'),
      html: `<div class="grid-3">
  {{#each rows limit=12}}
  <div class="card kpi">
    <div class="row" style="justify-content:space-between;align-items:center">
      <span class="muted small">#{{@number}}</span>
      {{#if ${n} > 0}}<span class="badge green">正常</span>{{else}}<span class="badge red">注意</span>{{/if}}
    </div>
    <h3 style="margin:6px 0 2px">{{${t}}}</h3>
    <div class="value" title="{{${n} | int}}">{{${n} | int}}</div>
  </div>
  {{/each}}
</div>`,
    },
    {
      name: tr('純文字說明（不需要資料）'),
      html: `<h2>報表說明</h2>
<p>這份報表的資料每天早上更新，金額單位為新台幣。</p>
<p class="muted small">如有問題請聯絡資料團隊。</p>`,
    },
  ]
})

/** 目前的內容是哪個樣板（沒改過）；改過或自己寫的就是「自訂」。
 *  樣板會依查詢欄位變化，所以也記住最後套用的是哪一個。 */
const current = computed(() => {
  const html = props.widget.html ?? ''
  const i = templates.value.findIndex(t => t.html === html)
  if (i >= 0) return String(i)
  const last = applied.get(props.widget.id)
  const j = last && last.html === html ? templates.value.findIndex(t => t.name === last.name) : -1
  return j >= 0 ? String(j) : 'custom'
})
function use(t: { name: string; html: string }) {
  applied.set(props.widget.id, t)
  props.widget.html = t.html
}

function pickTemplate(e: Event) {
  const sel = e.target as HTMLSelectElement
  const t = templates.value[Number(sel.value)]
  if (!t) { sel.value = current.value; return } // 選「自訂」：保留目前內容，直接編輯
  // 內容是自己改過的才確認，避免不小心蓋掉
  if (current.value === 'custom' && props.widget.html?.trim() && props.widget.html !== DEFAULT_HTML && !confirm(tr('用「{0}」取代目前的內容？', t.name))) {
    sel.value = current.value
    return
  }
  use(t)
}

// 新的 HTML 區塊：查詢結果出來後先套用第一個樣板（KPI 卡片組），使用者再換或修改
watch(() => columns.value.length, n => {
  if (n && props.widget.html === DEFAULT_HTML) use(templates.value[0])
}, { immediate: true })

/** 在游標位置插入 {{欄位}} */
function insert(text: string) {
  const ed = bigEditor.value
  if (ed) ed.insert(text)
  else props.widget.html = (props.widget.html ?? '') + text
}

function onKey(e: KeyboardEvent) {
  if (e.key === 'Escape' && expanded.value) expanded.value = false
}
window.addEventListener('keydown', onKey)
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))

// 即時預覽：範本或資料變了就重新套用（後端純計算，不查資料）
let timer: ReturnType<typeof setTimeout> | undefined
async function preview() {
  const r = result.value
  if (r?.error) return
  try {
    const out = await api.renderHtml(props.widget.html ?? '', r?.rows ?? [], report.spec?.theme)
    // 等待期間查詢結果更新了：不要用舊的結果蓋掉（資料變了會再預覽一次）
    const now = report.results[props.widget.id]
    if ((now?.rows ?? null) !== (r?.rows ?? null)) return
    warnings.value = out.warnings
    previewError.value = undefined
    report.results = { ...report.results, [props.widget.id]: { ...(now ?? { id: props.widget.id, columns: [], rows: [], truncated: false }), html: out.html } }
  } catch (e) {
    previewError.value = errorMessage(e)
  }
}
watch(() => [props.widget.html, result.value?.rows], () => {
  clearTimeout(timer)
  timer = setTimeout(preview, 300)
}, { immediate: true })
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <div class="html-editor">
    <div class="head">
      <span>{{ tr('HTML 範本') }}</span>
      <select class="tpl" :value="current" :title="tr('選一種樣板開始，或選「自訂」自己編輯')" @change="pickTemplate">
        <option v-for="(t, i) in templates" :key="t.name" :value="String(i)">{{ t.name }}</option>
        <option value="custom">{{ tr('自訂（自己編輯）') }}</option>
      </select>
    </div>
    <button class="btn edit-btn" @click="expanded = true">
      <Icon name="edit" :size="14" /> {{ tr('編輯 HTML') }}<span v-if="aiReady" class="ai-hint"><Icon name="sparkle" :size="12" /> {{ tr('可請 Copilot 修改') }}</span>
    </button>
    <ul v-if="warnings.length" class="warn small"><li v-for="w in warnings" :key="w">{{ w }}</li></ul>
    <div v-if="previewError" class="warn small">{{ previewError }}</div>
    <Teleport to="body">
      <div v-if="expanded" class="html-modal" @mousedown.self="expanded = false">
        <div class="html-modal-box">
          <header>
            <h3>{{ widget.title || tr('HTML 區塊') }}</h3>
            <select class="tpl" :value="current" @change="pickTemplate">
              <option v-for="(t, i) in templates" :key="t.name" :value="String(i)">{{ t.name }}</option>
              <option value="custom">{{ tr('自訂（自己編輯）') }}</option>
            </select>
            <span class="muted small">{{ tr('Ctrl/⌘ + F 搜尋 · Tab 縮排 · Esc 關閉') }}</span>
            <button class="btn sm" @click="expanded = false">{{ tr('完成') }}</button>
          </header>
          <div v-if="columns.length" class="fields">
            <span class="muted small">{{ tr('插入欄位：') }}</span>
            <button v-for="c in columns" :key="c.name" class="chip" @click="insert(`{{${c.name}}}`)">{{ c.name }}</button>
          </div>
          <HtmlCopilotBar :widget="widget" />
          <div class="split">
            <CodeEditor ref="bigEditor" v-model="widget.html" :min-height="480" class="big" />
            <div class="preview">
              <div class="muted small">{{ tr('預覽') }}</div>
              <HtmlVisual v-if="result" :result="result" />
            </div>
          </div>
          <ul v-if="warnings.length" class="warn small"><li v-for="w in warnings" :key="w">{{ w }}</li></ul>
          <div v-if="!columns.length" class="muted small">{{ tr('查詢執行後，上方會列出可以插入的欄位。不需要資料時可以把查詢清空。') }}</div>
          <details class="help">
            <summary>{{ tr('語法說明') }}</summary>
            <table>
            <tbody>
              <tr><td><code v-pre>{{欄位}}</code></td><td>{{ tr('第一列的值（在 each 裡是目前這一列）') }}</td></tr>
              <tr><td><code v-pre>{{欄位 | currency}}</code></td><td>{{ tr('格式：number、int、currency、percent、date；') }}<code>ratio</code> {{ tr('把 0–1 的比率轉成 0–100，給進度條寬度用') }}</td></tr>
              <tr><td><code v-pre>{{sum 欄位}}</code></td><td>{{ tr('彙總：sum、avg、min、max；') }}<code v-pre>{{count}}</code> {{ tr('是筆數') }}</td></tr>
              <tr><td><code v-pre>{{#each rows limit=10}}…{{/each}}</code></td><td>{{ tr('逐列重複；裡面可用') }} <code v-pre>{{@number}}</code> {{ tr('顯示名次') }}</td></tr>
              <tr><td><code v-pre>{{pct 欄位}}</code></td><td>{{ tr('占最大值的百分比，畫長條：') }}<code v-pre>&lt;div class="bar"&gt;&lt;span style="width:{{pct 欄位}}%"&gt;</code></td></tr>
              <tr><td><code v-pre>{{#if 欄位 > 0}}…{{else}}…{{/if}}</code></td><td>{{ tr('條件：> < >= <= == !=；右邊也可以是另一個欄位，例如') }} <code v-pre>{{#if 本期 >= 上期}}</code></td></tr>
            </tbody>
            </table>
            <p class="small muted">
              {{ tr('可用樣式：') }}<code>card</code>、<code>kpi</code>（.label / .value）、<code>grid-2/3/4</code>、<code>row</code>、<code>big</code>、<code>muted</code>、
              <code>up</code> / <code>down</code>、<code>badge green/red/amber/blue</code>、<code>dot green/red/amber</code>、
              <code>bar</code>（<code>bar lg</code> {{ tr('較粗）、') }}<code>cols</code>{{ tr('（直條圖）、') }}<code>heat</code>{{ tr('（熱度格子）、') }}<code>banner</code>{{ tr('（橫幅）、') }}<code>timeline</code>{{ tr('（時間軸）。 報表主題的顏色可以用') }} <code>var(--fb-accent)</code>、<code>var(--fb-c1)</code>{{ tr('… 。「套用樣板」裡每種都有範例。 也可以自己寫') }} <code>&lt;style&gt;</code>{{ tr('。為了安全，區塊裡不能執行 JavaScript，資料值會自動跳脫。') }}
            </p>
          </details>
        </div>
      </div>
    </Teleport>
  </div>
</template>

<style scoped>
.html-editor { display: grid; gap: 6px; margin-bottom: 12px; }
.head { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 600; }
.tpl { font-size: 12px; min-width: 0; }
.edit-btn { display: flex; align-items: center; justify-content: center; gap: 6px; padding: 6px 8px; flex-wrap: wrap; }
.ai-hint { display: inline-flex; align-items: center; gap: 2px; font-size: 12px; color: #8764B8; }
.html-modal-box .tpl { max-width: 260px; }
.html-modal-box .help { max-height: calc(30 * var(--vh, 1vh)); overflow: auto; }
.html-modal { position: fixed; inset: 0; z-index: 300; background: rgba(0, 0, 0, 0.4); display: flex; align-items: center; justify-content: center; }
.html-modal-box { background: #fff; width: min(1400px, calc(94 * var(--vw, 1vw))); max-height: calc(92 * var(--vh, 1vh)); overflow: auto; display: flex; flex-direction: column; gap: 8px; padding: 14px 16px; box-shadow: 0 12px 40px rgba(0, 0, 0, 0.3); }
.html-modal-box header { display: flex; align-items: center; gap: 12px; }
.html-modal-box h3 { margin: 0; font-size: 15px; flex: 1; }
.split { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 12px; min-height: 0; }
.preview { display: flex; flex-direction: column; gap: 4px; border: 1px solid var(--line); padding: 8px; background: var(--rt-card, #fff); min-height: 480px; }
.preview > :last-child { flex: 1; }
.fields { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.chip { font: inherit; font-size: 12px; border: 1px solid var(--line); background: #fff; padding: 1px 6px; cursor: pointer; border-radius: 2px; }
.chip:hover { background: #F3F2F1; }
.warn { color: #8A6100; margin: 0; padding-left: 16px; }
.help { font-size: 12px; }
.help summary { cursor: pointer; color: var(--fg-2); }
.help table { border-collapse: collapse; margin: 6px 0; }
.help td { padding: 3px 6px 3px 0; vertical-align: top; border-bottom: 1px solid var(--line); }
.help code { font-size: 12px; white-space: nowrap; }
</style>
