#!/usr/bin/env node
/**
 * FusionBI 內建範例：Tableau MCP 模擬伺服器（stdio）。
 *
 * 不需要 Tableau 帳號，用固定亂數產生的「Superstore」範例資料，模擬官方 tableau/tableau-mcp 的 tool 與回傳格式，
 * 讓你在接真正的 Tableau 之前，先練習「已發佈資料來源（query-datasource）」與「工作簿檢視（get-view-data）」：
 *
 *   list-datasources         → [ { id, name, project: { id, name }, description } ]
 *   get-datasource-metadata  → { datasourceDescription, fieldGroups: [ { logicalTableId, fields: [ { name, columnClass, dataType, role, defaultAggregation, description } ] } ], parameters: [] }
 *   query-datasource         → { data: [ {...} ], mcp?: { resultInfo: { returnedCount, truncated, truncationReason } } }
 *   list-workbooks / list-views
 *   get-view-data            → 依檢視示範三種官方格式：
 *        「銷售分析」的檢視：CSV 文字外面包一層 JSON 字串（官方預設）
 *        「營運儀表板（多工作表）」：[ { sheetName, columns, rows, sheetStatus } ]（REST API 3.30+ 的 all-data）
 *        「訂單明細（S3 下載連結）」：resource_link 指向 CSV 下載網址（官方設定 MCP_S3_BUCKET 時；這裡用本機 http 模擬）
 *
 * 只用 Node.js 內建模組；VizQL 查詢支援常用的子集合（維度、彙總、日期函數、SET / 日期 / 數值 / 文字 / TOP 篩選、排序、limit）。
 */
import http from 'node:http';
import readline from 'node:readline';

const MAX_RESULT_LIMIT = 5000; // 模擬 Tableau MCP 的 MAX_RESULT_LIMIT（管理員上限）

