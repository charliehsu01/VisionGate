# 開發模式（Windows）：同時啟動 API（:5090）與前端（:5173），Ctrl+C 一起結束。
# 用法：.\dev.ps1 或雙擊 dev.bat
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

# 使用者層級安裝的 .NET（dotnet-install.ps1）
$userDotnet = Join-Path $env:USERPROFILE ".dotnet"
if (Test-Path (Join-Path $userDotnet "dotnet.exe")) {
  $env:DOTNET_ROOT = $userDotnet
  $env:PATH = "$userDotnet;$env:PATH"
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
  throw "找不到 dotnet，請安裝 .NET 10 SDK：https://dotnet.microsoft.com/download/dotnet/10.0"
}
$sdks = @(dotnet --list-sdks | Where-Object { [int]($_.Split('.')[0]) -ge 10 })
if ($sdks.Count -eq 0) {
  throw "需要 .NET 10 以上的 SDK。下載：https://dotnet.microsoft.com/download/dotnet/10.0（或 winget install Microsoft.DotNet.SDK.10）"
}
if (-not (Get-Command npm -ErrorAction SilentlyContinue)) {
  throw "請先安裝 Node.js 20.19 以上：https://nodejs.org/（或 winget install OpenJS.NodeJS.LTS）"
}

$busy = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object { $_.LocalPort -in @(5090, 5173) })
if ($busy.Count -gt 0) {
  throw "port 5090 或 5173 已被佔用（可能是上次沒關掉的 VisionGate）。請改用 .\restart.ps1 或 .\stop.ps1"
}

function Test-NeedInstall($dir) { $installed = Join-Path $dir "node_modules/.package-lock.json"; $lock = Join-Path $dir "package-lock.json"; return (-not (Test-Path $installed)) -or ((Get-Item $lock).LastWriteTime -gt (Get-Item $installed).LastWriteTime) }
# 第一次或套件有變動時安裝
if (Test-NeedInstall "web") { Push-Location web; npm install; Pop-Location }

$api = Start-Process dotnet -ArgumentList "run --project src/VisionGate.Api --launch-profile http" -PassThru -NoNewWindow
try {
  # 等後端啟動完成再開前端，避免前端先打 API 出現 ECONNREFUSED
  Write-Host "▶ 編譯並啟動後端（第一次需要還原套件，約 1 分鐘）…"
  $ready = $false
  for ($i = 0; $i -lt 180 -and -not $ready; $i++) {
    if ($api.HasExited) { throw "後端啟動失敗，請查看上方訊息。" }
    try {
      Invoke-WebRequest -Uri "http://localhost:5090/healthz" -UseBasicParsing -TimeoutSec 2 | Out-Null
      $ready = $true
    } catch { Start-Sleep -Seconds 1 }
  }
  Write-Host "`n  VisionGate → http://localhost:5173"
  Write-Host "  預設帳號 admin / VisionGate@admin（第一次登入需修改密碼）`n"
  Push-Location web
  npm run dev
}
finally {
  Pop-Location
  if (-not $api.HasExited) { Stop-Process -Id $api.Id -ErrorAction SilentlyContinue }
  & (Join-Path $PSScriptRoot "stop.ps1") -Quiet
}
