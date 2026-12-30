import { tr } from '@/i18n'
/**
 * 把技術性的錯誤訊息翻成「發生了什麼 + 怎麼修」。
 * 規則由上而下比對，第一個符合的生效；原始訊息永遠保留，可在「詳細訊息」展開。
 */
export interface Explained {
  /** 一句話說明發生什麼事 */
  title: string
  /** 修正步驟 */
  fix: string[]
  /** 建議的下一步（按鈕） */
  action?: { label: string; to: { name: string; query?: Record<string, string> } }
  /** 原始訊息 */
  raw: string
  /** info：不是錯誤，只是還需要使用者補資料（顯示成藍色提醒） */
  tone?: 'error' | 'info'
}

type Rule = { test: RegExp; make: (m: RegExpMatchArray, raw: string) => Omit<Explained, 'raw'> }

const toAi = { label: tr('前往 AI 設定'), to: { name: 'settings', query: { tab: 'ai' } } }
const toSources = { label: tr('前往資料來源設定'), to: { name: 'settings', query: { tab: 'sources' } } }

/** DuckDB 會在錯誤裡附上相近欄位名稱 */
function candidates(raw: string) {
  const m = raw.match(/Candidate bindings:\s*([^\n]+)/i)
  return m ? m[1]!.replace(/"/g, '').trim() : ''
}

const rules: Rule[] = [
  // ── 視覺效果規格 ──
  {
    test: /視覺效果「(.+?)」\s*需要 x 欄位/,
    make: m => ({
      title: tr('「{0}」這張圖還沒選 X 軸（類別）', m[1]),
      fix: [tr('點一下這張圖選取它'), tr('右側「視覺效果 → 資料欄位」'), tr('在「X 軸」選一個類別欄位，例如月份、區域、產品'), tr('或者用不到的話，按圖右上角的 🗑 刪除')],
    }),
  },
  {
    test: /視覺效果「(.+?)」\s*需要至少一個 y 欄位/,
    make: m => ({
      title: tr('「{0}」這張圖還沒選 Y 軸（數值）', m[1]),
      fix: [tr('點一下這張圖選取它'), tr('右側「資料欄位」：在「Y 軸 / 值」勾一個數值欄位'), tr('查詢裡沒有數值欄位的話，加上 SUM(…) 這類彙總，或請 Copilot 幫你改查詢')],
    }),
  },
  {
    test: /視覺效果「(.+?)」\s*缺少 SQL/,
    make: m => ({
      title: tr('「{0}」還沒有設定資料', m[1]),
      fix: [tr('選取這張圖，在右側「資料欄位」寫一段 SELECT 查詢並按「執行」'), tr('不熟 SQL 的話，可以請 Copilot 幫這張圖寫查詢')],
    }),
  },
  {
    test: /只能是單一 SELECT/,
    make: () => ({
      title: tr('SQL 只能是一段查詢（SELECT 或 WITH 開頭）'),
      fix: [tr('刪掉多餘的分號後面的語句'), tr('不能使用 INSERT / UPDATE / DELETE / CREATE 等會修改資料的語法')],
    }),
  },

  // ── DuckDB SQL 錯誤 ──
  {
    test: /Referenced column "?([^"\s]+)"? not found/i,
    make: (m, raw) => ({
      title: tr('找不到欄位「{0}」', m[1]),
      fix: [
        tr('檢查欄位名稱的拼字與大小寫'),
        candidates(raw) ? tr('這張表有的欄位包括：{0}', candidates(raw)) : tr('到右側「資料」窗格展開資料表，看實際的欄位名稱'),
        tr('如果欄位來自另一張表，需要先 JOIN 那張表，或在「合併資料表」建立合併'),
      ],
    }),
  },
  {
    test: /Table with name "?([\w.]+)"? does not exist/i,
    make: m => ({
      title: tr('找不到資料表「{0}」', m[1]),
      fix: [tr('這份報表還沒加入這個資料集：按 Ribbon 的「取得資料」加入'), tr('或是名稱打錯：到右側「資料」窗格看「此報表的資料表」的正確名稱')],
    }),
  },
  {
    test: /Parser Error|syntax error at or near/i,
    make: () => ({
      title: tr('SQL 語法錯誤'),
      fix: [tr('檢查括號、逗號、引號是否成對'), tr('中文欄位名稱或含特殊字元的名稱要用雙引號包起來，例如 "營收"'), tr('不熟 SQL 的話，可以請 Copilot 幫你檢查或改寫查詢')],
    }),
  },
  {
    test: /Conversion Error|Could not convert|Cannot compare values/i,
    make: () => ({
      title: tr('資料型別不符（例如把文字當數字計算）'),
      fix: [tr('確認 Y 軸選的是數值欄位'), tr('需要時用 CAST(欄位 AS DOUBLE) 或 CAST(欄位 AS DATE) 轉型')],
    }),
  },
  {
    test: /Binder Error.*(aggregate|GROUP BY)/i,
    make: () => ({
      title: tr('分組設定不正確：沒有彙總的欄位必須放進 GROUP BY'),
      fix: [tr('在 SQL 最後加上 GROUP BY ALL'), tr('或請 Copilot 幫你修正分組')],
    }),
  },

  // ── AI（Claude / Azure OpenAI） ──
  {
    test: /credit balance|insufficient_quota|billing|額度不足/i,
    make: () => ({
      title: tr('AI 的 API 額度不足'),
      fix: [tr('Claude：到 platform.claude.com → Settings → Billing 儲值，或連結 Max / Team 方案的每月額度'), tr('Azure OpenAI：到 Azure Portal 檢查配額'), tr('儲值後回到設定頁按「測試連線」確認')],
      action: toAi,
    }),
  },
  {
    test: /invalid x-api-key|authentication_error|Incorrect API key|\b401\b|Unauthorized|Access denied due to invalid subscription key/i,
    make: () => ({
      title: tr('AI 的 API 金鑰無效或沒有讀到'),
      fix: [tr('檢查 .env 的 ANTHROPIC_API_KEY（或 AZURE_OPENAI_API_KEY）是否完整、沒有多餘空格或引號'), tr('改完 .env 後要執行 bash restart.sh'), tr('到「設定 → AI 模型」看金鑰狀態的末 4 碼是否正確')],
      action: toAi,
    }),
  },
  {
    test: /not_found_error|model.*(not found|does not exist)|DeploymentNotFound/i,
    make: () => ({
      title: tr('找不到指定的 AI 模型'),
      fix: [tr('到「設定 → AI 模型」把模型改回 claude-sonnet-5-5'), tr('Azure OpenAI 請確認「部署名稱」和 Azure 上建立的一致')],
      action: toAi,
    }),
  },
  {
    test: /\b429\b|rate.?limit|overloaded|529/i,
    make: () => ({ title: tr('AI 服務暫時忙碌或達到速率上限'), fix: [tr('等 30 秒到 1 分鐘再試一次'), tr('經常發生的話，可以到 Console 查看帳號的速率限制')] }),
  },
  {
    test: /尚未設定 AI|LlmNotConfigured|not configured|沒有設定.*模型/i,
    make: () => ({ title: tr('還沒設定 AI 模型'), fix: [tr('到「設定 → AI 模型」選 Anthropic Claude 或 Azure OpenAI'), tr('填入金鑰（或放在 .env），按「測試連線」')], action: toAi }),
  },
  {
    test: /沒有回傳報表規格|無法產生有效的報表規格/,
    make: () => ({ title: tr('AI 這次沒能產生可用的報表'), fix: [tr('把需求描述得更具體，例如「X 軸用月份、Y 軸用營收加總」'), tr('確認已加入需要的資料集'), tr('或改用手動方式：新增視覺效果，在「資料欄位」寫 SQL 查詢')] }),
  },

  // ── 連線 / MCP ──
  {
    test: /ECONNREFUSED|Failed to fetch|NetworkError|無法連線到後端|Load failed/i,
    make: () => ({ title: tr('連不上 FusionBI 後端'), fix: [tr('在專案資料夾執行 bash restart.sh'), tr('終端機看到「Now listening on: http://localhost:5080」後再重新整理')] }),
  },
  {
    test: /proxy tunnel|\b403\b|Forbidden/i,
    make: () => ({
      title: tr('連線被拒絕（403）'),
      fix: [tr('這個 MCP 服務拒絕了連線：可能需要 API 金鑰 / Token，或被公司網路 / 防火牆擋住'), tr('到「設定 → 資料來源」確認網址與 headers'), tr('只是範例來源的話，可以先停用它')],
      action: toSources,
    }),
  },
  {
    test: /timed out|timeout|TaskCanceled|逾時/i,
    make: () => ({ title: tr('連線逾時'), fix: [tr('MCP 服務回應太慢或沒有啟動'), tr('第一次用 npx 啟動 MCP 需要下載套件，等一下再試'), tr('可以在資料來源設定把逾時秒數調高')], action: toSources }),
  },
  {
    test: /ENOENT|No such file or directory|is not recognized|command not found|找不到.*(指令|檔案)/i,
    make: () => ({ title: tr('找不到 MCP 的啟動程式或檔案'), fix: [tr('stdio 類型的 MCP 需要先安裝 Node.js（npx）'), tr('確認資料來源設定中的指令與檔案路徑正確')], action: toSources }),
  },
  {
    test: /required|必填|missing.*(argument|parameter)|Invalid.*param/i,
    make: () => ({
      title: tr('還需要填寫參數'),
      fix: [tr('這個資料集要先填好必要的參數（例如開始 / 結束日期）才能取資料'), tr('在參數欄位填入值，日期格式是 YYYY-MM-DD；報表中可到「資料」窗格的資料集設定或篩選列的參數補上')],
      tone: 'info',
    }),
  },
  {
    test: /JSON/i,
    make: () => ({ title: tr('JSON 格式錯誤'), fix: [tr('檢查大括號、逗號、雙引號是否正確'), tr('字串要用雙引號 "，不能用單引號')] }),
  },
]

export function explain(raw: string): Explained {
  const text = (raw ?? '').trim()
  // 「資料集 X 取資料失敗：<原因>」→ 說明原因並標出資料集
  const ds = text.match(/(?:dataset|資料集)「(.+?)」\s*取資料失敗[:：]\s*([^]*)/)
  for (const r of rules) {
    const m = (ds?.[2] ?? text).match(r.test)
    if (m) {
      const e = r.make(m, text)
      return { ...e, title: ds ? tr('資料集「{0}」取不到資料：{1}', ds[1], e.title) : e.title, raw: text }
    }
  }
  // 一行、不長的訊息本身就說清楚了（例如「沒有權限使用自訂資料集…」）：直接顯示，不加通用步驟和詳細訊息
  const plain = text.replace(/[。.]\s*$/, '')
  if (plain && plain.length <= 160 && !/\n/.test(plain)) return { title: plain, fix: [], raw: '' }
  const first = text.split(/\n|。/)[0] ?? text
  return {
    title: first.length > 80 ? first.slice(0, 80) + '…' : first || tr('發生錯誤'),
    fix: [tr('展開「詳細訊息」看完整內容'), tr('可以把詳細訊息貼給開發人員或 Claude 協助判斷')],
    raw: text,
  }
}
