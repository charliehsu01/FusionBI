#!/usr/bin/env bash
# 開發模式：同時啟動 API（:5080）與前端（:5173），Ctrl+C 一起結束。
set -euo pipefail
cd "$(dirname "$0")"

command -v dotnet >/dev/null || { echo "請先安裝 .NET 10 SDK：https://dotnet.microsoft.com/download"; exit 1; }
command -v npm >/dev/null || { echo "請先安裝 Node.js 20+"; exit 1; }
[ -d web/node_modules ] || (cd web && npm install)

(cd src/FusionBI.Api && dotnet run) &
API=$!
(cd web && npm run dev) &
WEB=$!
trap 'kill $API $WEB 2>/dev/null || true' INT TERM EXIT

echo ""
echo "  FusionBI → http://localhost:5173"
echo ""
wait
