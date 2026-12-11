# ---------- 前端 ----------
FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package*.json ./
RUN npm ci
COPY web/ ./
# vite 輸出到 ../src/FusionBI.Api/wwwroot
RUN mkdir -p ../src/FusionBI.Api && npm run build

# ---------- 後端 ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json FusionBI.sln ./
COPY src/ src/
COPY tests/ tests/
RUN dotnet restore src/FusionBI.Api/FusionBI.Api.csproj
RUN dotnet publish src/FusionBI.Api/FusionBI.Api.csproj -c Release -o /app --no-restore
COPY --from=web /src/src/FusionBI.Api/wwwroot /app/wwwroot

# ---------- 執行 ----------
# 使用 Debian 版 ASP.NET 映像（DuckDB 原生函式庫需要 glibc）；安裝 Node.js 以便用 stdio 啟動 Tableau MCP（npx）
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
RUN apt-get update \
 && apt-get install -y --no-install-recommends nodejs npm ca-certificates \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app ./
COPY data/samples /app/data/samples
COPY data/model.json /app/data/model.json
COPY data/reports /app/data/reports
ENV ASPNETCORE_URLS=http://+:8080 \
    Storage__DataDirectory=/app/data
EXPOSE 8080
VOLUME ["/app/data"]
HEALTHCHECK --interval=30s --timeout=5s CMD wget -qO- http://localhost:8080/healthz || exit 1
ENTRYPOINT ["dotnet", "FusionBI.Api.dll"]
