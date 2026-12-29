import { tr } from '@/i18n'
import type { BuildResult, Cell, ComponentContext } from './common'
import { esc, guess, isHex, missingRoles, opt, optColor, rgbaOf, textWidth } from './common'

const DAY = 86_400_000

interface Task {
  name: string
  id: string
  start: number
  /** 繪圖用的結束時間（只有日期時 +1 天，代表含當天） */
  end: number
  startText: string
  endText: string
  dateOnly: boolean
  group: string
  status: string
  progress: number | null
  milestone: boolean
  deps: string[]
  raw: { task: Cell; group: Cell; status: Cell }
}

/** 日期值 → 毫秒（本地時間）。純日期 'YYYY-MM-DD' 不做時區換算，避免差一天。 */
export function toTime(v: Cell): { ms: number; dateOnly: boolean } | undefined {
  if (v === null || v === undefined || v === '' || typeof v === 'boolean') return undefined
  if (typeof v === 'number') {
    if (v > 1e11) return { ms: v, dateOnly: false }
    if (v > 1e9) return { ms: v * 1000, dateOnly: false }
    if (v > 20000 && v < 80000) { // Excel 日期序號
      const d = new Date(1899, 11, 30)
      d.setDate(d.getDate() + Math.floor(v))
      return { ms: d.getTime(), dateOnly: true }
    }
    return undefined
  }
  const s = String(v).trim()
  const m = /^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})(?:[ T]00:00(?::00(?:\.0+)?)?)?$/.exec(s)
  if (m) return { ms: new Date(+m[1], +m[2] - 1, +m[3]).getTime(), dateOnly: true }
  const t = Date.parse(s)
  return Number.isNaN(t) ? undefined : { ms: t, dateOnly: false }
}

