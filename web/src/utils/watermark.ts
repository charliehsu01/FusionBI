import { reactive } from 'vue'

/** 快照浮水印（管理員在「設定 → 快照」設定，登入前就會從 /api/auth/me 取得）。 */
export const DEFAULT_WATERMARK = '{site} · {time} · {user}'
export const DEFAULT_WATERMARK_SIZE = 15
export const WATERMARK_SIZE = { min: 10, max: 40 }

/** 把浮水印範本換成實際文字 */
export function fillWatermark(tpl: string, v: { site: string; time: string; user: string; report: string }) {
  return tpl.replace(/\{site\}/g, v.site).replace(/\{time\}/g, v.time).replace(/\{user\}/g, v.user).replace(/\{report\}/g, v.report).trim()
}

/** 斜向重複的浮水印背景（SVG data URL）；磚塊大小跟著文字長度與字級放大，長文字不會被切掉 */
export function watermarkImage(text: string, size = DEFAULT_WATERMARK_SIZE, opacity = 0.09) {
  if (!text) return 'none'
  const esc = text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
  const len = [...text].reduce((n, c) => n + (c.charCodeAt(0) > 0x2e80 ? 1 : 0.56), 0) * size
  const w = Math.max(240, Math.round(len * 0.95 + size * 5))
  const h = Math.round(Math.max(130, w * 0.5))
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}"><text x="${w / 2}" y="${h / 2}" text-anchor="middle" dominant-baseline="middle" transform="rotate(-24 ${w / 2} ${h / 2})" font-family="Segoe UI, PingFang TC, Microsoft JhengHei, sans-serif" font-size="${size}" fill="#252423" fill-opacity="${opacity}">${esc}</text></svg>`
  return `url("data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}")`
}

/** 目前的浮水印設定：文字範本（空字串 = 不加）與字的大小 */
export const snapshotMark = reactive({ watermark: DEFAULT_WATERMARK, size: DEFAULT_WATERMARK_SIZE })

export function applySnapshotMark(s?: { watermark?: string | null; watermarkSize?: number | null } | null) {
  if (!s) return
  snapshotMark.watermark = s.watermark ?? DEFAULT_WATERMARK
  snapshotMark.size = s.watermarkSize ?? DEFAULT_WATERMARK_SIZE
}
