import { tr } from '@/i18n'
/**
 * 資料治理定義的匯入 / 匯出。
 *
 * 支援的檔案：
 *  - FusionBI 定義檔（YAML / JSON）：datasets、fields、relationships、metrics、notes
 *  - 資料字典（Excel .xlsx / CSV）：每列一個欄位（或一個資料表），欄位名稱中英文都認得
 *  - Google MCP Toolbox 的 tools.yaml：讀取 tool 說明
 *  - dbt 的 schema.yml：models / columns 的說明
 * 檔案先轉成統一的 ModelDefinition，再和目前的資料模型比對，產生預覽與套用結果。
 */
import yaml from 'js-yaml'
import type { Cardinality, Catalog, DatasetAnnotation, Json, Relationship, SemanticModel } from '@/api/types'

export interface DefRef { source?: string; dataset: string; field: string }

export interface DefDataset {
  source?: string
  dataset: string
  description?: string
  hidden?: boolean
  sampleArgs?: Record<string, Json>
  fields: Record<string, string>
}

export interface DefRelationship { from: DefRef; to: DefRef; cardinality: Cardinality; description?: string }

export interface ModelDefinition {
  /** 偵測到的格式，顯示給使用者看 */
  format: string
  datasets: DefDataset[]
  relationships: DefRelationship[]
  metrics: { name: string; definition: string }[]
  notes?: string
  /** 解析時發現的問題（不擋匯入） */
  warnings: string[]
}

export type ImportMode = 'merge' | 'replace'

export interface DatasetPlan {
  def: DefDataset
  status: 'update' | 'same' | 'notFound' | 'ambiguous'
  /** 對應到的資料集 */
  target?: { source: string; dataset: string; label: string }
  descriptionChanged: boolean
  fieldsChanged: number
  /** 檔案裡有、但目前資料中找不到的欄位（仍會匯入，資料來源之後加了欄位就會生效） */
  unknownFields: string[]
  hiddenChanged: boolean
  sampleArgsChanged: boolean
  candidates?: string[]
}

export interface RelationshipPlan { label: string; status: 'add' | 'exists' | 'unresolved'; reason?: string }

export interface ImportPlan {
  datasets: DatasetPlan[]
  relationships: RelationshipPlan[]
  notesChanged: boolean
  removedRelationships: number
  result: SemanticModel
}

// ---------------------------------------------------------------- 解析

export async function parseDefinitionFile(file: File): Promise<ModelDefinition> {
  const name = file.name.toLowerCase()
  if (name.endsWith('.xlsx')) return parseWorkbook(file)
  if (name.endsWith('.xls')) throw new Error(tr('不支援舊版 Excel（.xls），請另存成 .xlsx 或 CSV 再上傳。'))
  const text = await file.text()
  if (name.endsWith('.csv') || name.endsWith('.tsv') || name.endsWith('.txt')) return parseDictionary([{ name: file.name.replace(/\.[^.]+$/, ''), rows: parseCsv(text) }], tr('CSV 資料字典'))
  if (/\.(ya?ml|json)$/.test(name)) return parseStructured(text)
  throw new Error(tr('不支援的檔案類型。請上傳 .yaml、.yml、.json、.xlsx 或 .csv。'))
}

function parseStructured(text: string): ModelDefinition {
  let docs: unknown[]
  try {
    docs = yaml.loadAll(text).filter(d => d != null)
  } catch (e) {
    throw new Error(tr('檔案格式錯誤，無法解析：') + (e as Error).message.split('\n')[0])
  }
  if (!docs.length) throw new Error(tr('檔案是空的。'))
  const first = docs[0] as Record<string, unknown>
  if (docs.length === 1 && isObj(first) && Array.isArray(first.datasets)) return fromFusionBi(first)
  if (docs.length === 1 && isObj(first) && Array.isArray(first.models)) return fromDbt(first)
  if (isObj(first) && (isObj(first.tools) || docs.some(d => isObj(d) && /^tools?$/i.test(String((d as Record<string, unknown>).kind ?? ''))))) return fromToolbox(docs)
  throw new Error(tr('看不出是哪一種定義檔：FusionBI 定義檔要有 datasets，dbt 要有 models，Google Toolbox 要有 tools。可以先「匯出」一份範本參考格式。'))
}

