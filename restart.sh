#!/usr/bin/env bash
# 重新啟動 VisionGate（macOS / Linux）：先停止舊的程序，再啟動前後端。
# 用法：bash restart.sh
cd "$(dirname "$0")"
bash stop.sh
echo ""
exec bash dev.sh
