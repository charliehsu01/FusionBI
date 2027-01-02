import { tr } from '@/i18n'
import type { CatalogDataset, Catalog } from '@/api/types'
import { isBuiltInSource } from '@/utils/catalog'

/**
 * 資料集的分類頁籤（「加入資料集」視窗與「工具」頁共用）：
 * 公司資料來源（有權限的連線）、自訂資料集（自己上傳 / 分享給我）、公開資料集（管理員上傳的與政府開放資料）、範例資料。
 * 平常用的是公司的資料，範例資料很少用到，所以分開放、預設先看公司資料來源。
 */
export type DataTab = 'company' | 'custom' | 'public' | 'sample'

const UPLOADS = 'uploads'
const OPEN_DATA = 'opendata-files'

export const TAB_ORDER: DataTab[] = ['company', 'custom', 'public', 'sample']

export const dataTabs = (): { id: DataTab; label: string; hint: string }[] => [
  { id: 'company', label: tr('公司資料來源'), hint: tr('系統管理員設定、你有權限使用的資料來源') },
  { id: 'custom', label: tr('自訂資料集'), hint: tr('你上傳的 CSV / Excel、自己連線的資料庫，以及別人分享給你的資料集') },
  { id: 'public', label: tr('公開資料集'), hint: tr('管理員上傳給大家用的資料，以及政府開放資料') },
  { id: 'sample', label: tr('範例資料'), hint: tr('內建的練習資料，可以用來試做報表') },
]

/** 一個資料集屬於哪個頁籤（上傳的資料集依分組：管理員上傳的公開資料集，或自己的 / 分享給我的） */
export function tabOf(sourceId: string, d?: CatalogDataset): DataTab {
  if (isBuiltInSource(sourceId)) return 'sample'
  if (sourceId === OPEN_DATA) return 'public'
  if (sourceId === UPLOADS) return d?.group === '公開資料集' ? 'public' : 'custom'
  return 'company'
}

export type TabSource = Catalog['sources'][number] & { tab: DataTab }

/**
 * 每個來源依頁籤拆開（上傳的資料集會拆成公開 / 自訂兩組），只留符合搜尋的資料集。
 * 還在讀取、出錯或沒有資料集的來源也會留著（放在它所屬的頁籤），讓人看得到狀態。
 */
export function groupByTab(catalog: Catalog | undefined, match: (d: CatalogDataset) => boolean): TabSource[] {
  const out: TabSource[] = []
  for (const src of catalog?.sources ?? []) {
    const byTab = new Map<DataTab, CatalogDataset[]>()
    for (const d of src.datasets) {
      const t = tabOf(src.sourceId, d)
      if (!byTab.has(t)) byTab.set(t, [])
      if (match(d)) byTab.get(t)!.push(d)
    }
    if (!byTab.size) byTab.set(tabOf(src.sourceId), [])
    for (const [tab, datasets] of byTab) out.push({ ...src, datasets: groupTogether(datasets), tab })
  }
  return out
}

/** 沒選過頁籤時先看哪一個：第一個有資料集的（公司資料來源優先） */
export const firstTab = (groups: TabSource[]): DataTab =>
  TAB_ORDER.find(t => groups.some(s => s.tab === t && s.datasets.length)) ?? 'company'

/** 同一分組的資料集排在一起（分組照第一次出現的順序，組內順序不變），分組標題才不會重複出現 */
function groupTogether(list: CatalogDataset[]): CatalogDataset[] {
  const order = new Map<string, number>()
  list.forEach(d => { const g = d.group ?? ''; if (!order.has(g)) order.set(g, order.size) })
  return list.map((d, i) => ({ d, i })).sort((a, b) => order.get(a.d.group ?? '')! - order.get(b.d.group ?? '')! || a.i - b.i).map(x => x.d)
}
