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

export const kindLabel: Record<string, string> = {
  googleToolbox: 'Google MCP Toolbox',
  tableau: 'Tableau MCP',
  genericMcp: 'MCP Server',
  mock: '本機檔案',
  upload: '自訂資料集',
  database: '資料庫直接連線',
}

export const kindIcon: Record<string, string> = {
  googleToolbox: 'google',
  tableau: 'tableau',
  genericMcp: 'mcp',
  mock: 'database',
  upload: 'upload',
  database: 'database',
}
