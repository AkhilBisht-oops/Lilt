@echo off
setlocal EnableExtensions
cd /d "%~dp0" || exit /b 1
set "LOCAL=%~dp0.local"
set "DOTNET_ROOT=%LOCAL%\sdk"
set "DOTNET_ROOT_X64=%DOTNET_ROOT%"
set "DOTNET_CLI_HOME=%LOCAL%\home"
set "NUGET_PACKAGES=%LOCAL%\packages"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1"
set "DOTNET_NOLOGO=1"
set "MSBUILDDISABLENODEREUSE=1"
set "LILT_DATA_DIR=%LOCAL%\profile"
set "TEMP=%LOCAL%\temp"
set "TMP=%TEMP%"
set "PATH=%DOTNET_ROOT%;%PATH%"
set "SDK=%DOTNET_ROOT%\dotnet.exe"
set "APP=backend\src\App\bin\Release\net10.0-windows\Lilt.Desktop.exe"
set "TEST=backend\tests\Backend.Tests\bin\Release\net10.0-windows\Backend.Tests.dll"
set "MODEL=%LOCAL%\ggml-tiny.bin"
set "TARGET=backend\src\App\App.csproj"
if /i "%~1"=="test" set "TARGET=backend\Backend.slnx"
if /i "%~1"=="build" set "TARGET=backend\Backend.slnx"
if not "%~1"=="" if /i not "%~1"=="test" if /i not "%~1"=="build" if /i not "%~1"=="smoke" goto usage
if not exist "%SDK%" goto missing
if not exist "%TEMP%" mkdir "%TEMP%"
if not exist "%DOTNET_CLI_HOME%" mkdir "%DOTNET_CLI_HOME%"
setlocal
set "APPDATA=%DOTNET_CLI_HOME%"
echo Restoring from the local package folder...
"%SDK%" restore "%TARGET%" --configfile "%~dp0NuGet.Config" -p:NuGetAudit=false -m:1 -nr:false -v:q
if not "%errorlevel%"=="0" exit /b 1
"%SDK%" build "%TARGET%" --no-restore -c Release -m:1 -nr:false -v:q
if not "%errorlevel%"=="0" exit /b 1
endlocal
if /i "%~1"=="build" exit /b 0
if /i "%~1"=="test" goto test
if /i "%~1"=="smoke" goto smoke
echo Opening Lilt. If it is already running, use its tray icon.
start "" "%APP%"
exit /b %errorlevel%
:test
echo Checking offline speech with public sample audio. The microphone stays off.
"%SDK%" "%TEST%" "%LOCAL%\jfk.wav" "%MODEL%"
if not "%errorlevel%"=="0" exit /b 1
:smoke
start "" /wait "%APP%" --smoke-test
if not "%errorlevel%"=="0" exit /b 1
echo Lilt startup check passed.
exit /b 0
:missing
echo Local .NET 10 SDK missing. Check the .local\sdk folder.
exit /b 1
:usage
echo Use run.cmd to open Lilt, run.cmd test for offline checks, or run.cmd build to compile.
exit /b 2
