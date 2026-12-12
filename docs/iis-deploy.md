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
4. **資料資料夾**：建立 `C:\FusionBI\data`（報表、設定、帳號都存在這裡，**放在站台資料夾以外**，部署新版本時才不會被覆蓋）。
   要放別的位置：修改站台裡的 `appsettings.Production.json` 的 `Storage:DataDirectory`，或設定環境變數 `Storage__DataDirectory`。

## 二、產生部署包

在開發電腦（Mac）專案根目錄：

```bash
bash publish-iis.sh
```

在 Windows：

```powershell
powershell -ExecutionPolicy Bypass -File .\publish-iis.ps1
```

產出 `publish/FusionBI-iis.zip`（已包含前端、後端、`web.config`、範例資料；不含 `.env`、帳號與金鑰）。

## 三、建立 IIS 站台

1. 把 zip 解壓到例如 `C:\inetpub\FusionBI`。
2. IIS 管理員 →「應用程式集區」→ 新增：
   - 名稱：`FusionBI`
   - **.NET CLR 版本：沒有受控碼（No Managed Code）**
   - 進階設定：
     - 「載入使用者設定檔」：**True**（npx 需要使用者設定檔來快取套件）
     - 「啟動模式」：AlwaysRunning、「閒置逾時」：0（選用，避免第一次開啟很慢、常駐看板中斷）
3. 二選一：
   - **獨立站台**：「站台」→ 新增網站，實體路徑 `C:\inetpub\FusionBI`，應用程式集區選 `FusionBI`，設定繫結（建議 HTTPS）。
   - **掛在既有站台底下**：在既有站台按右鍵 →「新增應用程式」，別名 `FusionBI`，實體路徑同上，應用程式集區選 `FusionBI`。網址就會是 `https://既有站台/FusionBI/`。
4. **權限**：讓應用程式集區身分可以讀寫資料資料夾（以系統管理員開 PowerShell）：

   ```powershell
   icacls "C:\FusionBI\data" /grant "IIS AppPool\FusionBI:(OI)(CI)M"
   ```

## 四、機密設定（API 金鑰）

二選一：

- **`.env` 檔（最簡單）**：在站台資料夾 `C:\inetpub\FusionBI\.env` 放金鑰，格式和開發時一樣：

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
   - 把範例資料複製到 `C:\FusionBI\data`（資料夾是空的才會複製）
   - 建立預設管理員 `admin` / `FusionBI@admin`，**第一次登入必須修改密碼**
3. 用管理員登入 →「設定 → 資料來源」設定正式的 MCP 連線、「設定 → AI 模型」、「設定 → 使用者」新增員工帳號。

## 六、更新版本

在 Windows 伺服器上直接部署（會先放 `app_offline.htm` 讓 IIS 釋放檔案，再覆蓋，保留 `.env` 與 logs）：

```powershell
powershell -ExecutionPolicy Bypass -File .\publish-iis.ps1 -Deploy "C:\inetpub\FusionBI"
```

或手動：在站台資料夾放一個 `app_offline.htm` → 解壓新版 zip 覆蓋（不要刪 `.env`）→ 刪掉 `app_offline.htm`。
資料在 `C:\FusionBI\data`，不受影響。

## 七、疑難排解

| 狀況 | 原因與處理 |
|---|---|
| HTTP 500.19 | 沒裝 Hosting Bundle，或裝完沒有 `iisreset` |
| HTTP 500.30 / 500.31 | 程式啟動失敗：把 `web.config` 的 `stdoutLogEnabled` 改成 `true`，看 `logs\stdout_*.log`；常見是資料資料夾沒有寫入權限 |
| 存檔、刪除報表回 405 | WebDAV 攔截 PUT / DELETE；部署包的 `web.config` 已移除 WebDAV，若被改過請加回 `<remove name="WebDAVModule" />` |
| stdio MCP 連不上（找不到 npx） | 伺服器沒裝 Node.js，或裝完沒有重啟 IIS（PATH 沒更新），或應用程式集區沒有「載入使用者設定檔」 |
| 登入後馬上被登出 | 多台伺服器負載平衡時，各台的 `C:\FusionBI\data\keys` 必須共用（放在共用資料夾） |
| 掛在虛擬目錄時畫面空白 | 確認是用「新增應用程式」（不是「新增虛擬目錄」），而且應用程式集區是 `FusionBI` |

## 其他部署方式

- **Docker**：`docker compose up -d --build`（見 README）
- **反向代理（Nginx 等）掛在子路徑**：設定 `PathBase=/FusionBI`（環境變數或 appsettings），IIS 虛擬目錄不需要設定這項。
