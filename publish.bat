@echo off
rem Builds the release GpuLens.exe that the installer packs (one file, .NET included).
cd /d "%~dp0"
echo [%date% %time%] Publishing GPU Lens... > publish-log.txt
dotnet publish GpuLens.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish -nologo >> publish-log.txt 2>&1
echo EXITCODE=%ERRORLEVEL% >> publish-log.txt