// ── 範例資料（固定亂數，每次啟動都一樣） ─────────────────────────────────────────
let seed = 20260101;
const rand = () => ((seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648);
const pick = (arr) => arr[Math.floor(rand() * arr.length)];
const round2 = (v) => Math.round(v * 100) / 100;

const REGIONS = ['北區', '中區', '南區', '東區'];
const SEGMENTS = ['消費者', '企業', '小型辦公室'];
const SHIP_MODES = ['標準', '二日到貨', '隔日到貨', '當日到貨'];
const CATEGORIES = {
  家具: { subs: ['椅子', '桌子', '書櫃', '家飾'], price: [800, 12000], margin: [-0.15, 0.2] },
  辦公用品: { subs: ['紙張', '文具', '收納', '裝訂'], price: [50, 1500], margin: [0.05, 0.4] },
  科技: { subs: ['手機', '配件', '影印機', '電腦'], price: [500, 30000], margin: [0, 0.3] },
};
const CUSTOMERS = Array.from({ length: 60 }, (_, i) => ({ name: `客戶 ${String(i + 1).padStart(3, '0')}`, segment: pick(SEGMENTS), region: pick(REGIONS) }));

const ORDERS = [];
const start = Date.UTC(2025, 0, 1);
for (let i = 0; i < 3000; i++) {
  const day = Math.floor(rand() * 730);
  const date = new Date(start + day * 86400000).toISOString().slice(0, 10);
  const cust = pick(CUSTOMERS);
  const category = pick(Object.keys(CATEGORIES));
  const c = CATEGORIES[category];
  const qty = 1 + Math.floor(rand() * 8);
  const discount = pick([0, 0, 0, 0.1, 0.15, 0.2, 0.3]);
  const sales = round2((c.price[0] + rand() * (c.price[1] - c.price[0])) * qty * (1 - discount) * (1 + day / 2000));
  const profit = round2(sales * (c.margin[0] + rand() * (c.margin[1] - c.margin[0]) - discount * 0.5));
  ORDERS.push({
    'Order ID': `TW-${2025 + Math.floor(day / 365)}-${String(i + 1).padStart(5, '0')}`,
    'Order Date': date,
    'Ship Mode': pick(SHIP_MODES),
    'Customer Name': cust.name,
    Segment: cust.segment,
    Region: cust.region,
    Category: category,
    'Sub-Category': pick(c.subs),
    Sales: sales,
    Quantity: qty,
    Discount: discount,
    Profit: profit,
  });
}

// 第二個資料來源：各區每月業績目標（示範和訂單資料在 FusionBI 裡 JOIN）
const TARGETS = [];
for (const region of REGIONS) {
  for (let m = 0; m < 24; m++) {
    const d = new Date(Date.UTC(2025, m, 1)).toISOString().slice(0, 10);
    const actual = ORDERS.filter((o) => o.Region === region && o['Order Date'].slice(0, 7) === d.slice(0, 7)).reduce((s, o) => s + o.Sales, 0);
    TARGETS.push({ Region: region, 'Target Month': d, 'Sales Target': Math.round((actual * (0.85 + rand() * 0.3)) / 1000) * 1000 });
  }
}

const field = (name, dataType, role, defaultAggregation, description) => ({
  name, columnClass: 'COLUMN', dataType, role, defaultAggregation, description,
});

const DATASOURCES = [
  {
    id: '2d935df8-fe7e-4fd8-bb14-35eb4ba31d45',
    name: 'Superstore 銷售',
    project: { id: 'cbec32db-a4a2-4308-b5f0-4fc67322f359', name: '範例' },
    description: '2025–2026 年的訂單明細：每列一筆訂單，含區域、客群、產品類別、銷售額與利潤。',
    rows: ORDERS,
    fields: [
      field('Order ID', 'STRING', 'DIMENSION', 'COUNT', '訂單編號'),
      field('Order Date', 'DATE', 'DIMENSION', 'YEAR', '下單日期'),
      field('Ship Mode', 'STRING', 'DIMENSION', 'COUNT', '運送方式'),
      field('Customer Name', 'STRING', 'DIMENSION', 'COUNT', '客戶名稱'),
      field('Segment', 'STRING', 'DIMENSION', 'COUNT', '客群：消費者 / 企業 / 小型辦公室'),
      field('Region', 'STRING', 'DIMENSION', 'COUNT', '銷售區域'),
      field('Category', 'STRING', 'DIMENSION', 'COUNT', '產品大類'),
      field('Sub-Category', 'STRING', 'DIMENSION', 'COUNT', '產品子類'),
      field('Sales', 'REAL', 'MEASURE', 'SUM', '銷售額（新台幣，已扣折扣）'),
      field('Quantity', 'INTEGER', 'MEASURE', 'SUM', '數量'),
      field('Discount', 'REAL', 'MEASURE', 'AVG', '折扣率（0–1）'),
      field('Profit', 'REAL', 'MEASURE', 'SUM', '利潤（新台幣）'),
    ],
  },
  {
    id: 'ba1da5d9-e92b-4ff2-ad91-4238265d877c',
    name: '業績目標',
    project: { id: '4862efd9-3c24-4053-ae1f-18caf18b6ffe', name: '財務' },
    description: '各區每月的業績目標，可和「Superstore 銷售」用區域與月份對照達成率。',
    rows: TARGETS,
    fields: [
      field('Region', 'STRING', 'DIMENSION', 'COUNT', '銷售區域'),
      field('Target Month', 'DATE', 'DIMENSION', 'MONTH', '目標月份（每月 1 日）'),
      field('Sales Target', 'REAL', 'MEASURE', 'SUM', '業績目標（新台幣）'),
    ],
  },
];

// ── VizQL 查詢（query-datasource）──────────────────────────────────────────────
const DATE_FUNCS = new Set(['YEAR', 'QUARTER', 'MONTH', 'WEEK', 'DAY', 'TRUNC_YEAR', 'TRUNC_QUARTER', 'TRUNC_MONTH', 'TRUNC_WEEK', 'TRUNC_DAY']);
const AGG_FUNCS = new Set(['SUM', 'AVG', 'MEDIAN', 'COUNT', 'COUNTD', 'MIN', 'MAX', 'STDEV', 'VAR']);

function dateFn(value, fn) {
  const d = new Date(value + 'T00:00:00Z');
  const iso = (x) => x.toISOString().slice(0, 10);
  switch (fn) {
    case 'YEAR': return d.getUTCFullYear();
    case 'QUARTER': return Math.floor(d.getUTCMonth() / 3) + 1;
    case 'MONTH': return d.getUTCMonth() + 1;
    case 'DAY': return d.getUTCDate();
    case 'WEEK': { const jan1 = Date.UTC(d.getUTCFullYear(), 0, 1); return Math.floor((d - jan1) / 604800000) + 1; }
    case 'TRUNC_YEAR': return iso(new Date(Date.UTC(d.getUTCFullYear(), 0, 1)));
    case 'TRUNC_QUARTER': return iso(new Date(Date.UTC(d.getUTCFullYear(), Math.floor(d.getUTCMonth() / 3) * 3, 1)));
    case 'TRUNC_MONTH': return iso(new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), 1)));
    case 'TRUNC_WEEK': { const dow = (d.getUTCDay() + 6) % 7; return iso(new Date(d - dow * 86400000)); }
    default: return value;
  }
}

