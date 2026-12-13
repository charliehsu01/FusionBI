$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$userDotnet = Join-Path $env:USERPROFILE ".dotnet"
if (Test-Path (Join-Path $userDotnet "dotnet.exe")) {
  $env:DOTNET_ROOT = $userDotnet
  $env:PATH = "$userDotnet;$env:PATH"
}

$apiBin = Join-Path $PSScriptRoot "src\FusionBI.Api\bin\"
$viteScript = Join-Path $PSScriptRoot "web\node_modules\vite\bin\vite.js"
$listeners = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
  Where-Object { $_.LocalPort -in @(5080, 5173) })
$processes = @{}

foreach ($listener in $listeners) {
  $id = [int]$listener.OwningProcess
  $process = Get-CimInstance Win32_Process -Filter "ProcessId = $id" -ErrorAction Stop
  if (-not $process) { continue }

  $isApi = $listener.LocalPort -eq 5080 -and
    $process.Name -eq "FusionBI.Api.exe" -and
    $process.ExecutablePath -and
    $process.ExecutablePath.StartsWith($apiBin, [StringComparison]::OrdinalIgnoreCase)
  $isVite = $false
  if ($listener.LocalPort -eq 5173 -and $process.Name -eq "node.exe" -and $process.CommandLine) {
    foreach ($match in [regex]::Matches($process.CommandLine, '"([^"]+)"|(\S+)')) {
      $argument = $match.Value.Trim('"').Replace('/', '\')
      if ([IO.Path]::IsPathRooted($argument) -and
          $argument.EndsWith("\vite\bin\vite.js", [StringComparison]::OrdinalIgnoreCase) -and
          [IO.Path]::GetFullPath($argument).Equals($viteScript, [StringComparison]::OrdinalIgnoreCase)) {
        $isVite = $true
        break
      }
    }
  }

  if (-not ($isApi -or $isVite)) {
    throw "Port $($listener.LocalPort) is used by another process (PID $id, $($process.Name)). Stop it manually before restarting."
  }
  $processes[$id] = $true
}

foreach ($id in $processes.Keys) {
  Write-Host "Stopping previous FusionBI process (PID $id)..."
  Stop-Process -Id $id -ErrorAction Stop
}

if ($processes.Count -gt 0) {
  for ($i = 0; $i -lt 50; $i++) {
    $remaining = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
      Where-Object { $_.LocalPort -in @(5080, 5173) })
    if ($remaining.Count -eq 0) { break }
    Start-Sleep -Milliseconds 200
  }
  if ($remaining.Count -gt 0) {
    throw "Ports 5080 or 5173 are still in use. Check them before restarting."
  }
}

& (Join-Path $PSScriptRoot "dev.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
