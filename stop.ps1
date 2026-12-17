# 停止 VisionGate（Windows）：只關掉本專案的後端（5090）與前端（5173），其他程序佔用時會提示。
# 用法：.\stop.ps1 或雙擊 stop.bat
param([switch]$Quiet)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$apiBin = Join-Path $PSScriptRoot "src\VisionGate.Api\bin\"
$viteScript = Join-Path $PSScriptRoot "web\node_modules\vite\bin\vite.js"
$listeners = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in @(5090, 5173) })
$processes = @{}

foreach ($listener in $listeners) {
  $id = [int]$listener.OwningProcess
  $process = Get-CimInstance Win32_Process -Filter "ProcessId = $id" -ErrorAction SilentlyContinue
  if (-not $process) { continue }

  $isApi = $listener.LocalPort -eq 5090 -and $process.ExecutablePath -and
    ($process.ExecutablePath.StartsWith($apiBin, [StringComparison]::OrdinalIgnoreCase) -or
     ($process.Name -eq "dotnet.exe" -and $process.CommandLine -like "*VisionGate.Api*"))
  $isVite = $listener.LocalPort -eq 5173 -and $process.Name -eq "node.exe" -and $process.CommandLine -and
    $process.CommandLine.Replace('/', '\').IndexOf($viteScript, [StringComparison]::OrdinalIgnoreCase) -ge 0

  if (-not ($isApi -or $isVite)) {
    throw "port $($listener.LocalPort) 被其他程式佔用（PID $id，$($process.Name)），請手動關閉。"
  }
  $processes[$id] = $true
}

foreach ($id in $processes.Keys) {
  Write-Host "■ 停止 VisionGate 程序（PID $id）"
  Stop-Process -Id $id -Force -ErrorAction SilentlyContinue
}

if ($processes.Count -gt 0) {
  for ($i = 0; $i -lt 50; $i++) {
    $remaining = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in @(5090, 5173) })
    if ($remaining.Count -eq 0) { break }
    Start-Sleep -Milliseconds 200
  }
  if ($remaining.Count -gt 0) { throw "port 5090 或 5173 仍被佔用，請手動檢查。" }
  Write-Host "✓ 已停止"
}
elseif (-not $Quiet) {
  Write-Host "（沒有正在執行的 VisionGate）"
}
