import type { WidgetType } from '@/api/types'

/** 視覺效果依用途分類（「視覺效果」窗格與「插入」功能區共用）。自由排版的 HTML 放最後。 */
export interface VisualTypeGroup {
  name: string
  types: { type: WidgetType; label: string; short: string }[]
}

export const visualTypeGroups: VisualTypeGroup[] = [
  { name: '比較', types: [
    { type: 'bar', label: '群組直條圖', short: '直條圖' },
    { type: 'stacked', label: '堆疊直條圖', short: '堆疊' },
    { type: 'hbar', label: '橫條圖', short: '橫條圖' },
    { type: 'barlist', label: '排行條（名稱 + 數值 + 進度條）', short: '排行條' },
  ] },
  { name: '趨勢', types: [
    { type: 'line', label: '折線圖', short: '折線圖' },
    { type: 'area', label: '區域圖', short: '區域圖' },
  ] },
  { name: '占比', types: [
    { type: 'pie', label: '圓形圖', short: '圓形圖' },
    { type: 'donut', label: '環圈圖', short: '環圈圖' },
  ] },
  { name: '分布與關聯', types: [
    { type: 'scatter', label: '散佈圖', short: '散佈圖' },
    { type: 'heatmap', label: '熱力圖', short: '熱力圖' },
  ] },
  { name: '時程', types: [
    { type: 'gantt', label: '甘特圖', short: '甘特圖' },
  ] },
  { name: '數值與明細', types: [
    { type: 'kpi', label: '卡片', short: '卡片' },
    { type: 'gauge', label: '儀表（達成率、滿意度）', short: '儀表' },
    { type: 'table', label: '資料表', short: '資料表' },
  ] },
  { name: '篩選與文字', types: [
    { type: 'slicer', label: '交叉分析篩選器', short: '篩選器' },
    { type: 'text', label: '文字方塊（標題、標籤）', short: '文字方塊' },
  ] },
  { name: '自由排版', types: [
    { type: 'html', label: 'HTML 區塊（自由排版）', short: 'HTML 區塊' },
  ] },
]

export const visualTypes = visualTypeGroups.flatMap(g => g.types)
