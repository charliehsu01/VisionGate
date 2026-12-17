# 以系統管理員身分在部署資料夾執行：註冊為 Windows 服務（不使用 IIS 時）
param(
    [string]$Name = "VisionGate",
    [string]$Urls = "http://0.0.0.0:5090"
)
$ErrorActionPreference = "Stop"
$dir = $PSScriptRoot
$exe = Join-Path $dir "VisionGate.Api.exe"
if (-not (Test-Path $exe)) {
    throw "找不到 VisionGate.Api.exe。請用 scripts\publish.ps1 -Runtime win-x64 產生自含版本。"
}
New-Item -ItemType Directory -Force -Path (Join-Path $dir "data") | Out-Null
sc.exe create $Name binPath= "`"$exe`" --urls $Urls" start= auto DisplayName= "VisionGate VLM 辨識平台"
sc.exe description $Name "VisionGate：VLM 辨識平台（Azure OpenAI / Foundry / Claude）"
sc.exe failure $Name reset= 86400 actions= restart/5000/restart/5000/restart/5000
Start-Service $Name
Write-Host "已安裝並啟動服務 $Name（$Urls）"