const pad2 = (n: number) => String(n).padStart(2, '0')
const ymd = (ms: number) => { const d = new Date(ms); return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}` }
const ymdhm = (ms: number) => { const d = new Date(ms); return `${ymd(ms)} ${pad2(d.getHours())}:${pad2(d.getMinutes())}` }

const truthy = (v: Cell) => v === true || v === 1 || (typeof v === 'string' && /^(true|1|y|yes|是|里程碑|milestone)$/i.test(v.trim()))

/** 常見的狀態字詞給固定顏色，看得出好壞 */
function statusColor(s: string): string | undefined {
  if (/完成|結案|done|complete|closed|finished/i.test(s)) return '#1AAB40'
  if (/延遲|逾期|落後|風險|卡關|delay|late|overdue|risk|block/i.test(s)) return '#D64550'
  if (/暫停|擱置|hold|pause/i.test(s)) return '#D9B300'
  if (/進行|執行|處理|in ?progress|doing|active|ongoing/i.test(s)) return '#118DFF'
  if (/未開始|待|規劃|todo|to do|not ?started|planned|open|backlog/i.test(s)) return '#A19F9D'
  return undefined
}

type Unit = 'day' | 'week' | 'month' | 'quarter'
const label = (unit: Unit) => (v: number) => {
  const d = new Date(v)
  if (unit === 'quarter') return `${d.getFullYear()} Q${Math.floor(d.getMonth() / 3) + 1}`
  if (unit === 'month') return d.getMonth() === 0 ? `${d.getFullYear()}/${d.getMonth() + 1}` : tr('{0}月', d.getMonth() + 1)
  return `${d.getMonth() + 1}/${d.getDate()}`
}
const interval: Record<Unit, number> = { day: DAY, week: 7 * DAY, month: 28 * DAY, quarter: 90 * DAY }

/** 甘特圖：每列一個工作，依開始、結束日期畫長條。 */
export function gantt(ctx: ComponentContext): BuildResult {
  const { widget: w, result, colors: c } = ctx
  const roles = { ...(w.roles ?? {}) } as Record<string, string | undefined>
  const used = new Set(Object.values(roles).filter(Boolean) as string[])
  const cols = result.columns
  roles.start ||= guess(cols, used, n => /start|begin|開始|起始|起日/i.test(n))
  roles.end ||= guess(cols, used, n => /end|finish|due|結束|完成日|截止|迄/i.test(n))
  roles.task ||= guess(cols, used, n => /task|name|title|工作|任務|項目|名稱/i.test(n)) ?? guess(cols, used, (_, t) => t !== 'number')
  if (!w.roles || Object.keys(w.roles).length === 0) {
    roles.group ||= guess(cols, used, n => /group|project|phase|owner|team|專案|階段|負責|部門|分組/i.test(n))
    roles.progress ||= guess(cols, used, n => /progress|percent|complete|進度|完成率/i.test(n))
    roles.status ||= guess(cols, used, n => /status|state|狀態/i.test(n))
  }
  if (!roles.task || !roles.start) return { error: tr('甘特圖至少需要「工作名稱」與「開始日期」欄位。') }
  const missing = missingRoles(tr('甘特圖'), roles, cols)
  if (missing) return { error: missing }

  // 讀出工作
  const tasks: Task[] = []
  let skipped = 0
  let percentScale = false
  for (const r of result.rows) {
    const s = toTime(r[roles.start])
    if (!s) { skipped++; continue }
    const e = roles.end ? toTime(r[roles.end]) : undefined
    const flagged = roles.milestone ? truthy(r[roles.milestone]) : false
    const endMs = e ? (e.dateOnly ? e.ms + DAY : e.ms) : s.ms
    const p = roles.progress ? r[roles.progress] : null
    const prog = p === null || p === undefined || p === '' || !Number.isFinite(Number(p)) ? null : Number(p)
    if (prog !== null && prog > 1.0001) percentScale = true
    const name = String(r[roles.task] ?? tr('(未命名)'))
    tasks.push({
      name,
      id: roles.id ? String(r[roles.id] ?? '') : name,
      start: s.ms,
      end: Math.max(endMs, s.ms),
      startText: s.dateOnly ? ymd(s.ms) : ymdhm(s.ms),
      endText: e ? (e.dateOnly ? ymd(e.ms) : ymdhm(e.ms)) : '',
      dateOnly: s.dateOnly && (!e || e.dateOnly),
      group: roles.group ? String(r[roles.group] ?? tr('(未分組)')) : '',
      status: roles.status ? String(r[roles.status] ?? '') : '',
      progress: prog,
      milestone: flagged || !e,
      deps: roles.dependsOn ? String(r[roles.dependsOn] ?? '').split(/[,，、;；\s]+/).map(x => x.trim()).filter(Boolean) : [],
      raw: { task: r[roles.task], group: roles.group ? r[roles.group] : null, status: roles.status ? r[roles.status] : null },
    })
  }
  if (!tasks.length) return { error: skipped ? tr('「{0}」沒有可辨識的日期（例如 2026-03-01）。', roles.start) : tr('沒有工作資料。') }
  for (const t of tasks) if (t.progress !== null) t.progress = Math.min(1, Math.max(0, percentScale ? t.progress / 100 : t.progress))

  const sortBy = opt(w, 'sortBy', 'start')
  const collator = new Intl.Collator('zh-Hant', { numeric: true })
  if (sortBy === 'start') tasks.sort((a, b) => a.start - b.start || a.end - b.end)
  else if (sortBy === 'group') {
    const firstStart = new Map<string, number>()
    for (const t of tasks) firstStart.set(t.group, Math.min(firstStart.get(t.group) ?? Infinity, t.start))
    tasks.sort((a, b) => (firstStart.get(a.group)! - firstStart.get(b.group)!) || collator.compare(a.group, b.group) || a.start - b.start)
  }

  // 上色
  let colorBy = opt(w, 'colorBy', 'auto')
  if (colorBy === 'auto') colorBy = roles.group ? 'group' : roles.status ? 'status' : 'single'
  if (colorBy === 'group' && !roles.group) colorBy = 'single'
  if (colorBy === 'status' && !roles.status) colorBy = 'single'
  const keyOf = (t: Task) => (colorBy === 'group' ? t.group : colorBy === 'status' ? t.status || tr('(無狀態)') : tr('工作'))
  const keys: string[] = []
  for (const t of tasks) if (!keys.includes(keyOf(t))) keys.push(keyOf(t))
  let paletteIndex = 0
  const colorOf = new Map<string, string>()
  for (const k of keys) {
    const fixed = colorBy === 'single' ? optColor(w, 'barColor') : colorBy === 'status' ? statusColor(k) : undefined
    colorOf.set(k, fixed ?? c.palette[paletteIndex++ % c.palette.length])
  }

  // 篩選、反白
  const filterBy = opt(w, 'filterBy', 'task')
  const names = new Map<string, Cell>()
  const filterValue = (t: Task) => {
    const [k, raw] = filterBy === 'group' && roles.group ? [t.group, t.raw.group] : filterBy === 'status' && roles.status ? [t.status, t.raw.status] : [t.name, t.raw.task]
    names.set(k, raw)
    return k
  }
  const hl = ctx.highlight === undefined ? undefined : String(ctx.highlight)

  // 時間軸範圍與刻度
  const minT = Math.min(...tasks.map(t => t.start))
  const maxT = Math.max(...tasks.map(t => t.end))
  const span = Math.max(maxT - minT, DAY)
  const padT = Math.max(span * 0.02, tasks.every(t => t.dateOnly) ? DAY / 2 : span * 0.02)
  let unit = opt(w, 'timeUnit', 'auto') as Unit | 'auto'
  if (unit === 'auto') unit = span <= 21 * DAY ? 'day' : span <= 120 * DAY ? 'week' : span <= 730 * DAY ? 'month' : 'quarter'

  const showProgress = opt(w, 'showProgress', true)
  const barLabel = opt(w, 'barLabel', 'none')
  const index = new Map<string, number>()
  tasks.forEach((t, i) => { index.set(t.id, i); if (!index.has(t.name)) index.set(t.name, i) })

  const textOf = (t: Task) =>
    barLabel === 'name' ? t.name
      : barLabel === 'progress' ? (t.progress === null || t.milestone ? '' : `${Math.round(t.progress * 100)}%`)
        : barLabel === 'dates' ? (t.milestone ? t.startText.slice(5) : `${t.startText.slice(5)} – ${t.endText.slice(5)}`)
          : ''

  type Api = {
    value: (i: number) => number
    coord: (v: number[]) => number[]
    size: (v: number[]) => number[]
    visual: (k: string) => string
  }
  type Params = { coordSys: { x: number; y: number; width: number; height: number } }

  const renderBar = (_p: Params, api: Api) => {
    const t = tasks[api.value(5)]
    const s = api.coord([api.value(1), api.value(0)])
    const e = api.coord([api.value(2), api.value(0)])
    const h = Math.max(6, Math.min(22, api.size([0, 1])[1] * 0.58))
    const color = api.visual('color')
    const opacity = hl !== undefined && hl !== filterValue(t) ? 0.25 : 1
    const children: unknown[] = []
    const text = textOf(t)
    if (t.milestone) {
      const r = h / 2 + 1, x = s[0], y = s[1]
      children.push({ type: 'polygon', shape: { points: [[x, y - r], [x + r, y], [x, y + r], [x - r, y]] }, style: { fill: color, opacity } })
      if (text) children.push({ type: 'text', style: { text, x: x + r + 4, y, fill: c.label, font: '11px sans-serif', verticalAlign: 'middle', opacity } })
      return { type: 'group', children }
    }
    const x = s[0], y = s[1] - h / 2, width = Math.max(e[0] - s[0], 2)
    const p = showProgress ? t.progress : null
    children.push({ type: 'rect', shape: { x, y, width, height: h, r: 3 }, style: { fill: p === null ? color : rgbaOf(color, 0.32), opacity } })
    if (p !== null && p > 0) children.push({ type: 'rect', shape: { x, y, width: width * p, height: h, r: 3 }, style: { fill: color, opacity } })
    if (text) {
      const tw = textWidth(text)
      const inside = tw + 12 < width
      // 文字落在深色（已完成）的部分用白字，落在淺色部分用深色字
      const onDark = p === null || width * p >= tw + 8
      children.push({
        type: 'text',
        style: {
          text, x: inside ? x + 6 : x + width + 4, y: s[1],
          fill: inside ? (onDark ? '#FFFFFF' : c.text) : c.label,
          font: '11px sans-serif', verticalAlign: 'middle', opacity,
        },
      })
    }
    return { type: 'group', children }
  }

  const series: Record<string, unknown>[] = keys.map(k => ({
    type: 'custom',
    name: k,
    color: colorOf.get(k),
    renderItem: renderBar,
    encode: { x: [1, 2], y: 0 },
    clip: true,
    data: tasks.map((t, i) => [t, i] as const).filter(([t]) => keyOf(t) === k)
      .map(([t, i]) => ({ name: filterValue(t), value: [i, t.start, t.end, t.progress ?? -1, t.milestone ? 1 : 0, i] })),
  }))

  // 相依箭頭：前置工作結束 → 這個工作開始
  if (opt(w, 'showDependencies', true) && roles.dependsOn) {
    const links: number[][] = []
    tasks.forEach((t, i) => t.deps.forEach(d => {
      const j = index.get(d)
      if (j !== undefined && j !== i) links.push([j, tasks[j].end, i, tasks[i].start])
    }))
    if (links.length) series.push({
      type: 'custom', name: '__deps', silent: true, z: 1, clip: true, tooltip: { show: false },
      encode: { x: [1, 3], y: [0, 2] },
      data: links,
      renderItem: (_p: Params, api: Api) => {
        const a = api.coord([api.value(1), api.value(0)])
        const b = api.coord([api.value(3), api.value(2)])
        const bx = b[0] - (tasks[api.value(2)].milestone ? 8 : 1)
        const pts = bx - 8 >= a[0] + 8
          ? [a, [a[0] + 8, a[1]], [a[0] + 8, b[1]], [bx, b[1]]]
          : [a, [a[0] + 8, a[1]], [a[0] + 8, (a[1] + b[1]) / 2], [bx - 10, (a[1] + b[1]) / 2], [bx - 10, b[1]], [bx, b[1]]]
        return {
          type: 'group',
          children: [
            { type: 'polyline', shape: { points: pts }, style: { stroke: c.label, lineWidth: 1, fill: 'none' } },
            { type: 'polygon', shape: { points: [[bx, b[1]], [bx - 5, b[1] - 3.5], [bx - 5, b[1] + 3.5]] }, style: { fill: c.label } },
          ],
        }
      },
    })
  }

  // 今天
  const now = Date.now()
  const today = opt(w, 'showToday', true) && now >= minT - padT && now <= maxT + padT && series.length > 0
  if (today) {
    series[0].markLine = {
      silent: true, symbol: 'none', animation: false,
      lineStyle: { color: '#D64550', type: 'dashed', width: 1 },
      label: { formatter: tr('今天'), position: 'end', color: '#D64550', fontSize: 10 },
      data: [{ xAxis: now }],
    }
  }

  // 列太多時可以捲動
  const fit = Math.max(3, Math.floor((ctx.height - (keys.length > 1 ? 70 : 46)) / 26))
  const scroll = tasks.length > fit
  const legend = keys.length > 1
  const shortName = (n: string) => (n.length > 16 ? n.slice(0, 15) + '…' : n)

  return {
    names,
    option: {
      textStyle: { fontFamily: 'Segoe UI, "Microsoft JhengHei", "PingFang TC", sans-serif', color: c.text },
      animationDuration: 300,
      legend: legend ? { type: 'scroll', top: 0, left: 0, itemWidth: 10, itemHeight: 10, textStyle: { fontSize: 11, color: c.label }, data: keys } : undefined,
      grid: { left: 4, right: scroll ? 22 : 16, top: legend ? 46 : 24, bottom: today ? 18 : 6, containLabel: true },
      tooltip: {
        trigger: 'item',
        confine: true,
        formatter: (p: { seriesName: string; value: number[] }) => {
          if (p.seriesName === '__deps') return ''
          const t = tasks[p.value[5]]
          const days = t.dateOnly && !t.milestone ? Math.round((t.end - t.start) / DAY) : undefined
          const lines = [
            `<b>${esc(t.name)}</b>`,
            t.milestone ? tr('里程碑：{0}', esc(t.startText)) : `${esc(t.startText)} ～ ${esc(t.endText)}${days ? tr('（{0} 天）', days) : ''}`,
          ]
          if (t.group) lines.push(tr('分組：{0}', esc(t.group)))
          if (t.status) lines.push(tr('狀態：{0}', esc(t.status)))
          if (t.progress !== null) lines.push(tr('進度：{0}%', Math.round(t.progress * 100)))
          if (t.deps.length) lines.push(tr('前置：{0}', esc(t.deps.join('、'))))
          return lines.join('<br/>')
        },
      },
      xAxis: {
        type: 'time', position: 'top', min: minT - padT, max: maxT + padT, minInterval: interval[unit],
        axisLabel: { formatter: label(unit), color: c.label, fontSize: 11, hideOverlap: true },
        axisLine: { show: false }, axisTick: { show: false },
        splitLine: { show: true, lineStyle: { color: c.split, type: 'dashed' } },
      },
      yAxis: {
        type: 'category', inverse: true, data: tasks.map(t => t.name),
        axisLabel: { color: c.text, fontSize: 11, formatter: shortName },
        axisTick: { show: false }, axisLine: { lineStyle: { color: c.axis } },
        splitLine: { show: false },
      },
      dataZoom: [
        { type: 'inside', xAxisIndex: 0, filterMode: 'none', zoomOnMouseWheel: 'ctrl', moveOnMouseWheel: false, moveOnMouseMove: true },
        ...(scroll ? [
          { type: 'slider', yAxisIndex: 0, filterMode: 'none', right: 2, top: legend ? 46 : 24, bottom: today ? 18 : 6, width: 10, startValue: 0, endValue: fit - 1, showDetail: false, brushSelect: false, zoomLock: true, handleSize: 0, borderColor: 'transparent', fillerColor: isHex(c.axis) ? rgbaOf(c.axis, 0.5) : 'rgba(0,0,0,0.15)' },
          { type: 'inside', yAxisIndex: 0, filterMode: 'none', zoomOnMouseWheel: false, moveOnMouseWheel: true, moveOnMouseMove: false },
        ] : []),
      ],
      series,
    },
  }
}
