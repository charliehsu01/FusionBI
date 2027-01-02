import { tr } from '@/i18n'
import type { Catalog, CatalogDataset, DatasetSpec, Json } from '@/api/types'

/** 找到報表 dataset 對應的目錄資料集（Toolbox 以 tool 名稱、Tableau 以 datasourceLuid 對應）。 */
export function findCatalogDataset(catalog: Catalog | undefined, ds: DatasetSpec): CatalogDataset | undefined {
  const source = catalog?.sources.find(s => s.sourceId === ds.source)
  if (!source) return undefined
  const luid = (ds.args as Record<string, Json>)?.datasourceLuid
  return source.datasets.find(d => d.key === ds.tool || (luid !== undefined && d.key === luid))
}

/**
 * 報表 dataset 在 DuckDB 中會有哪些欄位。
 * Tableau 查詢使用 fieldAlias 時，以別名為準。
 */
export function datasetColumns(catalog: Catalog | undefined, ds: DatasetSpec): string[] {
  const query = (ds.args as any)?.query
  if (query?.fields && Array.isArray(query.fields)) {
    return query.fields.map((f: any) => f.fieldAlias ?? f.fieldCaption).filter(Boolean)
  }
  return findCatalogDataset(catalog, ds)?.fields.map(f => f.name) ?? []
}

/** 從目錄資料集建立報表 dataset（使用預設參數）。 */
export function datasetFromCatalog(d: CatalogDataset, existingNames: string[]): DatasetSpec {
  const slug = (t: string) => t.toLowerCase().replace(/[^a-z0-9_]+/g, '_').replace(/^_+|_+$/g, '')
  // 名稱是中文時英數會被濾光，改用識別碼（例如 Tableau 檢視的 view:xxx）
  let base = d.suggestedName ? slug(d.suggestedName) : slug(d.name || '')
  if (!/[a-z]/.test(base)) base = slug(d.key) || base
  if (!/^[a-z_]/.test(base)) base = 'ds_' + base
  base = base.slice(0, 40) || 'data'
  let name = base
  for (let i = 2; existingNames.includes(name); i++) name = `${base}_${i}`
  return { name, source: d.source, tool: d.fetchTool, args: JSON.parse(JSON.stringify(d.defaultArgs ?? {})) }
}

/** 內建的範例資料來源（練習資料，都在這台伺服器上）。政府開放資料資料夾雖然也是內建的，但放的是真實資料，不算範例。 */
export const BUILT_IN_SOURCES = new Set(['demo-sales', 'demo-tableau', 'demo-tableau-mcp', 'demo-projects', 'demo-operations', 'demo-migration'])
export const isBuiltInSource = (id?: string | null) => !!id && BUILT_IN_SOURCES.has(id)

/** 顯示用的類型：內建範例一律顯示「內建範例」，不顯示 Toolbox / Tableau 等連線類型，避免誤會成連到外部服務。 */
/** 顯示用的圖示：內建範例一律用資料庫圖示（不用 Google / Tableau 的圖示）。 */
export const sourceKindIcon = (kind: string, id?: string | null) => (isBuiltInSource(id) ? 'database' : kindIcon[kind] ?? 'database')

export const sourceKindLabel = (kind: string, id?: string | null) => (isBuiltInSource(id) ? tr('內建範例') : kindLabel[kind] ?? kind)

export const kindLabel: Record<string, string> = {
  googleToolbox: 'Google MCP Toolbox',
  tableau: 'Tableau MCP',
  genericMcp: 'MCP Server',
  mock: tr('本機檔案'),
  upload: tr('自訂資料集'),
  database: tr('資料庫直接連線'),
  openApi: 'REST API（OpenAPI）',
  platform: tr('平台資料'),
}

export const kindIcon: Record<string, string> = {
  googleToolbox: 'google',
  tableau: 'tableau',
  genericMcp: 'mcp',
  mock: 'database',
  upload: 'upload',
  database: 'database',
  openApi: 'braces',
  platform: 'shield',
}
