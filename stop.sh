#!/usr/bin/env bash
# 停止 FusionBI：關掉佔用後端（5080）與前端（5173）port 的程序。
cd "$(dirname "$0")"

stopped=0
for port in 5080 5173; do
  pids=$(lsof -ti tcp:$port 2>/dev/null || true)
  if [ -n "$pids" ]; then
    echo "■ 停止 port $port（PID $(echo $pids | tr '\n' ' ')）"
    kill $pids 2>/dev/null || true
    stopped=1
  fi
done

# 等最多 5 秒，還沒結束就強制關閉
if [ $stopped -eq 1 ]; then
  for i in 1 2 3 4 5; do
    sleep 1
    left=$( (lsof -ti tcp:5080; lsof -ti tcp:5173) 2>/dev/null || true)
    [ -z "$left" ] && break
  done
  left=$( (lsof -ti tcp:5080; lsof -ti tcp:5173) 2>/dev/null || true)
  if [ -n "$left" ]; then
    echo "■ 強制結束：$(echo $left | tr '\n' ' ')"
    kill -9 $left 2>/dev/null || true
  fi
  echo "✓ 已停止"
else
  echo "（沒有正在執行的 FusionBI）"
fi
