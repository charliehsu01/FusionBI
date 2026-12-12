#!/usr/bin/env bash
# 產生 IIS 部署包（在 Mac / Linux 上執行）：前端建置 → 後端發佈（win-x64）→ 壓縮成 zip
# 用法：bash publish-iis.sh
# 產出：publish/FusionBI-iis.zip（解壓到 IIS 站台資料夾即可）
set -euo pipefail
cd "$(dirname "$0")"

OUT=publish/FusionBI
rm -rf "$OUT" publish/FusionBI-iis.zip
mkdir -p publish

echo "▶ 建置前端（web → src/FusionBI.Api/wwwroot）"
( cd web && { [ -d node_modules ] || npm ci; } && npm run build )

echo "▶ 發佈後端（Release, win-x64, framework-dependent）"
dotnet publish src/FusionBI.Api/FusionBI.Api.csproj -c Release -r win-x64 --self-contained false -o "$OUT"

# 機密不要放進部署包
rm -f "$OUT/.env" "$OUT/appsettings.Development.json"

echo "▶ 壓縮"
( cd "$OUT" && zip -qr ../FusionBI-iis.zip . )
echo "✓ 完成：publish/FusionBI-iis.zip"
echo "  部署步驟見 docs/iis-deploy.md"
