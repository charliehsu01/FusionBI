@echo off
rem ============================================================
rem  產生 IIS 部署包（Windows 批次檔版本，不需要 PowerShell）
rem    前端建置 → 後端發佈 → 壓縮成 publish\FusionBI-iis.zip
rem
rem  用法：
rem    publish-iis.bat                 只產生部署包（也可以直接雙擊）
rem    publish-iis.bat D:\FusionBI     產生後直接部署到站台資料夾
rem
rem  部署時：先放 app_offline.htm 讓 IIS 釋放檔案 → 覆蓋新版 → 移除 app_offline.htm
rem  站台上的 .env、logs、App_Data（報表、設定、帳號、上傳的資料）都會保留。
rem ============================================================
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

set "DEPLOY=%~1"
set "OUT=publish\FusionBI"
set "ZIP=%CD%\publish\FusionBI-iis.zip"

where dotnet >nul 2>nul || (echo [錯誤] 找不到 dotnet，請先安裝 .NET SDK：https://dotnet.microsoft.com/download & goto :fail)
where npm >nul 2>nul || (echo [錯誤] 找不到 npm，請先安裝 Node.js：https://nodejs.org/ & goto :fail)

if exist "%OUT%" rmdir /s /q "%OUT%"
if exist "%ZIP%" del /f /q "%ZIP%"
if not exist publish mkdir publish

echo.
echo ^> 建置前端
pushd web
if not exist node_modules (
  call npm ci
  if errorlevel 1 (popd & goto :fail)
)
call npm run build
if errorlevel 1 (popd & goto :fail)
popd

echo.
echo ^> 發佈後端
dotnet publish src\FusionBI.Api\FusionBI.Api.csproj -c Release -r win-x64 --self-contained false -o "%OUT%"
if errorlevel 1 goto :fail
rem 部署包不放金鑰與開發設定
del /f /q "%OUT%\.env" "%OUT%\appsettings.Development.json" 2>nul

echo.
echo ^> 壓縮部署包
rem Windows 10 1803 以後內建 tar 可以產生 zip；沒有的話改用 PowerShell
where tar >nul 2>nul
if errorlevel 1 (
  powershell -NoProfile -Command "Compress-Archive -Path '%OUT%\*' -DestinationPath '%ZIP%'"
) else (
  tar -a -c -f "%ZIP%" -C "%OUT%" .
)
if errorlevel 1 goto :fail
echo [完成] 部署包：publish\FusionBI-iis.zip

if "%DEPLOY%"=="" goto :done

echo.
echo ^> 部署到 %DEPLOY%
if not exist "%DEPLOY%" mkdir "%DEPLOY%"
rem app_offline.htm：IIS 看到它就先停止網站、釋放檔案，使用者會看到「更新中」
> "%DEPLOY%\app_offline.htm" echo ^<!doctype html^>^<meta charset="utf-8"^>^<h2^>FusionBI 更新中，請稍候…^</h2^>
timeout /t 3 /nobreak >nul
robocopy "%OUT%" "%DEPLOY%" /E /XF .env app_offline.htm /XD logs App_Data /NFL /NDL /NJH /NJS /NP
rem robocopy 的結束代碼 0–7 都是成功，8 以上才是失敗
if errorlevel 8 (
  echo [錯誤] 複製到 %DEPLOY% 失敗。請確認有寫入權限（必要時用「以系統管理員身分執行」）。
  del /f /q "%DEPLOY%\app_offline.htm" 2>nul
  goto :fail
)
del /f /q "%DEPLOY%\app_offline.htm"
echo [完成] 已部署到 %DEPLOY%，開啟站台確認：http://localhost/

:done
echo.
call :pause_if_double_clicked
exit /b 0

:fail
echo.
echo [失敗] 請看上面的訊息。
call :pause_if_double_clicked
exit /b 1

rem 直接雙擊執行時，結束前停一下，視窗才不會一閃就關掉（自動化執行時可設 FUSIONBI_NO_PAUSE=1 略過）
:pause_if_double_clicked
if "%FUSIONBI_NO_PAUSE%"=="1" exit /b 0
echo %cmdcmdline% | find /i "/c" >nul && pause
exit /b 0
