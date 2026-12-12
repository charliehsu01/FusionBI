/**
 * 網站的基底路徑。
 * 後端回傳 index.html 時會把 <base href> 換成實際路徑，例如 IIS 虛擬目錄 /FusionBI/，
 * 所以同一份建置結果放在站台根目錄或子目錄都能用，不需要重新建置。
 */
export const BASE = new URL(document.baseURI).pathname.replace(/\/?$/, '/')

/** '/api/x' → '{BASE}api/x' */
export const withBase = (path: string) => BASE + path.replace(/^\//, '')

/** 完整網址（給「複製連結」用） */
export const absoluteUrl = (path: string) => window.location.origin + withBase(path)
