#!/usr/bin/env bash
# 打包部署檔（前端 + 後端）。用法：
#   scripts/publish.sh                 # 與平台無關（需安裝 .NET 10 Runtime），可放 IIS / Linux / macOS
#   scripts/publish.sh linux-x64       # 自含 .NET 執行環境（免安裝 Runtime）
#   scripts/publish.sh win-x64
set -euo pipefail
cd "$(dirname "$0")/.."
RID="${1:-}"
OUT="publish/VisionGate${RID:+-$RID}"

(cd web && npm ci && npm run build)

rm -rf "$OUT"
if [ -n "$RID" ]; then
  dotnet publish src/VisionGate.Api -c Release -r "$RID" --self-contained true -o "$OUT"
else
  dotnet publish src/VisionGate.Api -c Release -o "$OUT"
fi
cp deploy/visiongate.service "$OUT/" 2>/dev/null || true
cp deploy/install-windows-service.ps1 "$OUT/" 2>/dev/null || true
echo "完成：$OUT"