function fromFusionBi(doc: Record<string, unknown>): ModelDefinition {
  const def = emptyDef(tr('FusionBI 定義檔'))
  for (const [i, raw] of (doc.datasets as unknown[]).entries()) {
    if (!isObj(raw)) continue
    const d = raw as Record<string, unknown>
    const dataset = str(d.dataset ?? d.name ?? d.table ?? d.tool)
    if (!dataset) { def.warnings.push(tr('datasets 第 {0} 筆沒有 dataset 名稱，已略過。', i + 1)); continue }
    const fields: Record<string, string> = {}
    if (isObj(d.fields)) {
      for (const [k, v] of Object.entries(d.fields as Record<string, unknown>)) {
        const desc = isObj(v) ? str((v as Record<string, unknown>).description) : str(v)
        if (desc) fields[k] = desc
      }
    } else if (Array.isArray(d.fields)) {
      for (const f of d.fields) if (isObj(f) && str(f.name)) fields[str(f.name)!] = str(f.description) ?? ''
    }
    def.datasets.push({
      source: str(d.source),
      dataset,
      description: str(d.description),
      hidden: typeof d.hidden === 'boolean' ? d.hidden : undefined,
      sampleArgs: isObj(d.sampleArgs) ? (d.sampleArgs as Record<string, Json>) : undefined,
      fields,
    })
  }
  for (const raw of Array.isArray(doc.relationships) ? doc.relationships : []) {
    if (!isObj(raw)) continue
    const r = raw as Record<string, unknown>
    const from = parseRef(r.from), to = parseRef(r.to)
    if (!from || !to) { def.warnings.push(tr('關聯格式錯誤，已略過：{0}', JSON.stringify(raw))); continue }
    def.relationships.push({ from, to, cardinality: parseCardinality(r.cardinality), description: str(r.description) })
  }
  for (const raw of Array.isArray(doc.metrics) ? doc.metrics : []) {
    if (isObj(raw) && str(raw.name)) def.metrics.push({ name: str(raw.name)!, definition: str(raw.definition ?? raw.description ?? raw.formula) ?? '' })
  }
  def.notes = str(doc.notes)
  return def
}

function fromDbt(doc: Record<string, unknown>): ModelDefinition {
  const def = emptyDef('dbt schema.yml')
  for (const raw of doc.models as unknown[]) {
    if (!isObj(raw) || !str(raw.name)) continue
    const fields: Record<string, string> = {}
    for (const c of Array.isArray(raw.columns) ? raw.columns : []) {
      if (isObj(c) && str(c.name) && str(c.description)) fields[str(c.name)!] = str(c.description)!
    }
    def.datasets.push({ dataset: str(raw.name)!, description: str(raw.description), fields })
  }
  return def
}

function fromToolbox(docs: unknown[]): ModelDefinition {
  const def = emptyDef('Google Toolbox tools.yaml')
  const add = (name: string, t: Record<string, unknown>) => {
    const desc = str(t.description)
    if (desc) def.datasets.push({ dataset: name, description: desc, fields: {} })
  }
  for (const d of docs) {
    if (!isObj(d)) continue
    const doc = d as Record<string, unknown>
    if (isObj(doc.tools)) for (const [name, t] of Object.entries(doc.tools as Record<string, unknown>)) if (isObj(t)) add(name, t as Record<string, unknown>)
    // 新版單一文件格式：kind: tools / name: xxx
    if (/^tools?$/i.test(String(doc.kind ?? '')) && str(doc.name)) add(str(doc.name)!, doc)
  }
  def.warnings.push(tr('tools.yaml 只有 tool 說明，沒有欄位說明；參數說明本來就會由 MCP 直接提供，不需要匯入。'))
  return def
}

// ---- 資料字典（Excel / CSV）

