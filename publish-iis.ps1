# 產生 IIS 部署包（在 Windows 上執行）：前端建置 → 後端發佈 → 壓縮成 zip
# 用法：powershell -ExecutionPolicy Bypass -File .\publish-iis.ps1
# 加上 -Deploy "D:\FusionBI" 會直接部署到站台資料夾（先停站台、複製、再啟動）
param(
  [string]$Deploy = "",
  [string]$SiteName = "FusionBI"
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$out = "publish\FusionBI"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path "publish\FusionBI-iis.zip") { Remove-Item "publish\FusionBI-iis.zip" -Force }
New-Item -ItemType Directory -Force -Path "publish" | Out-Null

Write-Host "▶ 建置前端"
Push-Location web
if (-not (Test-Path node_modules)) { npm ci }
npm run build
Pop-Location

Write-Host "▶ 發佈後端"
dotnet publish src\FusionBI.Api\FusionBI.Api.csproj -c Release -r win-x64 --self-contained false -o $out
Remove-Item "$out\.env", "$out\appsettings.Development.json" -ErrorAction SilentlyContinue

Compress-Archive -Path "$out\*" -DestinationPath "publish\FusionBI-iis.zip"
Write-Host "✓ 部署包：publish\FusionBI-iis.zip"

if ($Deploy) {
  Import-Module WebAdministration
  Write-Host "▶ 部署到 $Deploy（站台 $SiteName）"
  # app_offline.htm 讓 IIS 先釋放檔案，部署期間使用者會看到維護中頁面
  Set-Content -Path (Join-Path $Deploy "app_offline.htm") -Value "<h2>FusionBI 更新中，請稍候…</h2>" -Encoding UTF8
  Start-Sleep -Seconds 3
  # 保留站台上的 .env、logs 與 App_Data（報表、設定、帳號）；其他檔案以新版覆蓋，不刪除任何檔案
  robocopy $out $Deploy /E /XF .env app_offline.htm /XD logs App_Data /NFL /NDL /NJH /NJS | Out-Null
  if ($LASTEXITCODE -ge 8) { throw "robocopy 複製失敗（代碼 $LASTEXITCODE）" }
  Remove-Item (Join-Path $Deploy "app_offline.htm") -Force
  Write-Host "✓ 已部署，開啟站台確認：http://localhost/"
}