function aggregate(values, fn) {
  const nums = values.filter((v) => v !== null && v !== undefined);
  switch (fn) {
    case 'SUM': return round2(nums.reduce((s, v) => s + v, 0));
    case 'AVG': return nums.length ? nums.reduce((s, v) => s + v, 0) / nums.length : null;
    case 'MIN': return nums.length ? nums.reduce((a, b) => (b < a ? b : a)) : null;
    case 'MAX': return nums.length ? nums.reduce((a, b) => (b > a ? b : a)) : null;
    case 'COUNT': return nums.length;
    case 'COUNTD': return new Set(nums).size;
    case 'MEDIAN': { const s = [...nums].sort((a, b) => a - b); return s.length ? (s.length % 2 ? s[(s.length - 1) / 2] : (s[s.length / 2 - 1] + s[s.length / 2]) / 2) : null; }
    case 'STDEV': case 'VAR': {
      if (nums.length < 2) return null;
      const m = nums.reduce((s, v) => s + v, 0) / nums.length;
      const v = nums.reduce((s, x) => s + (x - m) ** 2, 0) / (nums.length - 1);
      return fn === 'VAR' ? v : Math.sqrt(v);
    }
    default: throw new Error(`不支援的函數：${fn}`);
  }
}

const colName = (f) => f.fieldAlias || (f.function ? `${f.function}(${f.fieldCaption})` : f.fieldCaption);

function checkField(ds, caption) {
  if (!ds.fields.some((f) => f.name === caption)) {
    throw new Error(`Unknown field "${caption}". 可用欄位：${ds.fields.map((f) => f.name).join(', ')}`);
  }
}

