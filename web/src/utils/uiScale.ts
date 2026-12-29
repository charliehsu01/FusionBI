import { ref } from 'vue'

/**
 * 介面大小：寬螢幕（例如 27 吋 2560、帶魚螢幕 3440）上，14px 的字實際看起來很小，
 * 所以依視窗寬度自動放大整個介面（CSS zoom）；使用者也可以在右上角的選單自己選。
 * 選擇存在這個瀏覽器。畫面裡用到 vh / vw 的地方改用 var(--vh) / var(--vw)，放大後才不會超出視窗。
 */
export type UiScale = 'auto' | '1' | '1.1' | '1.25' | '1.4'

const KEY = 'fusionbi.uiScale'
export const UI_SCALES: { id: UiScale; label: string }[] = [
  { id: 'auto', label: '自動' },
  { id: '1', label: '100%' },
  { id: '1.1', label: '110%' },
  { id: '1.25', label: '125%' },
  { id: '1.4', label: '140%' },
]

function stored(): UiScale {
  try {
    const v = localStorage.getItem(KEY) as UiScale | null
    return v && UI_SCALES.some(s => s.id === v) ? v : 'auto'
  } catch { return 'auto' }
}

export const uiScale = ref<UiScale>(stored())

/** 自動：一般筆電與 1920 螢幕維持 100%，更寬才逐步放大 */
export function autoZoom(width: number): number {
  if (width >= 3000) return 1.35
  if (width >= 2400) return 1.25
  if (width >= 2000) return 1.12
  return 1
}

export function currentZoom(): number {
  return uiScale.value === 'auto' ? autoZoom(window.innerWidth) : Number(uiScale.value)
}

function apply() {
  const z = currentZoom()
  const root = document.documentElement
  root.style.setProperty('--ui-zoom', String(z))
  // 被 zoom 放大之後，1vh 也會跟著放大；除回來才是真正的視窗高度
  root.style.setProperty('--vh', `calc(1vh / ${z})`)
  root.style.setProperty('--vw', `calc(1vw / ${z})`)
  ;(root.style as CSSStyleDeclaration & { zoom: string }).zoom = z === 1 ? '' : String(z)
}

/** 滑鼠座標、getBoundingClientRect 是畫面上的實際像素；要拿來設定 CSS 位置或大小時先除以縮放倍率 */
export const toCss = (v: number) => v / currentZoom()

export function setUiScale(v: UiScale) {
  uiScale.value = v
  try { localStorage.setItem(KEY, v) } catch { /* 無痕模式：只套用這次 */ }
  apply()
}

export function initUiScale() {
  apply()
  let t: number | undefined
  window.addEventListener('resize', () => {
    if (uiScale.value !== 'auto') return
    clearTimeout(t)
    t = window.setTimeout(apply, 150)
  })
}
