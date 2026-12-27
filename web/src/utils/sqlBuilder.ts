import type { MergeDefinition } from '@/api/types'

/** 識別字加雙引號（DuckDB） */
export const q = (id: string) => '"' + id.replace(/"/g, '""') + '"'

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
