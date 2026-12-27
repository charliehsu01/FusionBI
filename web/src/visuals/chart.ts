// 一般圖表（長條、橫條、堆疊、折線、面積、圓餅、甜甜圈、散佈）的 ECharts 設定。
// 報表畫面（ChartVisual）與匯出的獨立 HTML（FusionVisuals.chart）共用這一份，
// 「樣式」窗格的設定（配色、圖例、座標軸標題、資料標籤、格線、平滑）在兩邊的效果一樣。
import type { EChartsOption } from 'echarts'
import type { Scalar, VisualResult, VisualStyle, WidgetSpec } from '@/api/types'

export interface ChartPalette {
  palette: string[]
  text: string
  label: string
  axis: string
  split: string
  card: string
}

export interface ChartInput {
  widget: WidgetSpec
  result: VisualResult
  colors: ChartPalette
  /** 精緻風格（modern / soft 主題）：平滑曲線、漸層、圓角 */
  modern: boolean
  /** 交叉篩選中被選取的類別（其他類別變淡） */
  highlight?: Scalar
  /** 數值格式：short = 座標軸上的精簡寫法（例如 1.2 萬） */
  format: (value: unknown, short: boolean) => string
}

export interface ChartOutput {
  option: EChartsOption
  /** 類別文字 → 原始值（點選時用原始值篩選） */
  categories: Map<string, Scalar>
}

const isHex = (v: unknown): v is string => typeof v === 'string' && /^#[0-9a-f]{3,8}$/i.test(v)

