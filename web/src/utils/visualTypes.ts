import { tr } from '@/i18n'
import type { WidgetType } from '@/api/types'

/** 視覺效果依用途分類（「視覺效果」窗格與「插入」功能區共用）。自由排版的 HTML 放最後。 */
export interface VisualTypeGroup {
  name: string
  types: { type: WidgetType; label: string; short: string }[]
}

export const visualTypeGroups: VisualTypeGroup[] = [
  { name: tr('比較'), types: [
    { type: 'bar', label: tr('群組直條圖'), short: tr('直條圖') },
    { type: 'stacked', label: tr('堆疊直條圖'), short: tr('堆疊') },
    { type: 'hbar', label: tr('橫條圖'), short: tr('橫條圖') },
    { type: 'barlist', label: tr('排行條（名稱 + 數值 + 進度條）'), short: tr('排行條') },
  ] },
  { name: tr('趨勢'), types: [
    { type: 'line', label: tr('折線圖'), short: tr('折線圖') },
    { type: 'area', label: tr('區域圖'), short: tr('區域圖') },
  ] },
  { name: tr('占比'), types: [
    { type: 'pie', label: tr('圓形圖'), short: tr('圓形圖') },
    { type: 'donut', label: tr('環圈圖'), short: tr('環圈圖') },
  ] },
  { name: tr('分布與關聯'), types: [
    { type: 'scatter', label: tr('散佈圖'), short: tr('散佈圖') },
    { type: 'heatmap', label: tr('熱力圖'), short: tr('熱力圖') },
  ] },
  { name: tr('時程'), types: [
    { type: 'gantt', label: tr('甘特圖'), short: tr('甘特圖') },
  ] },
  { name: tr('數值與明細'), types: [
    { type: 'kpi', label: tr('卡片'), short: tr('卡片') },
    { type: 'gauge', label: tr('儀表（達成率、滿意度）'), short: tr('儀表') },
    { type: 'table', label: tr('資料表'), short: tr('資料表') },
  ] },
  { name: tr('篩選與文字'), types: [
    { type: 'slicer', label: tr('交叉分析篩選器'), short: tr('篩選器') },
    { type: 'text', label: tr('文字方塊（標題、標籤）'), short: tr('文字方塊') },
  ] },
  { name: tr('自由排版'), types: [
    { type: 'html', label: tr('HTML 區塊（自由排版）'), short: tr('HTML 區塊') },
  ] },
]

export const visualTypes = visualTypeGroups.flatMap(g => g.types)