const headerAliases: Record<string, string[]> = {
  source: ['資料來源', '來源', 'source', 'sourceid', 'datasource', 'connection'],
  dataset: ['資料表', '資料集', '表格', '表名', 'table', 'tablename', 'dataset', 'model', 'tool', 'entity'],
  datasetName: ['資料表名稱', '資料集名稱', '顯示名稱', 'tabledisplayname', 'datasetname'],
  datasetDesc: ['資料表說明', '資料集說明', '表說明', 'tabledescription', 'datasetdescription', 'tablecomment'],
  field: ['欄位', '欄位名稱', '欄位代碼', 'column', 'columnname', 'field', 'fieldname', 'attribute'],
  fieldDesc: ['欄位說明', '說明', '描述', '定義', '業務定義', '中文說明', '註解', 'description', 'comment', 'columndescription', 'definition', 'remarks'],
  references: ['關聯到', '關聯', '參照', '外鍵', 'references', 'foreignkey', 'fk', 'relatesto'],
  hidden: ['隱藏', 'hidden', 'hide'],
  metricName: ['指標', '指標名稱', 'metric', 'metricname', 'measure', 'kpi'],
  metricDef: ['計算方式', '指標定義', '公式', 'formula', 'calculation', 'metricdefinition'],
}

const norm = (s: unknown) => String(s ?? '').toLowerCase().replace(/[\s_\-()（）:：/]/g, '')

function mapHeaders(row: unknown[]): Record<string, number> {
  const map: Record<string, number> = {}
  row.forEach((cell, i) => {
    const h = norm(cell)
    for (const [key, aliases] of Object.entries(headerAliases)) {
      if (map[key] === undefined && aliases.some(a => norm(a) === h)) { map[key] = i; break }
    }
  })
  return map
}

async function parseWorkbook(file: File): Promise<ModelDefinition> {
  const { default: readXlsxFile } = await import('read-excel-file/browser')
  const sheets = await readXlsxFile(file)
  return parseDictionary(sheets.map(s => ({ name: s.sheet, rows: s.data as unknown[][] })), tr('Excel 資料字典'))
}

/** 每個工作表找到表頭列後逐列讀取；沒有「資料表」欄時用工作表名稱當資料表 */
function parseDictionary(sheets: { name: string; rows: unknown[][] }[], format: string): ModelDefinition {
  const def = emptyDef(format)
  const byKey = new Map<string, DefDataset>()
  const datasetOf = (source: string | undefined, dataset: string) => {
    const key = `${source ?? ''}|${dataset}`
    let d = byKey.get(key)
    if (!d) {
      d = { source, dataset, fields: {} }
      byKey.set(key, d)
      def.datasets.push(d)
    }
    return d
  }
  let recognized = 0
  for (const sheet of sheets) {
    const headerRow = sheet.rows.findIndex((r, i) => i < 10 && Object.keys(mapHeaders(r)).length >= 2)
    if (headerRow < 0) continue
    const h = mapHeaders(sheet.rows[headerRow])
    const cell = (r: unknown[], k: string) => (h[k] === undefined ? undefined : str(r[h[k]]))

    // 指標工作表
    if (h.metricName !== undefined && h.field === undefined) {
      recognized++
      for (const r of sheet.rows.slice(headerRow + 1)) {
        const name = cell(r, 'metricName')
        if (name) def.metrics.push({ name, definition: cell(r, 'metricDef') ?? cell(r, 'fieldDesc') ?? '' })
      }
      continue
    }
    if (h.field === undefined && h.datasetDesc === undefined && h.fieldDesc === undefined) continue
    recognized++

    for (const [i, r] of sheet.rows.slice(headerRow + 1).entries()) {
      if (!r.some(c => str(c))) continue
      const dataset = cell(r, 'dataset') ?? (h.dataset === undefined ? sheet.name : undefined)
      if (!dataset) { def.warnings.push(tr('「{0}」第 {1} 列沒有資料表名稱，已略過。', sheet.name, headerRow + i + 2)); continue }
      const d = datasetOf(cell(r, 'source'), dataset)
      const field = cell(r, 'field')
      const tableDesc = cell(r, 'datasetDesc')
      if (tableDesc) d.description = tableDesc
      if (h.hidden !== undefined && !field) d.hidden = truthy(r[h.hidden])
      if (!field) {
        // 沒有欄位的列 = 描述資料表本身
        const desc = cell(r, 'fieldDesc')
        if (desc && !tableDesc) d.description = desc
        continue
      }
      const desc = cell(r, 'fieldDesc')
      if (desc) d.fields[field] = desc
      const ref = cell(r, 'references')
      if (ref) {
        const to = parseRef(ref)
        if (to) def.relationships.push({ from: { source: d.source, dataset: d.dataset, field }, to, cardinality: 'manyToOne' })
        else def.warnings.push(tr('「{0}.{1}」的關聯「{2}」看不懂，請寫成「資料表.欄位」，已略過。', dataset, field, ref))
      }
    }
  }
  if (!recognized) throw new Error(tr('找不到可辨識的表頭。資料字典至少要有「資料表」與「欄位」「欄位說明」等欄位（中英文都可以），可以先「匯出 Excel 範本」參考。'))
  return def
}

