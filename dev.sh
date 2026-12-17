#!/usr/bin/env bash
# 開發模式：後端 http://localhost:5090 + 前端 http://localhost:5173（macOS / Linux）
set -euo pipefail
cd "$(dirname "$0")"

if [ ! -d web/node_modules ]; then
  (cd web && npm install)
fi

dotnet run --project src/VisionGate.Api --launch-profile http &
API_PID=$!
trap 'kill $API_PID 2>/dev/null || true' EXIT INT TERM

cd web && npm run dev
