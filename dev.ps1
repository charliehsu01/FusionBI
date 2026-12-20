# Windows 開發模式：同時啟動 API（:5080）與前端（:5173）
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
# 第一次，或 package-lock.json 有更新（例如 git pull 之後加了套件）時安裝前端套件
$lock = "web/node_modules/.package-lock.json"
if (-not (Test-Path "web/node_modules") -or -not (Test-Path $lock) -or (Get-Item "web/package-lock.json").LastWriteTime -gt (Get-Item $lock).LastWriteTime) {
  Push-Location web; npm install; Pop-Location
}
$api = Start-Process dotnet -ArgumentList "run" -WorkingDirectory "src/FusionBI.Api" -PassThru -NoNewWindow
try {
  Write-Host "`n  FusionBI → http://localhost:5173`n"
  Push-Location web; npm run dev; Pop-Location
} finally {
  Stop-Process -Id $api.Id -ErrorAction SilentlyContinue
}