function rgba(hex: string, alpha: number) {
  let h = hex.replace('#', '')
  if (h.length === 3) h = h.split('').map(c => c + c).join('')
  const n = parseInt(h.slice(0, 6), 16)
  return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${alpha})`
}

/** 由上往下的漸層（ECharts 的 linear gradient 設定，不需要 import echarts） */
const vGradient = (hex: string, top: number, bottom: number) => ({
  type: 'linear', x: 0, y: 0, x2: 0, y2: 1,
  colorStops: [{ offset: 0, color: rgba(hex, top) }, { offset: 1, color: rgba(hex, bottom) }],
})
const hGradient = (hex: string, left: number, right: number) => ({
  type: 'linear', x: 0, y: 0, x2: 1, y2: 0,
  colorStops: [{ offset: 0, color: rgba(hex, left) }, { offset: 1, color: rgba(hex, right) }],
})

/** 這張圖的樣式：style 優先；舊版的 options.colors 仍然有效 */
export function chartStyle(w: WidgetSpec): VisualStyle {
  const s: VisualStyle = { ...(w.style ?? {}) }
  if (!s.colors?.length && Array.isArray(w.options?.colors)) s.colors = (w.options!.colors as unknown[]).filter(isHex)
  return s
}

export function buildChartOption(input: ChartInput): ChartOutput {
  const { widget: w, result, modern: m, highlight } = input
  const st = chartStyle(w)
  const rows = result.rows
  const columns = result.columns.map(c => c.name)
  const numericCols = result.columns.filter(c => c.type === 'number').map(c => c.name)
  // 未設定 x / y 時自動挑選：x 取第一個非數值欄位，y 取第一個數值欄位
  const x = w.x ?? result.columns.find(c => c.type !== 'number')?.name ?? columns[0]
  const yCols = w.y?.length
    ? w.y
    : numericCols.filter(c => c !== x && !/(^|_)id$/i.test(c)).slice(0, 1).concat(numericCols.filter(c => c !== x)).slice(0, 1)

  const categoriesRaw = new Map<string, Scalar>()
  for (const r of rows) {
    const v = r[x] ?? null
    if (!categoriesRaw.has(String(v))) categoriesRaw.set(String(v), v)
  }
  const dim = (name: string) => highlight !== undefined && String(highlight) !== name

  const fmt = (v: unknown) => input.format(v, true)
  const fmtFull = (v: unknown) => input.format(v, false)
  const own = (st.colors ?? []).filter(isHex)
  const c = own.length ? { ...input.colors, palette: own } : input.colors
  const base = {
    color: c.palette,
    textStyle: { fontFamily: 'Segoe UI, "Microsoft JhengHei", "PingFang TC", sans-serif', color: c.text },
    animationDuration: m ? 700 : 300,
    animationEasing: 'cubicOut' as const,
  }
  // 精緻風格：白底圓角的提示框、圓點圖例
  const tooltipStyle = m
    ? { backgroundColor: c.card, borderWidth: 0, padding: [8, 12], extraCssText: 'border-radius:10px;box-shadow:0 6px 24px rgba(16,24,40,.14);', textStyle: { color: c.text, fontSize: 12 } }
    : {}
  const legendStyle = m
    ? { icon: 'circle', itemWidth: 8, itemHeight: 8, itemGap: 14, textStyle: { fontSize: 11.5, color: c.label } }
    : { icon: 'rect', itemWidth: 10, itemHeight: 10, itemGap: 16, textStyle: { fontSize: 11, color: c.label } }
  /** 指定的圖例位置；auto 時用各圖表預設的位置 */
  const legendAt = (fallback: Record<string, unknown> | undefined) => {
    switch (st.legend) {
      case 'none': return undefined
      case 'top': return { type: 'scroll', top: 0, left: 'center', ...legendStyle }
      case 'bottom': return { type: 'scroll', bottom: 0, left: 'center', ...legendStyle }
      case 'right': return { type: 'scroll', orient: 'vertical', right: 0, top: 'middle', ...legendStyle }
      default: return fallback ? { ...fallback, ...legendStyle } : undefined
    }
  }
  const axisName = { color: c.label, fontSize: 11 }
  const labelStyle = { fontSize: 11, color: c.label }

  if (w.type === 'pie' || w.type === 'donut') {
    const y = yCols[0]
    const data = rows.map(r => {
      const name = String(r[x])
      return { name, value: Number(r[y]), itemStyle: dim(name) ? { opacity: 0.25 } : undefined }
    })
    const total = data.reduce((s, d) => s + (Number.isFinite(d.value) ? d.value : 0), 0)
    const donut = w.type === 'donut'
    const legend = legendAt({ type: 'scroll', bottom: 0 })
    const right = st.legend === 'right'
    const center = right ? ['38%', '50%'] : st.legend === 'top' ? ['50%', '55%'] : ['50%', '45%']
    return {
      categories: categoriesRaw,
      option: {
        ...base,
        tooltip: { trigger: 'item', valueFormatter: fmtFull, ...tooltipStyle },
        legend,
        // 甜甜圈中間顯示合計
        title: donut && m ? {
          text: fmt(total), subtext: '合計', left: right ? '38%' : 'center', top: st.legend === 'top' ? '46%' : '36%', textAlign: right ? 'center' : undefined,
          textStyle: { fontSize: 22, fontWeight: 700, color: c.text }, subtextStyle: { fontSize: 11, color: c.label }, itemGap: 2,
        } : undefined,
        series: [{
          type: 'pie',
          radius: donut ? (m ? ['54%', '74%'] : ['42%', '66%']) : [0, '66%'],
          center,
          minShowLabelAngle: 12,
          padAngle: m && donut ? 2 : 0,
          itemStyle: m ? { borderRadius: donut ? 6 : 3, borderColor: c.card, borderWidth: donut ? 0 : 2 } : undefined,
          // 資料標籤：預設顯示百分比；開啟 = 數值 + 百分比；關閉 = 不顯示
          label: st.dataLabels === false
            ? { show: false }
            : st.dataLabels
              ? { ...labelStyle, formatter: (p: { value: unknown; percent: number }) => `${fmt(p.value)}（${p.percent}%）` }
              : { ...labelStyle, formatter: '{d}%' },
          labelLine: m ? { length: 8, length2: 8, lineStyle: { color: c.axis } } : undefined,
          data,
        }],
      } as EChartsOption,
    }
  }

  const showGrid = st.gridLines !== false
  /** 座標軸標題：X 軸放在下方置中；Y 軸放在軸的上方（橫寫，不會和刻度數字重疊） */
  const titled = (axis: Record<string, unknown>, name: string | null | undefined, vertical: boolean, inverse = false) =>
    !name ? axis
      : vertical
        ? { ...axis, name, nameLocation: inverse ? 'start' : 'end', nameGap: 10, nameTextStyle: { ...axisName, align: 'left', padding: [0, 0, 0, -6] } }
        : { ...axis, name, nameLocation: 'middle', nameGap: 26, nameTextStyle: axisName }

  if (w.type === 'scatter') {
    const y = yCols[0]
    return {
      categories: categoriesRaw,
      option: {
        ...base,
        grid: { left: 8, right: 16, top: st.yTitle ? 26 : 16, bottom: st.xTitle ? 12 : 8, containLabel: true },
        tooltip: { trigger: 'item', ...tooltipStyle },
        xAxis: { type: 'value', name: st.xTitle || x, scale: true, nameLocation: 'middle', nameGap: 24, nameTextStyle: axisName, axisLabel: { color: c.label }, splitLine: { show: showGrid, lineStyle: { color: c.split } } },
        yAxis: { type: 'value', name: st.yTitle || y, scale: true, nameLocation: 'end', nameGap: st.yTitle ? 10 : 15, nameTextStyle: st.yTitle ? { ...axisName, align: 'left', padding: [0, 0, 0, -6] } : axisName, axisLabel: { formatter: fmt, color: c.label }, splitLine: { show: showGrid, lineStyle: { color: c.split } } },
        series: [{
          type: 'scatter', symbolSize: m ? 10 : 8,
          itemStyle: m ? { opacity: 0.8, borderColor: c.card, borderWidth: 1 } : undefined,
          label: st.dataLabels ? { show: true, position: 'top', ...labelStyle, formatter: (p: { value: number[] }) => fmt(p.value[1]) } : undefined,
          data: rows.map(r => [Number(r[x]), Number(r[y])]),
        }],
      } as EChartsOption,
    }
  }

  const categories = [...categoriesRaw.keys()]
  let series: { name: string; data: (number | null)[] }[]
  if (w.series) {
    const y = yCols[0]
    const names = [...new Set(rows.map(r => String(r[w.series!])))]
    series = names.map(n => {
      const map = new Map<string, number>()
      for (const r of rows) if (String(r[w.series!]) === n) map.set(String(r[x]), Number(r[y]))
      return { name: n, data: categories.map(k => map.get(k) ?? null) }
    })
  } else {
    series = yCols.map(y => {
      const map = new Map<string, number>()
      for (const r of rows) map.set(String(r[x]), Number(r[y]))
      return { name: y, data: categories.map(k => map.get(k) ?? null) }
    })
  }

  const horizontal = w.type === 'hbar'
  const isLine = w.type === 'line' || w.type === 'area'
  const catAxis = {
    type: 'category' as const, data: categories, inverse: horizontal,
    axisLabel: { hideOverlap: true, fontSize: 11, color: c.label, margin: m ? 10 : 8 }, axisTick: { show: false },
    axisLine: { show: !m || horizontal === false, lineStyle: { color: c.axis } },
    boundaryGap: !isLine,
  }
  const valAxis = {
    type: 'value' as const,
    axisLabel: { formatter: fmt, fontSize: 11, color: c.label },
    splitLine: { show: showGrid, lineStyle: { color: c.split, type: 'dashed' as const } },
  }
  const stacked = w.type === 'stacked' || (w.type === 'area' && !!w.series)
  const radius = (last: boolean) => (!m ? 0 : horizontal ? [0, 6, 6, 0] : stacked && !last ? 0 : [6, 6, 0, 0])
  const colorOf = (i: number) => {
    const col = c.palette[i % c.palette.length]
    return isHex(col) ? col : '#4F6BED'
  }
  const smooth = st.smooth ?? m
  // 傳統風格：圖例在右上角（單一系列也顯示，像企業看板的「指標 - Actual」）
  const legend = legendAt(!m ? { type: 'scroll', top: 0, right: 0 } : series.length > 1 ? { type: 'scroll', top: 0, left: 0 } : undefined)
  const legendTop = !!legend && (st.legend === 'top' || (st.legend == null || st.legend === 'auto'))
  const labelFor = () => {
    if (!st.dataLabels) return undefined
    if (stacked && !isLine) return { show: true, position: 'inside', fontSize: 10.5, color: '#fff', formatter: (p: { value: unknown }) => (p.value == null ? '' : fmt(p.value)) }
    return { show: true, position: horizontal ? 'right' : 'top', ...labelStyle, formatter: (p: { value: unknown }) => (p.value == null ? '' : fmt(p.value)) }
  }
  return {
    categories: categoriesRaw,
    option: {
      ...base,
      grid: {
        left: 4,
        right: st.legend === 'right' ? '24%' : st.dataLabels && horizontal ? 36 : 12,
        top: (legendTop ? 30 : st.dataLabels && !horizontal ? 20 : 12) + (st.yTitle ? 18 : 0),
        bottom: (st.legend === 'bottom' ? 28 : 4) + (st.xTitle ? 22 : 0),
        containLabel: true,
      },
      tooltip: { trigger: 'axis', valueFormatter: fmtFull, axisPointer: { type: isLine ? 'line' : 'shadow', lineStyle: { color: c.axis, type: 'dashed' }, shadowStyle: { color: rgba(isHex(c.text) ? c.text : '#000000', 0.04) } }, ...tooltipStyle },
      legend,
      xAxis: titled(horizontal ? valAxis : catAxis, st.xTitle, false),
      yAxis: titled(horizontal ? catAxis : valAxis, st.yTitle, true, horizontal),
      series: series.map((s, si) => {
        const col = colorOf(si)
        const last = si === series.length - 1
        return {
          name: s.name,
          type: isLine ? 'line' : 'bar',
          stack: stacked ? 'total' : undefined,
          data: s.data.map((v, i) => (dim(categories[i]) ? { value: v, itemStyle: { opacity: 0.25 } } : v)),
          label: labelFor(),
          // 精緻風格：平滑曲線、滑過才顯示資料點；面積用漸層；長條圓角加漸層
          smooth: isLine && smooth ? 0.35 : false,
          symbol: isLine ? 'circle' : undefined,
          showSymbol: isLine ? !m || categories.length <= 12 || !!st.dataLabels : undefined,
          symbolSize: m ? 6 : 5,
          lineStyle: isLine && m ? { width: 2.5 } : undefined,
          itemStyle: isLine
            ? (m ? { borderColor: c.card, borderWidth: 1.5 } : undefined)
            : { borderRadius: radius(last), color: m && !stacked ? (horizontal ? hGradient(col, 0.55, 1) : vGradient(col, 1, 0.55)) : undefined },
          areaStyle: w.type === 'area'
            ? (m ? { color: vGradient(col, stacked ? 0.45 : 0.35, 0.02) } : { opacity: 0.2 })
            : (w.type === 'line' && m && series.length <= 2 ? { color: vGradient(col, 0.16, 0) } : undefined),
          barMaxWidth: m ? 28 : 40,
          barGap: m ? '30%' : undefined,
          connectNulls: true,
          emphasis: { focus: series.length > 1 ? 'series' : 'none' },
        }
      }),
    } as EChartsOption,
  }
}

/** 圖表的系列名稱（給「樣式」窗格列出每個系列的顏色） */
export function chartSeriesNames(widget: WidgetSpec, result: VisualResult): string[] {
  if (widget.type === 'pie' || widget.type === 'donut') {
    const x = widget.x ?? result.columns.find(c => c.type !== 'number')?.name ?? result.columns[0]?.name
    return x ? [...new Set(result.rows.map(r => String(r[x])))].slice(0, 20) : []
  }
  if (widget.series) return [...new Set(result.rows.map(r => String(r[widget.series!])))].slice(0, 20)
  if (widget.y?.length) return widget.y
  const x = widget.x ?? result.columns.find(c => c.type !== 'number')?.name
  return result.columns.filter(c => c.type === 'number' && c.name !== x).slice(0, 1).map(c => c.name)
}
