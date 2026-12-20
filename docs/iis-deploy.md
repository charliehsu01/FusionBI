# 在 IIS 部署 FusionBI

FusionBI 用 **單一站台** 部署：ASP.NET Core 後端同時提供 API（`/api/...`）與前端畫面（`wwwroot`）。

## 為什麼不拆成前後端兩個站台

| | 單一站台（建議） | 前後端兩個站台 |
|---|---|---|
| 登入 | Cookie 同網域，直接可用 | 跨網域 cookie 需要 `SameSite=None` + HTTPS + CORS 帶憑證，設定容易出錯 |
| CORS | 不需要 | 每個前端網址都要加進白名單 |
| 版本一致 | 前後端一起部署，不會一邊新一邊舊 | 兩邊要同步部署 |
| 設定檔 | 不需要前端 config 指定 API 網址 | 每個環境要改前端設定 |
| IIS | 一個站台、一個應用程式集區 | 兩個站台，外加 URL Rewrite / 反向代理 |

前端是純靜態檔，沒有自己的伺服器邏輯，放在後端站台裡最單純。
同一份部署包可以放在 **站台根目錄**（`https://bi.company.com/`）或 **虛擬目錄**（`https://intranet.company.com/FusionBI/`），不需要重新建置：後端回傳畫面時會自動帶入正確的路徑。

---

## 一、伺服器準備（只做一次）

1. **IIS**：啟用「網頁伺服器（IIS）」角色。
2. **ASP.NET Core Hosting Bundle**：到 https://dotnet.microsoft.com/download/dotnet/10.0 下載「Hosting Bundle」安裝（內含 .NET 執行階段與 IIS 的 ASP.NET Core Module）。安裝後執行 `iisreset`。
3. **Node.js（LTS）**：只有在使用 stdio 類型的 MCP（例如範例的 Google Toolbox、Tableau MCP 用 `npx` 啟動）時需要。安裝時勾選加入 PATH。
   伺服器需要能連到 npm registry（第一次會下載 MCP 套件），或事先在伺服器上執行一次 `npx -y @toolbox-sdk/server@1.20.0 --version` 預先下載。
4. **資料位置**：報表、設定、帳號預設存在**站台資料夾裡的 `App_Data`**（例如 `D:\FusionBI\App_Data`），第一次啟動會自動建立。
   IIS 預設禁止從網址存取 `App_Data`，所以不會被下載。
   想改到別的位置（例如獨立的資料磁碟），修改 `appsettings.Production.json` 的 `Storage:DataDirectory`（可填絕對路徑），或設定環境變數 `Storage__DataDirectory`。

## 二、產生部署包

在開發電腦（Mac）專案根目錄：

```bash
bash publish-iis.sh
```

在 Windows（兩種擇一）：

```bat
publish-iis.bat
```

```powershell
powershell -ExecutionPolicy Bypass -File .\publish-iis.ps1
```

`publish-iis.bat` 是純批次檔版本，不需要 PowerShell（公司電腦擋 PowerShell 腳本時用它），也可以直接在檔案總管裡雙擊。

產出 `publish/FusionBI-iis.zip`（已包含前端、後端、`web.config`、範例資料；不含 `.env`、帳號與金鑰）。

## 三、建立 IIS 站台

1. 把 zip 解壓到例如 `D:\FusionBI`（`web.config` 和 `FusionBI.Api.dll` 要在這一層）。
2. IIS 管理員 →「應用程式集區」→ 新增：
   - 名稱：`FusionBI`
   - **.NET CLR 版本：沒有受控碼（No Managed Code）**
   - 進階設定：
     - 「載入使用者設定檔」：**True**（npx 需要使用者設定檔來快取套件）
     - 「啟動模式」：AlwaysRunning、「閒置逾時」：0（選用，避免第一次開啟很慢、常駐看板中斷）
