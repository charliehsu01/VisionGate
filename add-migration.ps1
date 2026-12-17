# 同時為 SQLite 與 SQL Server 產生資料庫 migration（修改實體後執行）。
# 用法：.\add-migration.ps1 InitialCreate
param([Parameter(Mandatory = $true)][string]$Name)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

dotnet tool update --global dotnet-ef | Out-Null
if ($LASTEXITCODE -ne 0) { dotnet tool install --global dotnet-ef }

foreach ($p in @("Sqlite", "SqlServer")) {
  Write-Host "== $p =="
  dotnet ef migrations add $Name `
    --project "src/VisionGate.Migrations.$p" `
    --startup-project "src/VisionGate.Migrations.$p" `
    --output-dir Migrations
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Write-Host "✓ 完成，請 commit src\VisionGate.Migrations.*\Migrations"
