import type { MergeDefinition, VisualComponentDef, VisualQuery } from '@/api/types'

/** 識別字加雙引號（DuckDB） */
export const q = (id: string) => '"' + id.replace(/"/g, '""') + '"'

const aggSql: Record<string, (f: string) => string> = {
  sum: f => `SUM(${f})`,
  avg: f => `AVG(${f})`,
  min: f => `MIN(${f})`,
  max: f => `MAX(${f})`,
  count: f => (f === '*' ? 'COUNT(*)' : `COUNT(${f})`),
  countDistinct: f => `COUNT(DISTINCT ${f})`,
}

export const aggLabels: Record<string, string> = {
  sum: '加總', avg: '平均', count: '計數', countDistinct: '相異計數', min: '最小', max: '最大',
}

function dimExpr(col: string, grain?: string | null) {
  const c = q(col)
  switch (grain) {
    case 'day': return `strftime(CAST(${c} AS DATE), '%Y-%m-%d')`
    case 'week': return `strftime(date_trunc('week', CAST(${c} AS DATE)), '%Y-%m-%d')`
    case 'weekday': return `['週一', '週二', '週三', '週四', '週五', '週六', '週日'][isodow(CAST(${c} AS DATE))]`
    case 'month': return `strftime(date_trunc('month', CAST(${c} AS DATE)), '%Y-%m')`
    case 'quarter': return `CAST(year(CAST(${c} AS DATE)) AS VARCHAR) || '-Q' || CAST(quarter(CAST(${c} AS DATE)) AS VARCHAR)`
    case 'year': return `CAST(year(CAST(${c} AS DATE)) AS VARCHAR)`
    default: return c
  }
}

/** 欄位模式 → SQL（同時回傳 x / y / series 欄位名稱） */
export function buildVisualSql(v: VisualQuery): { sql: string; x?: string; y: string[]; series?: string } {
  const select: string[] = []
  const group: string[] = []
  let x: string | undefined
  let series: string | undefined

  if (v.dimension) {
    x = v.dimension
    select.push(`${dimExpr(v.dimension, v.dateGrain)} AS ${q(x)}`)
    group.push(dimExpr(v.dimension, v.dateGrain))
  }
  if (v.series) {
    series = v.series
    select.push(`${q(v.series)} AS ${q(series)}`)
    group.push(q(v.series))
  }
  const y: string[] = []
  for (const m of v.measures) {
    const alias = m.alias || `${m.aggregate}_${m.field === '*' ? 'rows' : m.field}`
    const f = m.field === '*' ? '*' : q(m.field)
    select.push(`${(aggSql[m.aggregate] ?? aggSql.sum)(f)} AS ${q(alias)}`)
    y.push(alias)
  }
  if (!select.length) select.push('*')

  let sql = `SELECT ${select.join(', ')}\nFROM ${q(v.table)}`
  if (group.length && y.length) sql += `\nGROUP BY ${group.join(', ')}`
  const sort = v.sort ?? (v.dateGrain ? 'dimension' : 'value_desc')
  if (sort === 'dimension' && x) sql += `\nORDER BY ${q(x)}`
  else if (y.length && group.length) sql += `\nORDER BY ${q(y[0])} ${sort === 'value_asc' ? 'ASC' : 'DESC'}`
  if (v.limit) sql += `\nLIMIT ${Math.max(1, Math.floor(v.limit))}`
  return { sql, x, y, series }
}

/** 合併定義 → SQL */
export function buildMergeSql(m: MergeDefinition): string {
  if (m.joinType === 'union') return `SELECT * FROM ${q(m.left)}\nUNION ALL BY NAME\nSELECT * FROM ${q(m.right)}`
  const cols = m.columns.length
    ? m.columns.map(c => `${c.side === 'left' ? 'l' : 'r'}.${q(c.column)} AS ${q(c.alias || c.column)}`).join(',\n       ')
    : 'l.*, r.*'
  const join = { inner: 'INNER JOIN', left: 'LEFT JOIN', right: 'RIGHT JOIN', full: 'FULL OUTER JOIN' }[m.joinType]
  const on = m.keys.length
    ? m.keys.map(k => `l.${q(k.left)} = r.${q(k.right)}`).join(' AND ')
    : 'TRUE'
  return `SELECT ${cols}\nFROM ${q(m.left)} l\n${join} ${q(m.right)} r ON ${on}`
}

/**
 * 內建組件的欄位模式 → SQL（同時回傳 roles：角色 → 輸出欄位別名）。
 * 彙總型組件（熱力圖）：非彙總角色當分組、彙總角色用 SUM 等；甘特圖這類不彙總，一列一個工作。
 */
export function buildComponentSql(def: VisualComponentDef, v: VisualQuery): { sql: string; roles: Record<string, string> } | undefined {
  const bindings = def.roles.map(r => ({ role: r, b: v.roles?.[r.name] })).filter(x => x.b?.field)
  if (!v.table || !bindings.length) return undefined
  const select: string[] = [], group: string[] = [], order: string[] = []
  const roles: Record<string, string> = {}
  const usedAlias = new Set<string>()
  const alias = (want: string) => {
    let a = want, i = 2
    while (usedAlias.has(a)) a = `${want}_${i++}`
    usedAlias.add(a)
    return a
  }
  for (const { role, b } of bindings) {
    const field = b!.field
    if (def.aggregates && role.measure) {
      const agg = b!.aggregate ?? (field === '*' ? 'count' : 'sum')
      const a = alias(`${agg}_${field === '*' ? 'rows' : field}`)
      select.push(`${(aggSql[agg] ?? aggSql.sum)(field === '*' ? '*' : q(field))} AS ${q(a)}`)
      roles[role.name] = a
    } else {
      const a = alias(field)
      const expr = def.aggregates ? dimExpr(field, b!.dateGrain) : q(field)
      select.push(`${expr} AS ${q(a)}`)
      roles[role.name] = a
      if (def.aggregates) {
        group.push(expr)
        // 星期要照週一到週日排，不能照文字排
        order.push(b!.dateGrain === 'weekday' ? `MIN(isodow(CAST(${q(field)} AS DATE)))` : q(a))
      }
    }
  }
  let sql = `SELECT ${select.join(', ')}\nFROM ${q(v.table)}`
  if (def.aggregates && group.length) sql += `\nGROUP BY ${group.join(', ')}\nORDER BY ${order.join(', ')}`
  else if (!def.aggregates) {
    const start = v.roles?.start?.field
    if (start) sql += `\nWHERE ${q(start)} IS NOT NULL\nORDER BY ${q(start)}`
  }
  if (v.limit) sql += `\nLIMIT ${Math.max(1, Math.floor(v.limit))}`
  return { sql, roles }
}