/** 簡單的 CSV 解析（支援引號、逗號或 Tab 分隔、BOM） */
export function parseCsv(text: string): string[][] {
  text = text.replace(/^\uFEFF/, '')
  const firstLine = text.split(/\r?\n/, 1)[0] ?? ''
  const sep = (firstLine.match(/\t/g)?.length ?? 0) > (firstLine.match(/,/g)?.length ?? 0) ? '\t' : ','
  const rows: string[][] = []
  let row: string[] = [], cur = '', quoted = false
  for (let i = 0; i < text.length; i++) {
    const c = text[i]
    if (quoted) {
      if (c === '"' && text[i + 1] === '"') { cur += '"'; i++ }
      else if (c === '"') quoted = false
      else cur += c
    } else if (c === '"' && cur === '') quoted = true
    else if (c === sep) { row.push(cur); cur = '' }
    else if (c === '\n' || c === '\r') {
      if (c === '\r' && text[i + 1] === '\n') i++
      row.push(cur); rows.push(row); row = []; cur = ''
    } else cur += c
  }
  if (cur !== '' || row.length) { row.push(cur); rows.push(row) }
  return rows
}

// ---------------------------------------------------------------- 比對與套用

interface Candidate { source: string; sourceName: string; dataset: string; name: string; fields: string[] }

function candidates(model: SemanticModel, catalog: Catalog | undefined): Candidate[] {
  const list: Candidate[] = []
  for (const s of catalog?.sources ?? []) {
    for (const d of s.datasets) list.push({ source: d.source, sourceName: s.sourceName, dataset: d.key, name: d.name, fields: d.fields.map(f => f.name) })
  }
  // 隱藏的資料集不在目錄裡，但模型裡有註記
  for (const a of model.datasets) {
    if (!list.some(c => c.source === a.source && c.dataset === a.dataset)) list.push({ source: a.source, sourceName: a.source, dataset: a.dataset, name: a.dataset, fields: [] })
  }
  return list
}

function resolve(cands: Candidate[], source: string | undefined, dataset: string): { hit?: Candidate; matches: Candidate[] } {
  const n = norm(dataset)
  const s = source ? norm(source) : undefined
  let matches = cands.filter(c => (norm(c.dataset) === n || norm(c.name) === n) && (!s || norm(c.source) === s || norm(c.sourceName) === s))
  // 同名時優先用 tool 名稱完全相同的
  if (matches.length > 1) {
    const exact = matches.filter(c => c.dataset === dataset)
    if (exact.length === 1) matches = exact
  }
  return { hit: matches.length === 1 ? matches[0] : undefined, matches }
}

const relKey = (r: Relationship) => [r.from.source, r.from.dataset, r.from.field, r.to.source, r.to.dataset, r.to.field].join('|')

