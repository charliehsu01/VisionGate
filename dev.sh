#!/usr/bin/env bash
# 開發模式（macOS / Linux）：同時啟動 API（:5090）與前端（:5173），Ctrl+C 一起結束。
# 用法：bash dev.sh
set -euo pipefail
cd "$(dirname "$0")"

command -v dotnet >/dev/null || { echo "❌ 找不到 dotnet，請安裝 .NET 10 SDK：https://dotnet.microsoft.com/download/dotnet/10.0"; exit 1; }
if ! dotnet --list-sdks | awk -F. '{ if ($1 >= 10) found=1 } END { exit !found }'; then
  echo "❌ 需要 .NET 10 以上的 SDK，目前只有："
  dotnet --list-sdks | sed 's/^/     /'
  echo ""
  echo "   安裝方式（擇一）："
  echo "     • 下載安裝檔：https://dotnet.microsoft.com/download/dotnet/10.0"
  echo "     • Homebrew：brew install --cask dotnet-sdk"
  exit 1
fi
command -v npm >/dev/null || { echo "❌ 請先安裝 Node.js 20.19 以上：https://nodejs.org/"; exit 1; }
# 第一次或套件有變動（package-lock.json 比已安裝的新）時安裝
{ [ -f web/node_modules/.package-lock.json ] && ! [ web/package-lock.json -nt web/node_modules/.package-lock.json ]; } || (cd web && npm install)

# 上一次沒關乾淨的程序還佔著 port 時，先提醒
for port in 5090 5173; do
  if command -v lsof >/dev/null && lsof -ti tcp:$port >/dev/null 2>&1; then
    echo "⚠️  port $port 已被佔用（可能是上次沒關掉的 VisionGate）。"
    echo "   請改用：bash restart.sh（會先停止舊的再啟動），或 bash stop.sh"
    exit 1
  fi
done

dotnet run --project src/VisionGate.Api --launch-profile http &
API=$!
WEB=""
trap 'kill $API $WEB 2>/dev/null || true' INT TERM EXIT

# 等後端啟動完成再開前端，避免前端先打 API 出現 ECONNREFUSED
echo "▶ 編譯並啟動後端（第一次需要還原套件，約 1 分鐘）…"
for i in $(seq 1 180); do
  if curl -sf http://localhost:5090/healthz >/dev/null 2>&1; then break; fi
  if ! kill -0 $API 2>/dev/null; then echo "❌ 後端啟動失敗，請查看上方訊息"; exit 1; fi
  sleep 1
done

(cd web && npm run dev) &
WEB=$!

echo ""
echo "  VisionGate → http://localhost:5173"
echo "  預設帳號 admin / VisionGate@admin（第一次登入需修改密碼）"
echo ""
wait
