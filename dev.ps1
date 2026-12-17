# 開發模式：後端 http://localhost:5090 + 前端 http://localhost:5173（Windows PowerShell / PowerShell 7）
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Test-Path "web/node_modules")) {
    Push-Location web; npm install; Pop-Location
}

$api = Start-Process dotnet -ArgumentList "run --project src/VisionGate.Api --launch-profile http" -PassThru -NoNewWindow
try {
    Push-Location web
    npm run dev
}
finally {
    Pop-Location
    if (-not $api.HasExited) { Stop-Process -Id $api.Id -Force }
}
