# 打包部署檔（Windows）：前端建置 → 後端發佈 → 壓縮成 zip。
# 用法：
#   .\publish.ps1                       與平台無關（需安裝 .NET 10 Runtime）→ publish\VisionGate
#   .\publish.ps1 -Runtime win-x64      自含版本（免安裝 Runtime，可用 install-windows-service.ps1 註冊服務）
#   .\publish.ps1 -Runtime linux-x64    Linux
param([string]$Runtime = "")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$out = if ($Runtime) { "publish\VisionGate-$Runtime" } else { "publish\VisionGate" }

Write-Host "▶ 建置前端"
Push-Location web
function Test-NeedInstall($dir) { $installed = Join-Path $dir "node_modules/.package-lock.json"; $lock = Join-Path $dir "package-lock.json"; return (-not (Test-Path $installed)) -or ((Get-Item $lock).LastWriteTime -gt (Get-Item $installed).LastWriteTime) }
if (Test-NeedInstall ".") { npm ci; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE } }
npm run build; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Pop-Location

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
Write-Host "▶ 發佈後端"
if ($Runtime) {
  dotnet publish src\VisionGate.Api -c Release -r $Runtime --self-contained true -o $out
} else {
  dotnet publish src\VisionGate.Api -c Release -o $out
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Remove-Item "$out\.env", "$out\appsettings.Development.json" -ErrorAction SilentlyContinue
Copy-Item deploy\visiongate.service, deploy\install-windows-service.ps1 $out -ErrorAction SilentlyContinue
if (Test-Path "$out.zip") { Remove-Item "$out.zip" -Force }
Compress-Archive -Path "$out\*" -DestinationPath "$out.zip"
Write-Host "✓ 完成：$out（以及 $out.zip）"