3. 二選一：
   - **獨立站台**：「站台」→ 新增網站，實體路徑 `D:\FusionBI`，應用程式集區選 `FusionBI`，設定繫結（建議 HTTPS）。
   - **掛在既有站台底下**：在既有站台按右鍵 →「新增應用程式」，別名 `FusionBI`，實體路徑同上，應用程式集區選 `FusionBI`。網址就會是 `https://既有站台/FusionBI/`。
4. **權限**：讓應用程式集區身分可以讀寫 `App_Data`（以系統管理員開 PowerShell）：

   ```powershell
   New-Item -ItemType Directory -Force "D:\FusionBI\App_Data" | Out-Null
   icacls "D:\FusionBI\App_Data" /grant "IIS AppPool\FusionBI:(OI)(CI)M"
   ```

## 四、機密設定（API 金鑰）

二選一：

- **`.env` 檔（最簡單）**：在站台資料夾 `D:\FusionBI\.env` 放金鑰，格式和開發時一樣：

  ```
  ANTHROPIC_API_KEY=sk-ant-...
  ```

  `publish-iis.ps1 -Deploy` 更新時會保留這個檔案。也可以放在別處，再用環境變數 `FUSIONBI_ENV_FILE` 指定完整路徑。

- **應用程式集區環境變數（不落地檔案）**：

  ```powershell
  & "$env:windir\system32\inetsrv\appcmd.exe" set config -section:system.applicationHost/applicationPools `
    /+"[name='FusionBI'].environmentVariables.[name='ANTHROPIC_API_KEY',value='sk-ant-...']" /commit:apphost
  ```

  不要寫在站台的 `web.config`：每次部署都會被覆蓋，而且容易被一起複製出去。

## 五、第一次開啟

1. 瀏覽 `https://你的站台/`（或 `/FusionBI/`）。
2. 第一次啟動會自動：
   - 把範例資料複製到 `App_Data`（資料夾是空的才會複製）
   - 建立預設管理員 `admin` / `FusionBI@admin`，**第一次登入必須修改密碼**
3. 用管理員登入 →「設定 → 資料來源」設定正式的 MCP 連線、「設定 → AI 模型」、「設定 → 使用者」新增員工帳號。

### 用公司 Microsoft 帳號登入（選用）

站台設定好 HTTPS 之後，可以啟用 Microsoft Entra ID 登入，步驟見 [entra-id.md](entra-id.md)。伺服器需要能連到 `https://login.microsoftonline.com`。

## 六、更新版本

在 Windows 伺服器上直接部署（會先放 `app_offline.htm` 讓 IIS 釋放檔案，再覆蓋，保留 `.env`、logs 與 `App_Data`）：

```bat
publish-iis.bat D:\FusionBI
```

```powershell
powershell -ExecutionPolicy Bypass -File .\publish-iis.ps1 -Deploy "D:\FusionBI"
```

站台資料夾在 `C:\inetpub` 底下等需要權限的位置時，請用「以系統管理員身分執行」開命令提示字元再執行。

或手動：在站台資料夾放一個 `app_offline.htm` → 解壓新版 zip **覆蓋**（不要先刪除站台資料夾，也不要刪 `.env`、`App_Data`）→ 刪掉 `app_offline.htm`。
部署包裡沒有 `App_Data`，覆蓋時不會動到資料。

> ⚠️ 資料和程式在同一個資料夾：**不要整個刪掉站台資料夾重裝**；用 Web Deploy 時不要勾「刪除目的地的其他檔案」。
> 備份：定期複製 `D:\FusionBI\App_Data`，重點是 `fusionbi.db`（後台資料庫，含加密金鑰環）。複製前先停掉應用程式集區，或連同 `fusionbi.db-wal` 一起複製。

### 搬到另一台主機（資料要保留）

所有資料都在 `App_Data` 裡，整個資料夾一起搬就好：