export function planImport(def: ModelDefinition, current: SemanticModel, catalog: Catalog | undefined, mode: ImportMode): ImportPlan {
  const result: SemanticModel = JSON.parse(JSON.stringify(current))
  result.relationships ??= []
  result.datasets ??= []
  if (mode === 'replace') {
    // 覆蓋：清掉說明、關聯與筆記；範例參數屬於技術設定，檔案沒提供就保留
    for (const a of result.datasets) { a.description = undefined; a.fieldDescriptions = {} }
    result.relationships = []
    result.notes = ''
  }
  const before = new Map(current.datasets.map(a => [`${a.source}|${a.dataset}`, a]))
  const cands = candidates(current, catalog)
  const annotationOf = (source: string, dataset: string): DatasetAnnotation => {
    let a = result.datasets.find(x => x.source === source && x.dataset === dataset)
    if (!a) { a = { source, dataset, fieldDescriptions: {}, hidden: false }; result.datasets.push(a) }
    a.fieldDescriptions ??= {}
    return a
  }

  const datasets: DatasetPlan[] = def.datasets.map(d => {
    const { hit, matches } = resolve(cands, d.source, d.dataset)
    const base = { def, descriptionChanged: false, fieldsChanged: 0, unknownFields: [] as string[], hiddenChanged: false, sampleArgsChanged: false }
    if (!hit) {
      return {
        ...base, def: d,
        status: matches.length > 1 ? 'ambiguous' : 'notFound',
        candidates: matches.map(m => `${m.sourceName} / ${m.name}`),
      } as DatasetPlan
    }
    const a = annotationOf(hit.source, hit.dataset)
    const old = before.get(`${hit.source}|${hit.dataset}`)
    if (d.description) a.description = d.description
    for (const [f, desc] of Object.entries(d.fields)) if (desc) a.fieldDescriptions[f] = desc
    if (d.hidden !== undefined) a.hidden = d.hidden
    if (d.sampleArgs) a.sampleArgs = d.sampleArgs

    const fieldsChanged = Object.entries(a.fieldDescriptions).filter(([f, v]) => (old?.fieldDescriptions?.[f] ?? '') !== v).length
    const descriptionChanged = (old?.description ?? '') !== (a.description ?? '')
    const hiddenChanged = !!old?.hidden !== !!a.hidden
    const sampleArgsChanged = JSON.stringify(old?.sampleArgs ?? null) !== JSON.stringify(a.sampleArgs ?? null)
    const unknownFields = hit.fields.length ? Object.keys(d.fields).filter(f => !hit.fields.includes(f)) : []
    const changed = descriptionChanged || fieldsChanged > 0 || hiddenChanged || sampleArgsChanged
    return {
      def: d,
      status: changed ? 'update' : 'same',
      target: { source: hit.source, dataset: hit.dataset, label: `${hit.sourceName} / ${hit.name}` },
      descriptionChanged, fieldsChanged, unknownFields, hiddenChanged, sampleArgsChanged,
    }
  })

  // 覆蓋模式下，檔案沒提到的資料集說明也算變更
  if (mode === 'replace') {
    for (const old of current.datasets) {
      if (datasets.some(p => p.target?.source === old.source && p.target.dataset === old.dataset)) continue
      if (old.description || Object.values(old.fieldDescriptions ?? {}).some(Boolean)) {
        datasets.push({
          def: { source: old.source, dataset: old.dataset, fields: {} },
          status: 'update',
          target: { source: old.source, dataset: old.dataset, label: `${cands.find(c => c.source === old.source && c.dataset === old.dataset)?.sourceName ?? old.source} / ${old.dataset}` },
          descriptionChanged: !!old.description, fieldsChanged: Object.values(old.fieldDescriptions ?? {}).filter(Boolean).length,
          unknownFields: [], hiddenChanged: false, sampleArgsChanged: false,
        })
      }
    }
  }

  const relationships: RelationshipPlan[] = def.relationships.map(r => {
    const label = `${refLabel(r.from)} → ${refLabel(r.to)}`
    const a = resolve(cands, r.from.source, r.from.dataset).hit
    const b = resolve(cands, r.to.source, r.to.dataset).hit
    if (!a || !b) return { label, status: 'unresolved', reason: tr('找不到資料表「{0}」', !a ? r.from.dataset : r.to.dataset) }
    const rel: Relationship = {
      from: { source: a.source, dataset: a.dataset, field: r.from.field },
      to: { source: b.source, dataset: b.dataset, field: r.to.field },
      cardinality: r.cardinality,
      description: r.description,
    }
    if (result.relationships.some(x => relKey(x) === relKey(rel))) return { label, status: 'exists' }
    result.relationships.push(rel)
    // 覆蓋模式會先清空關聯再加回來，原本就有的不算新增
    return { label, status: current.relationships.some(x => relKey(x) === relKey(rel)) ? 'exists' : 'add' }
  })

  // 指標與筆記寫進 notes（AI 會讀）；同名指標取代原本那一行，不重複
  const noteLines = (result.notes ?? '').split('\n')
  for (const m of def.metrics) {
    const line = `- ${m.name}：${m.definition}`
    const i = noteLines.findIndex(l => l.match(metricRe)?.[1].trim() === m.name)
    // 定義相同就保留原本那一行（不論用「：」還是「=」寫）
    if (i < 0) noteLines.push(line)
    else if (noteLines[i].match(metricRe)?.[2].trim() !== m.definition.trim()) noteLines[i] = line
  }
  if (def.notes && !noteLines.join('\n').includes(def.notes.trim())) noteLines.push(def.notes.trim())
  result.notes = noteLines.join('\n').trim()
  const notesChanged = (current.notes ?? '').trim() !== (result.notes ?? '').trim()

  const removedRelationships = mode === 'replace'
    ? current.relationships.filter(x => !result.relationships.some(y => relKey(x) === relKey(y))).length
    : 0
  return { datasets, relationships, notesChanged, removedRelationships, result }
}

