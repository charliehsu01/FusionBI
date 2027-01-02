import type { DatasetSpec, DerivedTable, Json, Scalar } from './types'

/** 轉移報表：Tableau 工作簿解析出的結構（後端 TableauManifest） */
export interface TabColumn { remote: string; local: string; dataType: string }
export interface TabTable { id: string; table?: string | null; customSql?: string | null; columns: TabColumn[] }
export interface TabJoin { leftTable: string; leftColumn: string; rightTable: string; rightColumn: string; kind: string }
export interface TabField { name: string; caption?: string | null; dataType: string; role: string; format?: string | null; hidden: boolean }
export interface TabCalc { name: string; caption: string; dataType: string; role: string; formula: string; format?: string | null }
export interface TabDatasource {
  name: string; caption: string; connectionClass?: string | null; server?: string | null; database?: string | null
  hasExtract: boolean; tables: TabTable[]; joins: TabJoin[]; fields: TabField[]; calcs: TabCalc[]; filters: string[]
}
export interface TabParameter { name: string; caption: string; dataType: string; value?: string | null; members: string[] }
export interface TabShelf { datasource: string; instance: string; field: string; derivation: string; kind: string }
export interface TabWorksheet { name: string; title?: string | null; mark: string; datasources: string[]; rows: TabShelf[]; cols: TabShelf[]; hidden: boolean }
export interface TabZone { type: string; name?: string | null; param?: string | null; text?: string | null; floating: boolean }
export interface TabDashboard { name: string; width?: number | null; height?: number | null; isStory: boolean; zones: TabZone[]; storyPoints: string[] }
export interface TabAction { name: string; kind: string; sourceDashboard?: string | null; sourceSheet?: string | null }
export interface TableauManifest {
  workbookName: string; sourceBuild?: string | null; hasExtract: boolean
  datasources: TabDatasource[]; parameters: TabParameter[]; worksheets: TabWorksheet[]; dashboards: TabDashboard[]; actions: TabAction[]; notes: string[]
}

export type CalcStatus = 'rule' | 'needsAi' | 'ai' | 'manual' | 'unsupported'
export type MigrationStatus = 'draft' | 'review' | 'done'

export interface TableMapping {
  datasource: string; table: string
  source?: string | null; tool?: string | null; args?: Record<string, Json> | null; dataPath?: string | null
  datasetLabel?: string | null
  /** Tableau 欄位（資料庫名稱）→ 資料集欄位；空字串 = 找不到 */
  columns: Record<string, string>
  suggested: boolean
}
export interface CalcMapping {
  datasource: string; name: string; caption: string; formula: string
  status: CalcStatus; sql?: string | null; aggregate: boolean; note?: string | null; confirmed: boolean
  /** AI 轉換用的模型 */
  model?: string | null
}
export interface MigrationIssue { kind: string; item: string; detail: string; severity: 'todo' | 'check' }

export interface MigrationRecord {
  id: string; workbookName: string; fileName: string; createdAt: string; updatedAt: string
  createdById?: string | null; createdByName?: string | null
  status: MigrationStatus; step: number
  /** 用內建測試工作簿建立的練習紀錄 */
  isSample?: boolean
  manifest: TableauManifest
  tables: TableMapping[]; calcs: CalcMapping[]; dashboards: string[]; includeLooseSheets: boolean
  reportId?: string | null; reportTitle?: string | null; generatedAt?: string | null; issues: MigrationIssue[]
  /** 上傳了截圖的儀表板名稱 */
  screenshots: string[]
  /** 儀表板名稱 → 報表頁面 id */
  pageIds: Record<string, string>
  /** 頁面 id → AI 調整前的頁面（有才可以還原） */
  layoutBackups: Record<string, string>
  /** 頁面 id → AI 調整版面的說明 */
  layoutNotes: Record<string, string>
  /** 頁面 id → 管理員上次輸入的調整說明 */
  layoutInstructions: Record<string, string>
  /** 給 AI 的補充說明（計算欄位轉換用） */
  aiNotes?: string | null
  /** 產生後又改了設定：要重新產生才會反映 */
  settingsChanged?: boolean
}
export interface MigrationSummary {
  id: string; workbookName: string; fileName: string; status: MigrationStatus; step: number
  createdAt: string; updatedAt: string; createdByName?: string | null
  reportId?: string | null; reportTitle?: string | null; dashboards: number; worksheets: number; issues: number; isSample?: boolean
}
export interface CalcEdit { datasource: string; name: string; sql?: string | null; aggregate?: boolean; confirmed?: boolean }
export interface MigrationUpdate {
  tables?: TableMapping[]; calcs?: CalcEdit[]; dashboards?: string[]; includeLooseSheets?: boolean; step?: number
  aiNotes?: string
}
export interface MigrationPreview {
  datasets: DatasetSpec[]; views: DerivedTable[]; parameters: Record<string, Scalar>; viewNames: Record<string, string>
}
