// 打包成 vendor/fusion-visuals.js（IIFE），給匯出的獨立 HTML 使用：window.FusionVisuals
import { buildComponent, isComponentType } from './index'
import { buildTableModel, TABLE_CSS, tableHtml, type CellFormatter } from './table'
import { buildChartOption } from './chart'
import { chartColors, isModern } from '@/utils/theme'
import type { VisualResult, WidgetSpec } from '@/api/types'

;(globalThis as unknown as { FusionVisuals: unknown }).FusionVisuals = {
  build: buildComponent,
  supports: isComponentType,
  /** 表格（含 tableStyle：分組合併、長條、增減、燈號）→ HTML */
  table: (widget: WidgetSpec, result: VisualResult, fmt: CellFormatter) => tableHtml(buildTableModel(widget, result, fmt)),
  tableCss: TABLE_CSS,
  /** 一般圖表（長條、折線、圓餅…，含「樣式」窗格的設定）→ ECharts 設定，和報表畫面同一份程式 */
  chart: buildChartOption,
  chartColors,
  isModern,
}
