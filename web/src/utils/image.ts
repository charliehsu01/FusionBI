import { tr } from '@/i18n'
/**
 * 把使用者貼上 / 拖曳的圖片在瀏覽器縮小成 JPEG data URL：
 * 長邊最多 1568px（模型看圖的建議上限，再大只是多花 token），透明背景補白色。
 */
export const MAX_IMAGES = 4
const MAX_SIDE = 1568
const MAX_INPUT_BYTES = 20 * 1024 * 1024

export async function imageToDataUrl(file: Blob): Promise<string> {
  if (!file.type.startsWith('image/')) throw new Error(tr('只能附加圖片檔'))
  if (file.size > MAX_INPUT_BYTES) throw new Error(tr('圖片太大（上限 20 MB）'))
  const bitmap = await createImageBitmap(file)
  try {
    const scale = Math.min(1, MAX_SIDE / Math.max(bitmap.width, bitmap.height))
    const w = Math.max(1, Math.round(bitmap.width * scale))
    const h = Math.max(1, Math.round(bitmap.height * scale))
    const canvas = document.createElement('canvas')
    canvas.width = w
    canvas.height = h
    const ctx = canvas.getContext('2d')
    if (!ctx) throw new Error(tr('瀏覽器無法處理圖片'))
    ctx.fillStyle = '#FFFFFF'
    ctx.fillRect(0, 0, w, h)
    ctx.drawImage(bitmap, 0, 0, w, h)
    return canvas.toDataURL('image/jpeg', 0.85)
  } finally {
    bitmap.close()
  }
}

/** 從貼上 / 拖曳事件取出圖片檔 */
export function imagesFrom(data: DataTransfer | null): File[] {
  if (!data) return []
  const files = [...data.files].filter(f => f.type.startsWith('image/'))
  if (files.length) return files
  return [...data.items].filter(i => i.kind === 'file' && i.type.startsWith('image/')).map(i => i.getAsFile()).filter((f): f is File => !!f)
}
