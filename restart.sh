#!/usr/bin/env bash
# 重新啟動 FusionBI：先停止舊的程序，再啟動前後端。
cd "$(dirname "$0")"
bash stop.sh
echo ""
exec bash dev.sh
