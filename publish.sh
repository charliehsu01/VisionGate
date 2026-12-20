#!/usr/bin/env bash
# 打包部署檔（macOS / Linux）：前端建置 → 後端發佈。
# 用法：
#   bash publish.sh                 與平台無關（需安裝 .NET 10 Runtime）→ publish/VisionGate
#   bash publish.sh linux-x64       自含版本（免安裝 Runtime）→ publish/VisionGate-linux-x64
#   bash publish.sh osx-arm64       Apple Silicon Mac
#   bash publish.sh win-x64         Windows（可在 Mac 上打包）
set -euo pipefail
cd "$(dirname "$0")"
RID="${1:-}"
OUT="publish/VisionGate${RID:+-$RID}"

echo "▶ 建置前端（web → src/VisionGate.Api/wwwroot）"
( cd web && { { [ -f node_modules/.package-lock.json ] && ! [ package-lock.json -nt node_modules/.package-lock.json ]; } || npm ci; } && npm run build )

rm -rf "$OUT"
if [ -n "$RID" ]; then
  echo "▶ 發佈後端（Release, $RID, 自含）"
  dotnet publish src/VisionGate.Api -c Release -r "$RID" --self-contained true -o "$OUT"
else
  echo "▶ 發佈後端（Release, 與平台無關）"
  dotnet publish src/VisionGate.Api -c Release -o "$OUT"
fi

# 機密與開發設定不要放進部署包
rm -f "$OUT/.env" "$OUT/appsettings.Development.json"
cp deploy/visiongate.service deploy/install-windows-service.ps1 "$OUT/" 2>/dev/null || true
echo "✓ 完成：$OUT"
