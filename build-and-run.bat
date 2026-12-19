@echo off
cd /d "%~dp0"
rem Close the running copy first, or the build cannot replace GpuLens.exe
taskkill /im GpuLens.exe /f >nul 2>&1
timeout /t 2 /nobreak >nul
echo [%date% %time%] Building GPU Lens... > build-log.txt
dotnet build -c Debug -nologo >> build-log.txt 2>&1
echo EXITCODE=%ERRORLEVEL% >> build-log.txt
if errorlevel 1 exit /b 1
start "" "bin\Debug\net8.0-windows10.0.17763.0\GpuLens.exe"
