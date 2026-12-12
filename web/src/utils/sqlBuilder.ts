import type { MergeDefinition, VisualQuery } from '@/api/types'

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