// ---------------------------------------------------------------- 匯出

interface ExportRow { source: string; dataset: string; name: string; datasetDesc: string; field: string; type: string; fieldDesc: string; references: string; hidden: string }

function exportRows(model: SemanticModel, catalog: Catalog | undefined): ExportRow[] {
  const rows: ExportRow[] = []
  const refOf = (source: string, dataset: string, field: string) => {
    const r = model.relationships.find(x => x.from.source === source && x.from.dataset === dataset && x.from.field === field)
    return r ? `${r.to.source}:${r.to.dataset}.${r.to.field}` : ''
  }
  for (const c of candidates(model, catalog)) {
    const a = model.datasets.find(x => x.source === c.source && x.dataset === c.dataset)
    const types = new Map(catalog?.sources.flatMap(s => s.datasets).find(d => d.source === c.source && d.key === c.dataset)?.fields.map(f => [f.name, f.type]) ?? [])
    rows.push({ source: c.source, dataset: c.dataset, name: c.name, datasetDesc: a?.description ?? '', field: '', type: '', fieldDesc: '', references: '', hidden: a?.hidden ? '是' : '' })
    const fields = [...new Set([...c.fields, ...Object.keys(a?.fieldDescriptions ?? {})])]
    for (const f of fields) {
      rows.push({ source: c.source, dataset: c.dataset, name: c.name, datasetDesc: '', field: f, type: String(types.get(f) ?? ''), fieldDesc: a?.fieldDescriptions?.[f] ?? '', references: refOf(c.source, c.dataset, f), hidden: '' })
    }
  }
  return rows
}

/** Excel 資料字典：目前所有資料集與欄位（說明空白的也列出來，填好就能匯入） */
export async function exportExcel(model: SemanticModel, catalog: Catalog | undefined, fileName: string) {
  const { default: writeExcelFile } = await import('write-excel-file/browser')
  const head = (v: string) => ({ value: v, fontWeight: 'bold' as const })
  const dict = [
    ['資料來源', '資料表', '資料表名稱', '資料表說明', '欄位', '欄位型別', '欄位說明', '關聯到', '隱藏'].map(head),
    ...exportRows(model, catalog).map(r => [r.source, r.dataset, r.name, r.datasetDesc, r.field, r.type, r.fieldDesc, r.references, r.hidden]),
  ]
  const metrics = [['指標', '計算方式'].map(head), ...metricLines(model.notes).map(m => [m.name, m.definition])]
  const width = (ws: number[]) => ws.map(w => ({ width: w }))
  await writeExcelFile([
    { sheet: '資料字典', data: dict, columns: width([16, 22, 22, 40, 22, 10, 48, 32, 6]), stickyRowsCount: 1 },
    { sheet: '指標', data: metrics, columns: width([20, 60]), stickyRowsCount: 1 },
  ]).toFile(fileName)
}

