import { tr } from '@/i18n'
import { ref, shallowRef } from 'vue'
import { api } from '@/api/client'
import type { Json, VisualComponentDef, WidgetSpec, WidgetType } from '@/api/types'
import { isComponentType } from '@/visuals'

/** 內建組件定義（後端 /api/visuals），整個 App 共用一份 */
const defs = shallowRef<VisualComponentDef[]>([])
const error = ref<string>()
let loading: Promise<void> | undefined

function load() {
  error.value = undefined
  loading = api.visualComponents()
    .then(d => { defs.value = d })
    .catch((e: unknown) => {
      loading = undefined
      const status = (e as { status?: number })?.status
      error.value = status === 404 || /404|not found/i.test(String((e as Error)?.message ?? e))
        ? tr('後端還是舊版本（沒有組件定義）。請重新啟動：bash restart.sh')
        : tr('讀不到組件定義：') + ((e as Error)?.message ?? String(e))
    })
}

export function useComponents() {
  if (!loading && !defs.value.length) load()
  return {
    defs,
    error,
    reload: load,
    find: (type?: WidgetType) => defs.value.find(d => d.type === type),
  }
}

export const isComponent = (type?: WidgetType) => !!type && isComponentType(type)

/** 設定目前的值（沒設定 = 預設值） */
export function optionValue(w: WidgetSpec, def: VisualComponentDef, name: string): Json | undefined {
  const v = w.options?.[name]
  return v === undefined || v === null ? def.options.find(o => o.name === name)?.default ?? undefined : v
}

/** 設定 visibleWhen（"scale=diverging"）是否成立 */
export function optionVisible(w: WidgetSpec, def: VisualComponentDef, visibleWhen?: string | null) {
  if (!visibleWhen) return true
  const [k, v] = visibleWhen.split('=')
  return String(optionValue(w, def, k)) === v
}

/** 寫入設定：等於預設值或清空時移除，規格保持乾淨 */
export function setOption(w: WidgetSpec, def: VisualComponentDef, name: string, value: Json | undefined) {
  const o = def.options.find(x => x.name === name)
  const next = { ...(w.options ?? {}) }
  if (value === undefined || value === null || value === '' || (o?.default !== undefined && o.default === value)) delete next[name]
  else next[name] = value
  w.options = Object.keys(next).length ? next : null
}
