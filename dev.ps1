# Windows 開發模式：同時啟動 API（:5080）與前端（:5173）
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
if (-not (Test-Path "web/node_modules")) { Push-Location web; npm install; Pop-Location }
$api = Start-Process dotnet -ArgumentList "run" -WorkingDirectory "src/FusionBI.Api" -PassThru -NoNewWindow
try {
  Write-Host "`n  FusionBI → http://localhost:5173`n"
  Push-Location web; npm run dev; Pop-Location
} finally {
  Stop-Process -Id $api.Id -ErrorAction SilentlyContinue
}