/** FusionBI 定義檔（YAML） */
export function exportYaml(model: SemanticModel, catalog: Catalog | undefined): string {
  const datasets = candidates(model, catalog).map(c => {
    const a = model.datasets.find(x => x.source === c.source && x.dataset === c.dataset)
    const fields: Record<string, string> = {}
    for (const f of [...new Set([...c.fields, ...Object.keys(a?.fieldDescriptions ?? {})])]) fields[f] = a?.fieldDescriptions?.[f] ?? ''
    const out: Record<string, unknown> = { source: c.source, dataset: c.dataset, description: a?.description ?? '' }
    if (a?.hidden) out.hidden = true
    if (a?.sampleArgs) out.sampleArgs = a.sampleArgs
    out.fields = fields
    return out
  })
  const doc = {
    version: 1,
    datasets,
    relationships: model.relationships.map(r => ({
      from: `${r.from.source}:${r.from.dataset}.${r.from.field}`,
      to: `${r.to.source}:${r.to.dataset}.${r.to.field}`,
      cardinality: r.cardinality,
      ...(r.description ? { description: r.description } : {}),
    })),
    metrics: metricLines(model.notes),
    notes: otherNotes(model.notes),
  }
  return tr('# FusionBI 資料治理定義檔：改好後在「治理 → 匯入定義」上傳\n') + yaml.dump(doc, { lineWidth: 120, noRefs: true })
}

// ---------------------------------------------------------------- 工具

/** 筆記中的指標行：「- 名稱：定義」或「- 名稱 = 定義」 */
const metricRe = /^- (.+?)\s*(?:：|=)\s*(.*)$/

function metricLines(notes: string | undefined) {
  return (notes ?? '').split('\n').map(l => l.match(metricRe)).filter((m): m is RegExpMatchArray => !!m).map(m => ({ name: m[1], definition: m[2] }))
}

function otherNotes(notes: string | undefined) {
  return (notes ?? '').split('\n').filter(l => !metricRe.test(l)).join('\n').trim()
}

function emptyDef(format: string): ModelDefinition {
  return { format, datasets: [], relationships: [], metrics: [], warnings: [] }
}

/** 「source:dataset.field」或「dataset.field」，也接受 { source, dataset, field } */
function parseRef(v: unknown): DefRef | undefined {
  if (isObj(v)) {
    const o = v as Record<string, unknown>
    const dataset = str(o.dataset ?? o.table), field = str(o.field ?? o.column)
    return dataset && field ? { source: str(o.source), dataset, field } : undefined
  }
  const s = str(v)
  if (!s) return undefined
  const m = s.match(/^(?:([^:]+):)?(.+)\.([^.]+)$/)
  return m ? { source: m[1]?.trim(), dataset: m[2].trim(), field: m[3].trim() } : undefined
}

function parseCardinality(v: unknown): Cardinality {
  const s = norm(v)
  if (['onetoone', '11', '一對一'].includes(s)) return 'oneToOne'
  if (['onetomany', '1n', '1*', '一對多'].includes(s)) return 'oneToMany'
  if (['manytomany', 'nn', '**', '多對多'].includes(s)) return 'manyToMany'
  return 'manyToOne'
}

const refLabel = (r: DefRef) => `${r.source ? r.source + ':' : ''}${r.dataset}.${r.field}`
const truthy = (v: unknown) => ['是', 'y', 'yes', 'true', '1', 'v', '✓', 'x'].includes(norm(v))
const isObj = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v)
function str(v: unknown): string | undefined {
  if (v === null || v === undefined) return undefined
  const s = (v instanceof Date ? v.toISOString().slice(0, 10) : String(v)).trim()
  return s ? s : undefined
}