| 內容 | 說明 | 一定要帶 |
|---|---|---|
| `fusionbi.db`（和 `-wal`、`-shm`） | 後台資料庫：資料來源連線、AI 設定（金鑰已加密）、帳號、報表、資料模型、快照、加密金鑰環 | ✅ |
| `database.json` | 改用 SQL Server 時才有：連線設定 | 有就帶 |
| `opendata\`、`samples\` | 本機檔案資料、範例 | 有用到就帶 |
| `cache\` | MCP 目錄快取 | 不用，會自動重建 |

步驟：舊主機停掉應用程式集區 → 複製整個 `App_Data`（和站台資料夾裡的 `.env`，如果有用）→ 新主機照上面步驟部署好程式 → 把 `App_Data` 放進新站台資料夾、設定權限（`icacls` 那一步）→ 啟動。

> 改用 **SQL Server** 的話：報表、帳號、設定與金鑰環都在資料庫裡，新主機只要帶 `App_Data\database.json`（或設定環境變數 `FUSIONBI_DB_PROVIDER=sqlServer`、`FUSIONBI_DB_CONNECTION`），指到同一個資料庫即可。
>
> **從舊版升級**：舊版把資料存成 `App_Data` 裡的 JSON 檔（`settings.json`、`users.json`、`keys\`、`reports\`…）。新版第一次啟動時會自動匯入 `fusionbi.db`，原本的檔案保留當備份，不用手動處理。
>
> 金鑰環沒有綁定機器，所以直接複製就能在新主機解密。也因此 `App_Data` 要當機密資料保管，不要放進 git 或公開分享。
>
> 本機開發（`bash restart.sh`）用的是專案裡的 `data\` 資料夾，內容一樣。`fusionbi.db` 不在 git 裡，換電腦 clone 之後要另外複製它。

## 七、疑難排解

| 狀況 | 原因與處理 |
|---|---|
| HTTP 500.19 | 沒裝 Hosting Bundle，或裝完沒有 `iisreset` |
| HTTP 500.30 / 500.31 | 程式啟動失敗：把 `web.config` 的 `stdoutLogEnabled` 改成 `true`，看 `logs\stdout_*.log`；常見是 `App_Data` 沒有寫入權限 |
| 存檔、刪除報表回 405 | WebDAV 攔截 PUT / DELETE；部署包的 `web.config` 已移除 WebDAV，若被改過請加回 `<remove name="WebDAVModule" />` |
| stdio MCP 連不上（找不到 npx） | 伺服器沒裝 Node.js，或裝完沒有重啟 IIS（PATH 沒更新），或應用程式集區沒有「載入使用者設定檔」 |
| HTTP 類型的 MCP 連不上，錯誤是 HTTP 405 / 404 | 對方可能是只支援舊版 SSE 的 MCP server：連線方式改選「SSE（舊版 HTTP+SSE）」，網址通常結尾是 `/sse`（選 HTTP 時系統也會自動改用 SSE 重試一次） |
| 登入後馬上被登出 | 多台伺服器負載平衡時，資料資料夾（含 `keys`）必須共用：把 `Storage:DataDirectory` 指到共用位置，或改用 SQL Server（設定 → 資料庫） |
| 啟動失敗，log 寫「無法使用後台資料庫」 | 資料庫連不上或帳號權限不足（第一次要能建立資料表）。修正連線，或刪除 `App_Data\database.json` 改回預設的本機 SQLite |
| 上傳 CSV / Excel 失敗，HTTP 404.13 | 檔案超過 IIS 的請求大小上限。部署包的 `web.config` 是 200 MB（`requestLimits maxAllowedContentLength`）；如果在「設定 → 一般」把單檔上限調到更大，這裡也要一起調大 |
| 上傳的自訂資料集在哪裡 | 說明與權限在後台資料庫，資料本身壓縮存在 `App_Data\uploads\`。備份時連同這個資料夾一起備份；多台伺服器時這個資料夾也要共用 |
| 掛在虛擬目錄時畫面空白 | 確認是用「新增應用程式」（不是「新增虛擬目錄」），而且應用程式集區是 `FusionBI` |

## 其他部署方式

- **Docker**：`docker compose up -d --build`（見 README）
- **反向代理（Nginx 等）掛在子路徑**：設定 `PathBase=/FusionBI`（環境變數或 appsettings），IIS 虛擬目錄不需要設定這項。
