@echo off
chcp 65001 >nul
title ClassManageServies 发布
echo ============================================================
echo   ClassManageServies 一键发布
echo   WPF 原生界面 + 独立部署 + ReadyToRun + 文件夹形式
echo ============================================================
echo.

cd /d "%~dp0src\ClassManageServies"

if exist "%~dp0publish" rmdir /S /Q "%~dp0publish"

echo [1/3] 正在发布（Release / win-x64 / self-contained / ReadyToRun / 非单文件）...
dotnet publish -c Release -r win-x64 ^
  --self-contained true ^
  -p:PublishReadyToRun=true ^
  -p:PublishSingleFile=false ^
  -p:PublishTrimmed=false ^
  -o "%~dp0publish"

if errorlevel 1 (
  echo.
  echo [失败] 发布出错，请确认已安装 .NET 10 SDK。
  pause
  exit /b 1
)

echo.
echo [2/3] 复制配置与 ffmpeg...
copy /Y "%~dp0src\ClassManageServies\config.json" "%~dp0publish\config.json" >nul
if not exist "%~dp0publish\tools" mkdir "%~dp0publish\tools"
copy /Y "%~dp0tools\ffmpeg.exe" "%~dp0publish\tools\ffmpeg.exe" >nul
del /Q "%~dp0publish\*.pdb" >nul 2>&1

echo.
echo [3/3] 生成压缩包...
if exist "%~dp0ClassManageServies_win_x64_full.zip" del /Q "%~dp0ClassManageServies_win_x64_full.zip"
powershell -Command "Compress-Archive -Path '%~dp0publish' -DestinationPath '%~dp0ClassManageServies_win_x64_full.zip' -CompressionLevel Optimal"

echo.
echo ============================================================
echo   发布完成！
echo   文件夹：%~dp0publish
echo   压缩包：%~dp0ClassManageServies_win_x64_full.zip
echo.
echo   用法：解压后以管理员权限运行 ClassManageServies.exe
echo         （ffmpeg 已在 tools 目录，录制功能开箱即用）
echo ============================================================
pause
