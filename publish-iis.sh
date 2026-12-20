#!/usr/bin/env bash
# 產生 IIS 部署包（在 Mac / Linux 上執行）：前端建置 → 後端發佈（win-x64）→ 壓縮成 zip
# 用法：bash publish-iis.sh
# 產出：publish/VisionGate-iis.zip（解壓到 IIS 站台資料夾即可；需安裝 ASP.NET Core Hosting Bundle 10）
set -euo pipefail
cd "$(dirname "$0")"

OUT=publish/VisionGate-iis
rm -rf "$OUT" publish/VisionGate-iis.zip
mkdir -p publish

echo "▶ 建置前端（web → src/VisionGate.Api/wwwroot）"
( cd web && { { [ -f node_modules/.package-lock.json ] && ! [ package-lock.json -nt node_modules/.package-lock.json ]; } || npm ci; } && npm run build )

echo "▶ 發佈後端（Release, win-x64, framework-dependent）"
dotnet publish src/VisionGate.Api/VisionGate.Api.csproj -c Release -r win-x64 --self-contained false -o "$OUT"

# 機密不要放進部署包
rm -f "$OUT/.env" "$OUT/appsettings.Development.json"

echo "▶ 壓縮"
( cd "$OUT" && zip -qr ../VisionGate-iis.zip . )
echo "✓ 完成：publish/VisionGate-iis.zip"
echo "  IIS 設定：應用程式集區選「沒有受控碼」；資料存在站台的 App_Data（見 README 的部署章節）"
