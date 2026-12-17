#!/usr/bin/env bash
# 同時為 SQLite 與 SQL Server 產生資料庫 migration（修改實體後執行）。
# 用法：bash add-migration.sh InitialCreate
set -euo pipefail
cd "$(dirname "$0")"
NAME="${1:?請提供 migration 名稱，例如：bash add-migration.sh InitialCreate}"

dotnet tool update --global dotnet-ef >/dev/null 2>&1 || dotnet tool install --global dotnet-ef
export PATH="$PATH:$HOME/.dotnet/tools"

for P in Sqlite SqlServer; do
  echo "== $P =="
  dotnet ef migrations add "$NAME" \
    --project "src/VisionGate.Migrations.$P" \
    --startup-project "src/VisionGate.Migrations.$P" \
    --output-dir Migrations
done
echo "✓ 完成，請 commit src/VisionGate.Migrations.*/Migrations"
