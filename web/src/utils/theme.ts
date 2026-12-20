import type { ComputedRef, InjectionKey } from 'vue'
import type { ReportTheme } from '@/api/types'
import { PALETTE } from './format'

/** 報表畫面提供給視覺效果的主題（ReportCanvas provide，ChartVisual 等 inject） */
export const THEME_KEY: InjectionKey<ComputedRef<ReportTheme | undefined>> = Symbol('reportTheme')

const COLOR = /^#(?:[0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/i
export const isColor = (v: unknown): v is string => typeof v === 'string' && COLOR.test(v)

/** #RGB / #RRGGBB / #RRGGBBAA → rgba()（ECharts 用；CSS 端用 color-mix） */
export function rgba(hex: string, alpha: number): string {
  let h = hex.slice(1)
  if (h.length === 3) h = h.split('').map(c => c + c).join('')
  const n = (i: number) => parseInt(h.slice(i, i + 2), 16)
  return `rgba(${n(0)}, ${n(2)}, ${n(4)}, ${alpha})`
}

/** 主題 → CSS 變數（只輸出有效顏色）。視覺效果的樣式以 var(--rt-*, 預設值) 取用。 */
export function themeVars(theme?: ReportTheme | null): Record<string, string> {
  if (!theme) return {}
  const vars: Record<string, string> = {}
  if (isColor(theme.background)) vars['--rt-bg'] = theme.background
  if (isColor(theme.card)) vars['--rt-card'] = theme.card
  if (isColor(theme.text)) {
    vars['--rt-text'] = theme.text
    vars['--rt-text-2'] = `color-mix(in srgb, ${theme.text} 68%, transparent)`
    vars['--rt-line'] = `color-mix(in srgb, ${theme.text} 22%, transparent)`
    vars['--rt-line-2'] = `color-mix(in srgb, ${theme.text} 7%, transparent)`
  }
  const accent = isColor(theme.accent) ? theme.accent : theme.palette?.find(isColor)
  if (accent) vars['--rt-accent'] = accent
  if (typeof theme.radius === 'number' && theme.radius >= 0 && theme.radius <= 24) vars['--rt-radius'] = `${theme.radius}px`
  return vars
}

/** 圖表用的顏色 */
export function chartColors(theme?: ReportTheme | null) {
  const palette = (theme?.palette ?? []).filter(isColor)
  const text = isColor(theme?.text) ? theme!.text! : undefined
  return {
    palette: palette.length ? palette : PALETTE,
    text: text ?? '#252423',
    label: text ? rgba(text, 0.7) : '#605E5C',
    axis: text ? rgba(text, 0.3) : '#C8C6C4',
    split: text ? rgba(text, 0.12) : '#EDEBE9',
    accent: isColor(theme?.accent) ? theme!.accent! : (palette[0] ?? '#118DFF'),
    card: isColor(theme?.card) ? theme!.card! : '#FFFFFF',
  }
}

export interface ThemePreset { name: string; theme: ReportTheme | null }

/** 主題編輯器的預設組合 */
export const THEME_PRESETS: ThemePreset[] = [
  { name: '預設', theme: null },
  { name: '深色', theme: { background: '#1B1A19', card: '#252423', text: '#F3F2F1', accent: '#F2C811', palette: ['#4CC2FF', '#F2C811', '#FF8C5A', '#B4A0FF', '#3DD68C', '#FF6F91'], radius: 6 } },
  { name: '海洋', theme: { background: '#EEF4FA', card: '#FFFFFF', text: '#0B2545', accent: '#0F6CBD', palette: ['#0F6CBD', '#2BB0C9', '#8BC6EC', '#13315C', '#F29E4C', '#6C8EAD'], radius: 10 } },
  { name: '森林', theme: { background: '#F1F5EE', card: '#FFFFFF', text: '#1E3A23', accent: '#2E7D32', palette: ['#2E7D32', '#81B214', '#C9A227', '#4E8D7C', '#A1C181', '#6D4C41'], radius: 8 } },
  { name: '暖陽', theme: { background: '#FFF8F0', card: '#FFFFFF', text: '#3D2B1F', accent: '#E8590C', palette: ['#E8590C', '#F59F00', '#D6336C', '#9C6644', '#FFC078', '#5C7CFA'], radius: 12 } },
  { name: '極簡', theme: { background: '#FFFFFF', card: '#FAFAFA', text: '#111111', accent: '#111111', palette: ['#111111', '#6B6B6B', '#A3A3A3', '#D4D4D4', '#E8590C'], radius: 0 } },
]