function runQuery(ds, query, limit) {
  const fields = query?.fields;
  if (!Array.isArray(fields) || fields.length === 0) throw new Error('query.fields 至少要有一個欄位');
  for (const f of fields) {
    if (f.calculation) throw new Error('這個模擬伺服器不支援 calculation 欄位');
    checkField(ds, f.fieldCaption);
    if (f.function && !AGG_FUNCS.has(f.function) && !DATE_FUNCS.has(f.function)) throw new Error(`不支援的函數：${f.function}`);
  }

  let rows = ds.rows;
  for (const flt of query.filters ?? []) rows = applyFilter(ds, rows, flt);

  const dims = fields.filter((f) => !f.function || DATE_FUNCS.has(f.function));
  const meas = fields.filter((f) => f.function && AGG_FUNCS.has(f.function));
  const groups = new Map();
  for (const r of rows) {
    const key = dims.map((f) => (f.function ? dateFn(r[f.fieldCaption], f.function) : r[f.fieldCaption]));
    const k = JSON.stringify(key);
    if (!groups.has(k)) groups.set(k, { key, rows: [] });
    groups.get(k).rows.push(r);
  }
  let out = [...groups.values()].map(({ key, rows: rs }) => {
    const o = {};
    dims.forEach((f, i) => { o[colName(f)] = key[i]; });
    for (const f of meas) o[colName(f)] = aggregate(rs.map((r) => r[f.fieldCaption]), f.function);
    return o;
  });

  // 排序：sortPriority 小的先，sortDirection ASC / DESC
  const sorts = fields.filter((f) => f.sortDirection).sort((a, b) => (a.sortPriority ?? 99) - (b.sortPriority ?? 99));
  if (sorts.length) {
    out.sort((a, b) => {
      for (const f of sorts) {
        const x = a[colName(f)], y = b[colName(f)];
        const c = x === y ? 0 : x > y ? 1 : -1;
        if (c) return f.sortDirection === 'DESC' ? -c : c;
      }
      return 0;
    });
  }

  for (const f of fields) {
    if (typeof f.maxDecimalPlaces === 'number') for (const o of out) if (typeof o[colName(f)] === 'number') o[colName(f)] = Number(o[colName(f)].toFixed(f.maxDecimalPlaces));
  }

  const rowLimit = Math.min(limit ?? MAX_RESULT_LIMIT, MAX_RESULT_LIMIT);
  const truncated = out.length > rowLimit;
  if (truncated) out = out.slice(0, rowLimit);
  const result = { data: out };
  if (limit !== undefined || truncated) {
    result.mcp = {
      resultInfo: {
        returnedCount: out.length,
        truncated,
        ...(truncated ? { truncationReason: limit === undefined || limit > MAX_RESULT_LIMIT ? 'admin-cap' : 'requested-limit' } : {}),
      },
    };
  }
  return result;
}

function applyFilter(ds, rows, flt) {
  const caption = flt.field?.fieldCaption;
  if (!caption) throw new Error('filter.field.fieldCaption 必填');
  checkField(ds, caption);
  const val = (r) => (flt.field.function && DATE_FUNCS.has(flt.field.function) ? dateFn(r[caption], flt.field.function) : r[caption]);
  switch (flt.filterType) {
    case 'SET': {
      const set = new Set(flt.values ?? []);
      return rows.filter((r) => set.has(val(r)) !== !!flt.exclude);
    }
    case 'QUANTITATIVE_DATE': {
      const lo = flt.quantitativeFilterType === 'MAX' ? null : flt.minDate;
      const hi = flt.quantitativeFilterType === 'MIN' ? null : flt.maxDate;
      return rows.filter((r) => (!lo || r[caption] >= lo) && (!hi || r[caption] <= hi));
    }
    case 'QUANTITATIVE_NUMERICAL': {
      const lo = flt.quantitativeFilterType === 'MAX' ? null : flt.min;
      const hi = flt.quantitativeFilterType === 'MIN' ? null : flt.max;
      return rows.filter((r) => (lo == null || r[caption] >= lo) && (hi == null || r[caption] <= hi));
    }
    case 'MATCH': {
      return rows.filter((r) => {
        const s = String(r[caption]);
        const ok = (!flt.contains || s.includes(flt.contains)) && (!flt.startsWith || s.startsWith(flt.startsWith)) && (!flt.endsWith || s.endsWith(flt.endsWith));
        return ok !== !!flt.exclude;
      });
    }
    case 'TOP': {
      const m = flt.fieldToMeasure;
      if (!m?.fieldCaption) throw new Error('TOP 篩選需要 fieldToMeasure');
      const totals = new Map();
      for (const r of rows) totals.set(r[caption], [...(totals.get(r[caption]) ?? []), r[m.fieldCaption]]);
      const ranked = [...totals.entries()].map(([k, v]) => [k, aggregate(v, m.function ?? 'SUM')]).sort((a, b) => b[1] - a[1]);
      if (flt.direction === 'BOTTOM') ranked.reverse();
      const keep = new Set(ranked.slice(0, flt.howMany ?? 10).map(([k]) => k));
      return rows.filter((r) => keep.has(r[caption]));
    }
    default:
      throw new Error(`這個模擬伺服器不支援 filterType「${flt.filterType}」`);
  }
}

