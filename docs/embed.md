# 在其他系統嵌入 FusionBI 報表（iframe）

給要把 FusionBI 報表放進自己系統（ERP、入口網站…）的開發人員。

## 流程

```
使用者打開你的系統的頁面
  → 你的「後端」帶 API 金鑰呼叫 FusionBI，拿到一個 token（伺服器之間，使用者看不到金鑰）
  → 頁面放 <iframe src="https://bi.company.com/embed/報表ID?token=…">
  → FusionBI 驗證 token，換成只能看這份報表的唯讀連線
  → 報表可以一直開著：切頁、篩選、自動更新都正常
```

- token **只能用一次**，而且只在短時間內有效（預設 60 秒，管理員可調整）：拿到後馬上放進 iframe。
- 打開之後可以一直開著，不受 token 時間限制；連線閒置太久（預設 8 小時）才會失效，有人操作或自動更新就會延長。
- 直接打開報表網址、沒有 token 的人看不到報表。
- 可以嵌入任何一份報表，要顯示哪一份由 iframe 網址裡的報表 id 決定。

## 1. 取得 API 金鑰

請 FusionBI 管理員在 **設定 → 嵌入 → 新增系統** 建立你的系統，取得 API 金鑰（`fbk_` 開頭）。管理員可以設定：

- **可以來換 token 的位址**：你的後端伺服器的 IP、IP 範圍（例如 `10.0.0.0/24`）或主機名稱。其他位址就算拿到金鑰也換不到 token。
- **token 有效時間**：換到 token 後多久內要打開 iframe。

金鑰只會顯示一次，請放在**後端**的設定（例如環境變數 `FUSIONBI_API_KEY`），**不能**寫在網頁、JavaScript 或手機 App 裡。

## 2. 後端換 token

只要帶金鑰，不用帶任何內容：

```bash
curl -X POST https://bi.company.com/api/embed/token -H "X-Api-Key: fbk_xxxxxxxx"
```

回傳：

```json
{
  "token": "…",
  "expiresAt": "2026-12-26T02:00:00Z",
  "embedUrl": "https://bi.company.com/embed/"
}
```

錯誤：`401` 金鑰錯誤 / 系統被停用；`403` 你的伺服器位址不在允許清單（回應裡會寫 FusionBI 看到的位址）。

範例（C#）：

```csharp
var http = new HttpClient();
http.DefaultRequestHeaders.Add("X-Api-Key", Environment.GetEnvironmentVariable("FUSIONBI_API_KEY"));
var res = await http.PostAsync("https://bi.company.com/api/embed/token", null);
res.EnsureSuccessStatusCode();
var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
```

範例（Node.js）：

```js
const res = await fetch('https://bi.company.com/api/embed/token', {
  method: 'POST',
  headers: { 'X-Api-Key': process.env.FUSIONBI_API_KEY },
})
const { token } = await res.json()
```

## 3. 頁面放 iframe

```html
<iframe src="https://bi.company.com/embed/sales-overview?token={{ token }}" style="width:100%;height:800px;border:0"></iframe>
```

`sales-overview` 換成要顯示的報表 id（在報表的「發佈 / 常駐」視窗裡看得到）。網址後面可以再加：

| 參數 | 說明 |
|---|---|
| `&refresh=300` | 每 300 秒自動更新（預設 300；`0` = 不自動更新） |
| `&header=0` | 不顯示上方的標題列與頁籤（只剩報表） |
| `&copilot=0` | 不顯示右下角的「問 Copilot」（預設會顯示：Ask 模式，只能詢問這份報表的資料，不會修改報表；每小時最多 30 次） |
| `&filters=0` | 不顯示篩選列（日期區間、參數、點圖表產生的篩選）；預設會顯示，讓看報表的人可以篩選 |
| `&lang=en` | 畫面語言：`zh-TW`（繁體中文）、`zh-CN`（簡體中文）、`en`（英文）。不加就跟著看的人的瀏覽器語言；Copilot 也會用這個語言回答。「發佈」視窗的「畫面語言」選好後，網址會自動帶上 |

每次顯示頁面都要重新換一個 token（不要把 token 存起來重複使用）。

## 常駐畫面（電視牆、值班螢幕）

報表「發佈」視窗裡的常駐網址也一樣用 token 開啟，不用登入 FusionBI：

| 網址 | 說明 |
|---|---|
| `/view/{報表}?refresh=300&token=…` | 即時：每 300 秒重新查詢 |
| `/view/{報表}?mode=snapshot` | 快照：顯示最後一次發佈的固定結果，**要登入**（能檢視這份報表的人才看得到），不用 token；舊的 `&token=…` 網址仍可用。超過發佈時選的保存期限就顯示「快照已過期」，要擁有者重新發佈 |

FusionBI 管理員也可以在報表的「發佈」視窗按「開啟」或「複製」，直接拿到已帶 token 的網址（電視牆、預覽用），不用金鑰、也不用自己呼叫 API。預設使用內建的「發佈視窗」系統（第一次使用時自動建立，在「設定 → 嵌入」可以停用或刪除，停用後用它開的畫面會立即失效），也可以改選其他系統；「在這裡測試 iframe」可以直接看嵌入的結果。

換到 token 後在設定的秒數內打開，之後畫面可以一直開著；即時模式每次自動更新都會延長連線。即時畫面上方有篩選列（日期區間、參數；點圖表產生的篩選也會顯示在這裡，可以清除）；快照是發佈當時的固定結果，不能篩選。

只看 token、不看是否登入 FusionBI：沒有 token 的人（包括已登入的人）都看不到報表。

## 注意

- 嵌入看到的資料和報表本身一樣，**不會依你的使用者過濾**；誰能進你的系統的這個頁面，就能看到報表。
- 嵌入連線只能看 iframe 打開的那一份報表（唯讀），看不到其他報表、設定或 Copilot。
- 管理員停用或刪除你的系統時，已經開著的畫面會立即失效；重新產生金鑰只影響之後換 token。
- 「可以來換 token 的位址」比對的是 FusionBI 看到的連線位址。FusionBI 前面有反向代理或負載平衡（IIS 直接架設除外）時，看到的會是代理的位址，請管理員依回應裡的位址設定。
- 你的系統和 FusionBI 不同網域（例如 `erp.other.com` 嵌入 `bi.company.com`）時，FusionBI 要用 https，瀏覽器也要允許 iframe 的 cookie；同一個網域底下（例如 `erp.company.com` 和 `bi.company.com`）沒有這個問題。
