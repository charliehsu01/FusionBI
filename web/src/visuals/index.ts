import { tr } from '@/i18n'
import type { BuildResult, ComponentContext } from './common'
import { heatmap } from './heatmap'
import { gantt } from './gantt'
import { gauge } from './gauge'
import { barlist } from './barlist'

export type { BuildResult, ComponentContext, ComponentColors } from './common'

/** 內建組件的繪圖：type → ECharts 設定。新增組件時在這裡登記（後端 VisualComponents 也要登記）。 */
const builders: Record<string, (ctx: ComponentContext) => BuildResult> = { heatmap, gantt, gauge, barlist }

export const isComponentType = (type: string) => type in builders

export function buildComponent(ctx: ComponentContext): BuildResult {
  const b = builders[ctx.widget.type]
  if (!b) return { error: tr('不支援的組件：{0}', ctx.widget.type) }
  try {
    return b(ctx)
  } catch (e) {
    return { error: tr('繪製失敗：') + (e instanceof Error ? e.message : String(e)) }
  }
}
