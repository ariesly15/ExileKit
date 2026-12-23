@echo off
setlocal EnableExtensions
rem ============================================================
rem  ExileKit one-click build and launch.
rem  ASCII only + CRLF: cmd.exe misparses UTF-8/LF batch files
rem  (chcp 65001 + non-ASCII byte offsets + multi-line blocks),
rem  which silently skips the build line while still launching exe.
rem ============================================================
cd /d "%~dp0"

rem  Project file matches the output assembly name (no .Wpf suffix).
set "PROJ=ExileKit.csproj"
set "EXE=%~dp0dist\ExileKit.exe"
set "DLL=%~dp0dist\ExileKit.dll"
set "DOTNET=%~dp0.tools\dotnet\dotnet.exe"
rem  Fallback to system SDK when the bundled portable SDK is absent.
if not exist "%DOTNET%" (
  for /f "delims=" %%D in ('where dotnet 2^>nul') do if not exist "%DOTNET%" set "DOTNET=%%D"
)
if not exist "%DOTNET%" if exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
set "LOG=%~dp0.workbuddy\build.log"
set "CFG=%~dp0dist\config.ini"
set "CFGBAK=%~dp0.workbuddy\config.ini.bak"

echo ============================================================
echo  ExileKit - Build and Launch
echo ============================================================
if not exist "%PROJ%" goto :no_proj
if not exist "%DOTNET%" goto :no_sdk

if not exist "%~dp0.workbuddy" mkdir "%~dp0.workbuddy" >nul 2>nul
if not exist "%~dp0.tools\cli-home" mkdir "%~dp0.tools\cli-home" >nul 2>nul
set "DOTNET_CLI_HOME=%~dp0.tools\cli-home"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"

echo [1/3] Closing any running instance...
taskkill /F /IM "ExileKit.exe" >nul 2>nul
rem  Also kill leftover instances from old assembly names (migration).
taskkill /F /IM "RedBeastTool.exe" >nul 2>nul
taskkill /F /IM "RedBeastTool.Wpf.exe" >nul 2>nul
rem  Full rebuild re-copies config.ini from source and overwrites user settings.
rem  Keep a copy and put it back right after MSBuild finishes.
rem  Delete stale backup first: a failed copy must never leave last build's
rem  config.ini.bak around to be blindly restored over the current config.
if exist "%CFGBAK%" del /F /Q "%CFGBAK%" >nul 2>nul
set "CFGBAK_OK=0"
if exist "%CFG%" (
  copy /Y "%CFG%" "%CFGBAK%" >nul 2>nul
  if exist "%CFGBAK%" set "CFGBAK_OK=1"
)
if exist "%CFG%" if not "%CFGBAK_OK%"=="1" echo [WARN] Failed to back up "%CFG%"; user settings may be overwritten.

rem  Clear obj cache: stale markup-compile/assets paths survive AssemblyName or
rem  directory moves and can break BAML resource URIs after a rename.
if exist "%~dp0obj" rmdir /S /Q "%~dp0obj" >nul 2>nul
if exist "%~dp0obj" echo [WARN] obj was not fully cleared; locked files may break the build.
echo [2/3] Building Release (full rebuild, incremental disabled)...
echo        SDK: "%DOTNET%"
"%DOTNET%" build "%PROJ%" -c Release --no-incremental -v:minimal -flp:logfile="%LOG%"
set "BUILD_RC=%ERRORLEVEL%"
if "%CFGBAK_OK%"=="1" (
  copy /Y "%CFGBAK%" "%CFG%" >nul 2>nul
  if not exist "%CFG%" echo [ERROR] Failed to restore "%CFG%" from "%CFGBAK%"
)
if not "%BUILD_RC%"=="0" goto :fail
if not exist "%EXE%" goto :no_exe

rem  Remove legacy outputs so only the renamed exe remains in dist.
for %%F in (RedBeastTool.exe RedBeastTool.dll RedBeastTool.pdb RedBeastTool.deps.json RedBeastTool.runtimeconfig.json RedBeastTool.Wpf.exe RedBeastTool.Wpf.dll RedBeastTool.Wpf.pdb RedBeastTool.Wpf.deps.json RedBeastTool.Wpf.runtimeconfig.json) do if exist "%~dp0dist\%%F" del /F /Q "%~dp0dist\%%F" >nul 2>nul

echo.
echo [3/3] Build succeeded. Output file:
for %%F in ("%DLL%") do echo        %%~fF
for %%F in ("%DLL%") do echo        %%~zF bytes   modified %%~tF
echo        MSBuild log: "%LOG%"
echo        Launching "%EXE%" ...
start "" "%EXE%"
echo.
echo        Done. This window closes in 6 seconds.
timeout /t 6 /nobreak >nul
endlocal
exit /b 0

:no_proj
echo [ERROR] Project file not found: "%PROJ%"
pause
exit /b 1

:no_sdk
echo [ERROR] .NET SDK not found.
echo         Checked: bundled SDK, PATH, and %ProgramFiles%\dotnet\dotnet.exe
echo         Install .NET 8 SDK with Windows Desktop support.
pause
exit /b 1

:fail
echo.
echo [BUILD FAILED] See errors above, or the log: "%LOG%"
pause
exit /b 1

:no_exe
echo [ERROR] Build reported success but exe is missing: "%EXE%"
pause
exit /b 1
