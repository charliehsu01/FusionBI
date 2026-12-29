/**
 * 多語系：繁體中文（原文）、簡體中文、英文。
 *
 * 程式裡直接寫繁中原文：tr('建立報表')、tr('已用 {0} / {1}', used, quota)。
 * 繁中不需要翻譯檔；zh-CN.ts、en.ts 以繁中原文為 key，找不到翻譯就顯示繁中原文。
 * 切換語系會重新載入頁面（所有文字、日期格式一次換好）。
 *
 * 語系決定順序：網址 ?lang=（發佈 / 嵌入畫面用）→ 使用者切換過的（存在這個瀏覽器）→ 瀏覽器語言。
 */
import en from './en'
import zhCN from './zh-CN'

export type Locale = 'zh-TW' | 'zh-CN' | 'en'

export const LOCALES: { id: Locale; label: string; short: string }[] = [
  { id: 'zh-TW', label: '繁體中文', short: '繁' },
  { id: 'zh-CN', label: '简体中文', short: '简' },
  { id: 'en', label: 'English', short: 'EN' },
]

const STORAGE_KEY = 'fusionbi.lang'

/** 把各種寫法（zh-Hant、zh_TW、en-US…）對應到支援的語系 */
export function normalizeLocale(value?: string | null): Locale | undefined {
  const v = (value ?? '').trim().toLowerCase().replace('_', '-')
  if (!v) return undefined
  if (v === 'zh-cn' || v === 'zh-sg' || v.startsWith('zh-hans') || v === 'cn' || v === 'sc') return 'zh-CN'
  if (v.startsWith('zh') || v === 'tw' || v === 'tc') return 'zh-TW'
  if (v.startsWith('en')) return 'en'
  return undefined
}

function fromUrl(): Locale | undefined {
  try { return normalizeLocale(new URLSearchParams(window.location.search).get('lang')) } catch { return undefined }
}

function fromStorage(): Locale | undefined {
  try { return normalizeLocale(localStorage.getItem(STORAGE_KEY)) } catch { return undefined }
}

function fromBrowser(): Locale {
  const list = typeof navigator !== 'undefined' ? (navigator.languages?.length ? navigator.languages : [navigator.language]) : []
  for (const l of list) {
    const n = normalizeLocale(l)
    if (n) return n
  }
  return 'en'
}

export const locale: Locale = fromUrl() ?? fromStorage() ?? fromBrowser()

/** 日期、數字格式用的 locale（Intl） */
export const dateLocale = locale === 'en' ? 'en-US' : locale

const dict: Record<string, string> = locale === 'en' ? en : locale === 'zh-CN' ? zhCN : {}

/** 同一個原文在不同地方意思不同時用：先找「情境|原文」，找不到再用一般的翻譯 */
export function trc(context: string, s: string, ...args: unknown[]): string {
  const key = `${context}|${s}`
  return key in dict ? tr(key, ...args) : tr(s, ...args)
}

/** 翻譯：s 是繁中原文；{0}、{1}… 依序換成後面的參數 */
export function tr(s: string, ...args: unknown[]): string {
  const text = dict[s] ?? s
  return args.length ? text.replace(/\{(\d+)\}/g, (m, i) => (Number(i) < args.length ? String(args[Number(i)] ?? '') : m)) : text
}

/** 切換語系：記在這個瀏覽器，重新載入頁面（網址上的 ?lang= 一併拿掉，免得蓋過選擇） */
export function setLocale(next: Locale) {
  try { localStorage.setItem(STORAGE_KEY, next) } catch { /* 瀏覽器不允許儲存時只套用這一次 */ }
  const url = new URL(window.location.href)
  if (url.searchParams.has('lang')) {
    url.searchParams.set('lang', next)
  }
  window.location.replace(url.toString())
}

if (typeof document !== 'undefined') document.documentElement.lang = locale === 'zh-TW' ? 'zh-Hant-TW' : locale === 'zh-CN' ? 'zh-Hans-CN' : 'en'
