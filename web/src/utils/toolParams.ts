import type { Json } from '@/api/types'

/** MCP tool 的一個參數（由 inputSchema 產生），value 一律以字串編輯 */
export interface ToolParam {
  name: string
  type: string
  description?: string
  required: boolean
  /** inputSchema 的 enum（下拉選單） */
  options?: string[]
  value: string
}

interface SchemaProp { type?: string | string[]; description?: string; enum?: unknown[]; format?: string }

/** 日期類參數：名稱或說明看起來是日期，或 schema 標成 date */
export function isDateParam(p: Pick<ToolParam, 'name' | 'description'> & { format?: string }): boolean {
  return p.format === 'date' || /date|日期/i.test(p.name) || /YYYY-MM-DD/.test(p.description ?? '')
}

/** 依 inputSchema 產生參數清單；開始 / 結束類參數排前面，其次必填，再來其他 */
export function toolParams(
  d: { inputSchema?: Json | null; defaultArgs?: Record<string, Json> | null },
  values: Record<string, Json> = {},
): ToolParam[] {
  const schema = (d.inputSchema ?? {}) as { properties?: Record<string, SchemaProp>; required?: string[] }
  const props = schema.properties ?? {}
  const required = new Set(schema.required ?? [])
  const rank = (n: string) => (/start|from|begin|開始/i.test(n) ? 0 : /end|to|結束/i.test(n) ? 1 : required.has(n) ? 2 : 3)
  return Object.entries(props)
    .sort((a, b) => rank(a[0]) - rank(b[0]))
    .map(([name, p]) => {
      const v = name in values ? values[name] : d.defaultArgs?.[name]
      const type = (Array.isArray(p.type) ? p.type.find(t => t !== 'null') : p.type) ?? 'string'
      return {
        name,
        type: p.format === 'date' ? 'date' : type,
        description: p.description,
        required: required.has(name),
        options: Array.isArray(p.enum) ? p.enum.map(String) : undefined,
        value: v === undefined || v === null ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v),
      }
    })
}

/** 還沒填的必填參數 */
export function missingParams(params: ToolParam[]): ToolParam[] {
  return params.filter(p => p.required && !p.value.trim())
}

export function parseParamValue(p: ToolParam): Json {
  const v = p.value.trim()
  if (p.type === 'number' || p.type === 'integer') return v === '' ? null : Number(v)
  if (p.type === 'boolean') return v === 'true'
  if ((p.type === 'object' || p.type === 'array') && v) {
    try { return JSON.parse(v) } catch { return v }
  }
  return v
}

/** 以預設參數為底，套上表單填的值（空白的選填參數會拿掉） */
export function argsFromParams(base: Record<string, Json> | null | undefined, params: ToolParam[]): Record<string, Json> {
  const args: Record<string, Json> = { ...(base ?? {}) }
  for (const p of params) {
    if (p.value.trim() === '') delete args[p.name]
    else args[p.name] = parseParamValue(p)
  }
  return args
}

/** MCP 回傳的錯誤是不是「缺少參數」這一類（不算真正的錯誤，只是還沒填） */
export function looksLikeMissingParam(error: string | null | undefined): boolean {
  return !!error && /required|必填|missing.*(argument|parameter)|Invalid.*param|缺少.*參數/i.test(error)
}

/** 目錄上「需要先填參數才知道欄位」的說明（提醒，不是錯誤） */
export function isParamNotice(error: string | null | undefined): boolean {
  return !!error && /^(需要先填參數|尚未設定範例參數)/.test(error)
}
