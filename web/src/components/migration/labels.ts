import { tr } from '@/i18n'
import type { CalcStatus, MigrationStatus } from '@/api/migration'

export const statusLabel = (s: MigrationStatus) => ({ draft: tr('草稿'), review: tr('待確認'), done: tr('已完成') })[s] ?? s

export const calcStatusLabel = (s: CalcStatus) => ({
  rule: tr('已轉換'),
  needsAi: tr('需要 AI 轉換'),
  ai: tr('AI 轉換'),
  manual: tr('手動改寫'),
  unsupported: tr('不轉換'),
})[s] ?? s

export const issueKindLabel = (k: string) => ({
  table: tr('資料表'),
  calc: tr('計算欄位'),
  sheet: tr('工作表'),
  dashboard: tr('儀表板'),
  action: tr('動作'),
  security: tr('權限'),
  object: tr('物件'),
})[k] ?? k

/** Tableau 的連線種類 → 顯示名稱 */
export const connectionLabel = (c?: string | null) => ({
  sqlserver: 'SQL Server', oracle: 'Oracle', postgres: 'PostgreSQL', mysql: 'MySQL', 'excel-direct': 'Excel', textscan: tr('文字檔'),
  snowflake: 'Snowflake', bigquery: 'BigQuery', redshift: 'Redshift', sqlproxy: tr('Tableau 已發佈資料來源'),
})[c ?? ''] ?? (c || tr('未知'))
