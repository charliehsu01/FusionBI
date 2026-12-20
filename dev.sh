#!/usr/bin/env bash
# 開發模式：同時啟動 API（:5080）與前端（:5173），Ctrl+C 一起結束。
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
command -v npm >/dev/null || { echo "❌ 請先安裝 Node.js 22+"; exit 1; }
# 第一次，或 package.json / package-lock.json 有更新（例如 git pull 之後加了套件）時安裝前端套件
if [ ! -d web/node_modules ] || [ web/package-lock.json -nt web/node_modules/.package-lock.json ] || [ web/package.json -nt web/node_modules/.package-lock.json ]; then
  (cd web && npm install)
fi

# 上一次沒關乾淨的程序還佔著 port 時，先提醒
for port in 5080 5173; do
  if command -v lsof >/dev/null && lsof -ti tcp:$port >/dev/null 2>&1; then
    echo "⚠️  port $port 已被佔用（可能是上次沒關掉的 FusionBI）。"
    echo "   請改用：bash restart.sh（會先停止舊的再啟動）"
    exit 1
  fi
done

(cd src/FusionBI.Api && dotnet run) &
API=$!
(cd web && npm run dev) &
WEB=$!
trap 'kill $API $WEB 2>/dev/null || true' INT TERM EXIT

echo ""
echo "  FusionBI → http://localhost:5173（第一次啟動後端需要還原套件，約 1 分鐘）"
echo ""
wait