// ── 工作簿檢視（get-view-data）─────────────────────────────────────────────────
const nf = new Intl.NumberFormat('en-US', { minimumFractionDigits: 0, maximumFractionDigits: 0 });
const csvCell = (v) => { const s = String(v ?? ''); return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
const toCsv = (columns, rows) => [columns, ...rows].map((r) => r.map(csvCell).join(',')).join('\r\n');

function byKey(rows, keyFn, measures) {
  const m = new Map();
  for (const r of rows) {
    const k = keyFn(r);
    const a = m.get(k) ?? measures.map(() => 0);
    measures.forEach((f, i) => { a[i] += f(r); });
    m.set(k, a);
  }
  return [...m.entries()];
}

function filtered(viewFilters) {
  // Tableau 的 viewFilters 是「欄位名稱 → 值」，多個值用逗號分隔
  let rows = ORDERS;
  for (const [k, v] of Object.entries(viewFilters ?? {})) {
    const vals = new Set(String(v).split(',').map((s) => s.trim()));
    rows = rows.filter((r) => !(k in r) || vals.has(String(r[k])));
  }
  return rows;
}

// 工作表：回傳 [columns, rows]（數字是 Tableau 匯出時的格式化文字）
const SHEETS = {
  各區績效: (rows) => ['Region,Sales,Profit,Profit Ratio'.split(','), byKey(rows, (r) => r.Region, [(r) => r.Sales, (r) => r.Profit])
    .sort((a, b) => b[1][0] - a[1][0])
    .map(([k, [s, p]]) => [k, nf.format(s), nf.format(p), `${((p / s) * 100).toFixed(1)}%`])],
  月營收趨勢: (rows) => [['Month of Order Date', 'Sales'], byKey(rows, (r) => r['Order Date'].slice(0, 7), [(r) => r.Sales])
    .sort((a, b) => a[0].localeCompare(b[0]))
    .map(([k, [s]]) => [`${k}-01`, `$${nf.format(s)}`])],
  類別營收: (rows) => [['Category', 'Sub-Category', 'Sales'], byKey(rows, (r) => `${r.Category}|${r['Sub-Category']}`, [(r) => r.Sales])
    .sort((a, b) => b[1][0] - a[1][0])
    .map(([k, [s]]) => [...k.split('|'), nf.format(s)])],
  客群訂單數: (rows) => [['Segment', 'Number of Orders'], byKey(rows, (r) => r.Segment, [() => 1]).map(([k, [n]]) => [k, String(n)])],
  訂單明細: (rows) => [['Order ID', 'Order Date', 'Customer Name', 'Region', 'Category', 'Sales', 'Profit'],
    rows.map((r) => [r['Order ID'], r['Order Date'], r['Customer Name'], r.Region, r.Category, nf.format(r.Sales), nf.format(r.Profit)])],
};

const WORKBOOKS = [
  { id: '96a43833-27db-40b6-aa80-751efc776b9a', name: '銷售分析', project: { name: '範例' }, format: 'csv' },
  { id: '34b086f1-6f57-4150-ab1d-331d07d11de5', name: '營運儀表板（多工作表）', project: { name: '範例' }, format: 'sheets' },
  { id: '5f0ee2d4-8f3e-4cf1-9d8e-0c5a7d1e2b11', name: '訂單明細（S3 下載連結）', project: { name: '範例' }, format: 'link' },
];
const VIEWS = [
  { id: '4d18c547-bbb1-4187-ae5a-7f78b35adf2d', name: '各區績效', workbook: WORKBOOKS[0], sheets: ['各區績效'] },
  { id: '957f9629-1947-4a70-b52d-dc1b3ff997f3', name: '月營收趨勢', workbook: WORKBOOKS[0], sheets: ['月營收趨勢'] },
  // 儀表板：all-data 會回傳儀表板上每張工作表，示範一張工作表產生失敗（sheetStatus = ERROR）
  { id: 'c3b0e1f2-6a4d-4c4e-9a51-2f1f6b9d0a10', name: '營運總覽', workbook: WORKBOOKS[1], sheets: ['類別營收', '客群訂單數', '地圖（無法產生）'] },
  { id: 'e7a9d3c1-2b4f-4f6a-8c1d-9b0e3f5a7c21', name: '訂單明細', workbook: WORKBOOKS[2], sheets: ['訂單明細'] },
];

// resource_link 模擬：在本機開一個只聽 127.0.0.1 的 http 伺服器提供 CSV（真正的 Tableau MCP 是 S3 預先簽署網址）
const FILES = new Map();
let fileBase;
const fileServer = http.createServer((req, res) => {
  const body = FILES.get(req.url ?? '');
  if (!body) { res.writeHead(403, { 'Content-Type': 'text/plain' }); res.end('Request has expired'); return; }
  res.writeHead(200, { 'Content-Type': 'text/csv; charset=utf-8' });
  res.end('\uFEFF' + body); // 和 Tableau 匯出一樣帶 BOM
});
fileServer.listen(0, '127.0.0.1', () => { fileBase = `http://127.0.0.1:${fileServer.address().port}`; });
fileServer.unref();

function viewData({ viewId, viewFilters }) {
  const view = VIEWS.find((v) => v.id === viewId);
  if (!view) throw new Error(`View ${viewId} not found`);
  const rows = filtered(viewFilters);

  if (view.workbook.format === 'sheets') {
    return text(JSON.stringify(view.sheets.map((name) => {
      if (!SHEETS[name]) return { sheetName: name, columns: [], rows: [], sheetStatus: 'ERROR', errorDetail: 'Sheet could not be rendered: map service unavailable' };
      const [columns, data] = SHEETS[name](rows);
      return { sheetName: name, columns, rows: data, sheetStatus: 'OK' };
    })));
  }

  const [columns, data] = SHEETS[view.sheets[0]](rows);
  const csv = toCsv(columns, data);
  if (view.workbook.format === 'link') {
    if (!fileBase) throw new Error('下載服務還在啟動，請稍後再試');
    const path = `/view-data/${viewId}/${Date.now().toString(36)}.csv`;
    FILES.set(path, csv);
    setTimeout(() => FILES.delete(path), 5 * 60 * 1000).unref(); // 和預先簽署網址一樣，過一陣子就失效
    return {
      isError: false,
      content: [{
        type: 'resource_link', uri: fileBase + path, name: 'view-data.csv', mimeType: 'text/csv',
        description: 'View data (CSV) stored in S3. This is a short-lived presigned URL.',
      }],
    };
  }
  return text(JSON.stringify(csv)); // 官方預設：CSV 外面包一層 JSON 字串
}

// ── MCP（JSON-RPC over stdio，一行一則訊息）───────────────────────────────────
const text = (t) => ({ isError: false, content: [{ type: 'text', text: t }] });
const errorResult = (m) => ({ isError: true, content: [{ type: 'text', text: m }] });
const obj = (properties, required = []) => ({ type: 'object', properties, required });

const TOOLS = [
  { name: 'list-datasources', description: 'Retrieves a list of published data sources from a specified Tableau site.', inputSchema: obj({ filter: { type: 'string' }, limit: { type: 'number' } }) },
  { name: 'get-datasource-metadata', description: 'Fetches field metadata (name, data type, role, default aggregation, description) for the specified datasource.', inputSchema: obj({ datasourceLuid: { type: 'string' } }, ['datasourceLuid']) },
  {
    name: 'query-datasource',
    description: 'Run a Tableau VizQL query. fields: [{ fieldCaption, function?, fieldAlias?, sortDirection?, sortPriority?, maxDecimalPlaces? }]; filters: SET / QUANTITATIVE_DATE / QUANTITATIVE_NUMERICAL / MATCH / TOP.',
    inputSchema: obj({ datasourceLuid: { type: 'string' }, query: obj({ fields: { type: 'array' }, filters: { type: 'array' } }, ['fields']), limit: { type: 'number' } }, ['datasourceLuid', 'query']),
  },
  { name: 'list-workbooks', description: 'Retrieves a list of workbooks on a Tableau site.', inputSchema: obj({ filter: { type: 'string' }, limit: { type: 'number' } }) },
  { name: 'list-views', description: 'Retrieves a list of views on a Tableau site.', inputSchema: obj({ filter: { type: 'string' }, limit: { type: 'number' } }) },
  {
    name: 'get-view-data',
    description: "Retrieves data for the specified view in a Tableau workbook, including the user's filters.",
    inputSchema: obj({ viewId: { type: 'string' }, viewFilters: { type: 'object', additionalProperties: { type: 'string' } } }, ['viewId']),
  },
];

function callTool(name, args) {
  switch (name) {
    case 'list-datasources':
      return text(JSON.stringify(DATASOURCES.map(({ id, name, project, description }) => ({ id, name, project, description }))));
    case 'get-datasource-metadata': {
      const ds = DATASOURCES.find((d) => d.id === args.datasourceLuid);
      if (!ds) return errorResult(`Datasource ${args.datasourceLuid} not found`);
      return text(JSON.stringify({ datasourceDescription: ds.description, fieldGroups: [{ logicalTableId: null, fields: ds.fields }], parameters: [] }));
    }
    case 'query-datasource': {
      const ds = DATASOURCES.find((d) => d.id === args.datasourceLuid);
      if (!ds) return errorResult(`Datasource ${args.datasourceLuid} not found`);
      return text(JSON.stringify(runQuery(ds, args.query, args.limit)));
    }
    case 'list-workbooks':
      return text(JSON.stringify(WORKBOOKS.map(({ id, name, project }) => ({ id, name, project }))));
    case 'list-views':
      return text(JSON.stringify(VIEWS.map((v) => ({ id: v.id, name: v.name, contentUrl: `${v.workbook.name}/${v.name}`, workbook: { id: v.workbook.id } }))));
    case 'get-view-data':
      return viewData(args);
    default:
      throw Object.assign(new Error(`Unknown tool: ${name}`), { code: -32602 });
  }
}

const send = (msg) => process.stdout.write(JSON.stringify(msg) + '\n');
const rl = readline.createInterface({ input: process.stdin });
rl.on('line', (line) => {
  if (!line.trim()) return;
  let msg;
  try { msg = JSON.parse(line); } catch { return; }
  if (msg.id === undefined) return; // 通知（notifications/initialized 等）不必回應
  try {
    let result;
    switch (msg.method) {
      case 'initialize':
        result = { protocolVersion: msg.params?.protocolVersion ?? '2025-06-18', capabilities: { tools: {} }, serverInfo: { name: 'fusionbi-tableau-mcp-simulator', version: '1.0.0' } };
        break;
      case 'ping': result = {}; break;
      case 'tools/list': result = { tools: TOOLS }; break;
      case 'tools/call':
        try { result = callTool(msg.params?.name, msg.params?.arguments ?? {}); }
        catch (e) { if (e.code) throw e; result = errorResult(e.message); }
        break;
      default:
        throw Object.assign(new Error(`Method not found: ${msg.method}`), { code: -32601 });
    }
    send({ jsonrpc: '2.0', id: msg.id, result });
  } catch (e) {
    send({ jsonrpc: '2.0', id: msg.id, error: { code: e.code ?? -32603, message: e.message } });
  }
});
rl.on('close', () => process.exit(0));
