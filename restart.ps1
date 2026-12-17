# 重新啟動 VisionGate（Windows）：先停止舊的程序，再啟動前後端。
# 用法：.\restart.ps1 或雙擊 restart.bat
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
& (Join-Path $PSScriptRoot "stop.ps1")
Write-Host ""
& (Join-Path $PSScriptRoot "dev.ps1")
