import { tr } from '@/i18n'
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
  const vars: Record<string, string> = {}
  // classic：回到較樸素的樣式（直角、細陰影、白底、較緊密）；modern 用元件裡的預設值
  if (theme?.look === 'classic') {
    vars['--rt-radius'] = '0px'
    vars['--rt-pad'] = '8px 10px'
    vars['--rt-shadow'] = '0 1px 2px rgba(0, 0, 0, 0.08)'
    vars['--rt-gap'] = '12px'
    vars['--rt-bg'] = '#FFFFFF'
    vars['--rt-page-pad'] = '14px'
    // 企業看板的樣子：細框面板、灰色橫條標題、表格的灰色長條與分組底色
    vars['--rt-border'] = '1px solid #D9D9D9'
    vars['--rt-bar'] = '#A6A6A6'
    vars['--rt-bar-radius'] = '0px'
    vars['--rt-band'] = '#EFEFEF'
    vars['--rt-group'] = '#E4E4E4'
    vars['--rt-soft-bg'] = 'linear-gradient(90deg, #BFC3D6 0, #BFC3D6 34%, #D9D9D9 34%, #E4E4E4 100%)'
    vars['--rt-soft-shadow'] = 'none'
  }
  if (!theme) return vars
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

/** 是否使用精緻風格（預設） */
export const isModern = (theme?: ReportTheme | null) => theme?.look !== 'classic'

/** 精緻風格的預設配色（柔和、彼此好區分） */
export const MODERN_PALETTE = ['#4F6BED', '#45B5A4', '#F2B544', '#E8744A', '#8E6CE8', '#3FA7E0', '#E25C8A', '#7CBF63']

/** 圖表用的顏色 */
export function chartColors(theme?: ReportTheme | null) {
  const palette = (theme?.palette ?? []).filter(isColor)
  const text = isColor(theme?.text) ? theme!.text! : undefined
  const modern = isModern(theme)
  const fallback = modern ? MODERN_PALETTE : PALETTE
  return {
    palette: palette.length ? palette : fallback,
    text: text ?? (modern ? '#1D2433' : '#252423'),
    label: text ? rgba(text, 0.7) : (modern ? '#667085' : '#605E5C'),
    axis: text ? rgba(text, 0.3) : (modern ? '#D0D5DD' : '#C8C6C4'),
    split: text ? rgba(text, 0.12) : (modern ? '#EAECF0' : '#EDEBE9'),
    accent: isColor(theme?.accent) ? theme!.accent! : (palette[0] ?? fallback[0]),
    card: isColor(theme?.card) ? theme!.card! : '#FFFFFF',
  }
}

export interface ThemePreset { name: string; theme: ReportTheme | null }

/** 主題編輯器的預設組合 */
export const THEME_PRESETS: ThemePreset[] = [
  { name: tr('預設'), theme: null },
  { name: tr('靛藍'), theme: { background: '#F4F6FB', card: '#FFFFFF', text: '#1D2433', accent: '#4F46E5', palette: ['#4F6BED', '#5BC5B5', '#F2B544', '#E8744A', '#A78BFA', '#3FA7E0'], radius: 14 } },
  { name: tr('繽紛'), theme: { background: '#F7F5FC', card: '#FFFFFF', text: '#1F1B2D', accent: '#D6336C', palette: ['#D6336C', '#7C3AED', '#F59E0B', '#3B82F6', '#10B981', '#EF4444'], radius: 14 } },
  { name: tr('晨橘'), theme: { background: '#FBF8F4', card: '#FFFFFF', text: '#2B2118', accent: '#EA6A1F', palette: ['#F08A24', '#6366F1', '#14B8A6', '#EC4899', '#EAB308', '#64748B'], radius: 14 } },
  { name: tr('紫羅蘭'), theme: { background: '#F6F5FD', card: '#FFFFFF', text: '#221E3A', accent: '#6D5BD0', palette: ['#6D5BD0', '#9B8AFB', '#C4B8FF', '#F6B44C', '#53B9AB', '#E6798A'], radius: 14 } },
  { name: tr('深色'), theme: { background: '#1B1A19', card: '#252423', text: '#F3F2F1', accent: '#F2C811', palette: ['#4CC2FF', '#F2C811', '#FF8C5A', '#B4A0FF', '#3DD68C', '#FF6F91'], radius: 6 } },
  { name: tr('海洋'), theme: { background: '#EEF4FA', card: '#FFFFFF', text: '#0B2545', accent: '#0F6CBD', palette: ['#0F6CBD', '#2BB0C9', '#8BC6EC', '#13315C', '#F29E4C', '#6C8EAD'], radius: 10 } },
  { name: tr('森林'), theme: { background: '#F1F5EE', card: '#FFFFFF', text: '#1E3A23', accent: '#2E7D32', palette: ['#2E7D32', '#81B214', '#C9A227', '#4E8D7C', '#A1C181', '#6D4C41'], radius: 8 } },
  { name: tr('暖陽'), theme: { background: '#FFF8F0', card: '#FFFFFF', text: '#3D2B1F', accent: '#E8590C', palette: ['#E8590C', '#F59F00', '#D6336C', '#9C6644', '#FFC078', '#5C7CFA'], radius: 12 } },
  { name: tr('極簡'), theme: { background: '#FFFFFF', card: '#FAFAFA', text: '#111111', accent: '#111111', palette: ['#111111', '#6B6B6B', '#A3A3A3', '#D4D4D4', '#E8590C'], radius: 0 } },
]
