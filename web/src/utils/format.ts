import { tr, dateLocale } from '@/i18n'
import type { Row, Scalar, ValueFormat } from '@/api/types'

const nf = new Intl.NumberFormat(dateLocale, { maximumFractionDigits: 2 })
const compact = new Intl.NumberFormat(dateLocale, { notation: 'compact', maximumFractionDigits: 1 })

export function formatValue(v: Scalar | undefined, format?: ValueFormat | string, short = false): string {
  if (v === null || v === undefined || v === '') return tr('(空白)')
  if (typeof v !== 'number') return String(v)
  switch (format) {
    case 'percent':
      return (v * 100).toFixed(1) + '%'
    case 'currency':
      return '$' + (short ? compact.format(v) : nf.format(Math.round(v)))
    default:
      return short ? compact.format(v) : nf.format(v)
  }
}

/** 從欄位名稱推測格式（表格用） */
export function guessFormat(column: string, fallback?: string): string | undefined {
  if (/率|rate|ratio|pct|percent|margin_rate/i.test(column)) return 'percent'
  if (/營收|金額|毛利|銷售額|revenue|amount|sales|profit|price|cost|aov/i.test(column)) return 'currency'
  return fallback
}

export function toCsv(columns: string[], rows: Row[]): string {
  const esc = (v: Scalar | undefined) => {
    if (v === null || v === undefined) return ''
    const s = String(v)
    return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s
  }
  return [columns.map(esc).join(','), ...rows.map(r => columns.map(c => esc(r[c])).join(','))].join('\n')
}

export function download(filename: string, text: string, mime = 'text/csv;charset=utf-8') {
  const blob = new Blob(['﻿' + text], { type: mime }) // BOM：讓 Excel 正確顯示中文
  const a = document.createElement('a')
  a.href = URL.createObjectURL(blob)
  a.download = filename
  a.click()
  setTimeout(() => URL.revokeObjectURL(a.href), 1000)
}

export function timeAgo(iso: string): string {
  const s = (Date.now() - new Date(iso).getTime()) / 1000
  if (s < 60) return tr('剛剛')
  if (s < 3600) return tr('{0} 分鐘前', Math.floor(s / 60))
  if (s < 86400) return tr('{0} 小時前', Math.floor(s / 3600))
  return new Date(iso).toLocaleDateString(dateLocale)
}

/** Power BI 預設主題色 */
export const PALETTE = ['#118DFF', '#12239E', '#E66C37', '#6B007B', '#E044A7', '#744EC2', '#D9B300', '#D64550', '#197278', '#1AAB40']
