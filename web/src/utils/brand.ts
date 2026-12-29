import { tr } from '@/i18n'
import { reactive } from 'vue'
import { withBase } from './base'

/** 品牌：網站名稱與圖示（管理員在「設定 → 品牌」設定，登入前就會從 /api/auth/me 取得）。 */
export interface Branding {
  name: string
  /** 內建圖示代號，或 'custom'（上傳的 logo） */
  icon: string
  logoVersion?: string | null
  hasCustomLogo?: boolean
}

export interface BrandPreset {
  id: string
  label: string
  desc: string
  /** 24×24 的 SVG 內容（不含外層 <svg>） */
  body: string
}

/** 內建圖示：都是簡單的幾何圖形，換成任何公司名稱都適用。 */
export const BRAND_PRESETS: BrandPreset[] = [
  {
    id: 'bars', label: tr('長條圖'), desc: tr('預設'),
    body: '<rect x="2" y="12" width="5" height="10" rx="1" fill="#F2C811"/><rect x="9.5" y="6" width="5" height="16" rx="1" fill="#F2C811" opacity=".85"/><rect x="17" y="2" width="5" height="20" rx="1" fill="#F2C811" opacity=".7"/>',
  },
  {
    id: 'fusion', label: tr('融合圓'), desc: tr('兩個資料來源交會'),
    body: '<circle cx="9" cy="12" r="6.5" fill="#378ADD" opacity=".9"/><circle cx="15" cy="12" r="6.5" fill="#5DCAA5" opacity=".85"/>',
  },
  {
    id: 'layers', label: tr('資料層'), desc: tr('多層資料疊合'),
    body: '<path d="M12 3 21 8 12 13 3 8Z" fill="#7F77DD"/><path d="M3 12 12 17 21 12" fill="none" stroke="#AFA9EC" stroke-width="2" stroke-linejoin="round"/><path d="M3 16 12 21 21 16" fill="none" stroke="#CECBF6" stroke-width="2" stroke-linejoin="round"/>',
  },
  {
    id: 'trend', label: tr('趨勢線'), desc: tr('方形徽章'),
    body: '<rect x="2" y="2" width="20" height="20" rx="5" fill="#1D9E75"/><path d="M6 16 10 11 13 14 18 7" fill="none" stroke="#fff" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/><circle cx="18" cy="7" r="1.6" fill="#fff"/>',
  },
  {
    id: 'donut', label: tr('環圈'), desc: tr('占比、指標感'),
    body: '<circle cx="12" cy="12" r="8" fill="none" stroke="#B3B3B3" stroke-width="4"/><path d="M12 4a8 8 0 0 1 7.6 10.5" fill="none" stroke="#EF9F27" stroke-width="4"/><path d="M19.6 14.5A8 8 0 0 1 9 19.4" fill="none" stroke="#D85A30" stroke-width="4"/>',
  },
  {
    id: 'nodes', label: tr('節點網'), desc: tr('多來源連到中心'),
    body: '<path d="M6 7 12 12 18 6M12 12 8 18M12 12 18 17" stroke="#85B7EB" stroke-width="1.6" fill="none"/><circle cx="12" cy="12" r="3.2" fill="#378ADD"/><circle cx="6" cy="7" r="2.2" fill="#85B7EB"/><circle cx="18" cy="6" r="2.2" fill="#85B7EB"/><circle cx="8" cy="18" r="2.2" fill="#85B7EB"/><circle cx="18" cy="17" r="2.2" fill="#85B7EB"/>',
  },
]

export const presetSvg = (id: string) => {
  const p = BRAND_PRESETS.find(x => x.id === id) ?? BRAND_PRESETS[0]
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">${p.body}</svg>`
}

/** 目前的品牌（全站共用，改設定後立即生效） */
export const brand = reactive<Branding>({ name: 'FusionBI', icon: 'bars' })

/** 圖示網址：上傳的 logo 走 /api/auth/logo（帶版本號讓瀏覽器換圖後重新抓），內建圖示用 data URL */
export function brandIconUrl(b: Branding = brand) {
  if (b.icon === 'custom' && b.logoVersion) return withBase(`api/auth/logo?v=${encodeURIComponent(b.logoVersion)}`)
  return 'data:image/svg+xml,' + encodeURIComponent(presetSvg(b.icon))
}

/**
 * 分頁小圖示（favicon）網址：由後端回傳 PNG，因為 Safari 不支援 SVG 的分頁圖示（會改顯示網址第一個字母）。
 * 版本號跟著圖示改變，換圖示後瀏覽器會重新抓。上傳的 logo 原樣回傳（SVG 在 Safari 仍會顯示字母，建議上傳 PNG）。
 */
export function brandFaviconUrl(b: Branding = brand) {
  return withBase(`api/auth/favicon?v=${encodeURIComponent(b.icon === 'custom' ? `custom-${b.logoVersion ?? ''}` : b.icon)}`)
}

let pageTitle = ''

/** 瀏覽器分頁標題：「頁面 · 網站名稱」 */
export function setPageTitle(title?: string) {
  pageTitle = title ?? pageTitle
  document.title = pageTitle ? `${pageTitle} · ${brand.name}` : brand.name
}

/** 套用品牌：名稱、分頁標題、分頁小圖示（favicon） */
export function applyBrand(b?: Partial<Branding> | null) {
  if (b) Object.assign(brand, { name: b.name || 'FusionBI', icon: b.icon || 'bars', logoVersion: b.logoVersion ?? null, hasCustomLogo: !!b.hasCustomLogo })
  for (const rel of ['icon', 'apple-touch-icon']) {
    let link = document.querySelector<HTMLLinkElement>(`link[rel="${rel}"]`)
    if (!link) {
      link = document.createElement('link')
      link.rel = rel
      document.head.appendChild(link)
    }
    link.removeAttribute('type')
    link.href = brandFaviconUrl()
  }
  setPageTitle()
}
