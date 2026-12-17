# 打包部署檔（前端 + 後端）。用法：
#   scripts\publish.ps1                     # 與平台無關（需安裝 .NET 10 Runtime / IIS Hosting Bundle）
#   scripts\publish.ps1 -Runtime win-x64    # 自含 .NET 執行環境
#   scripts\publish.ps1 -Runtime linux-x64
param([string]$Runtime = "")
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")
$out = if ($Runtime) { "publish/VisionGate-$Runtime" } else { "publish/VisionGate" }

Push-Location web
npm ci; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm run build; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Pop-Location

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if ($Runtime) {
    dotnet publish src/VisionGate.Api -c Release -r $Runtime --self-contained true -o $out
} else {
    dotnet publish src/VisionGate.Api -c Release -o $out
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item deploy/visiongate.service $out -ErrorAction SilentlyContinue
Copy-Item deploy/install-windows-service.ps1 $out -ErrorAction SilentlyContinue
Compress-Archive -Path "$out/*" -DestinationPath "$out.zip" -Force
Write-Host "完成：$out（以及 $out.zip）"
