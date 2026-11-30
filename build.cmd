@echo off
setlocal
cd /d "%~dp0"

set MSB=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe
if not exist "%MSB%" (
  echo MSBuild not found: %MSB%
  echo Install .NET Framework 4.8 targeting pack or build from Visual Studio.
  exit /b 1
)

if defined FANHUD_CSC_DIR (
  echo Using C# compiler from: %FANHUD_CSC_DIR%
) else (
  echo Using the C# compiler bundled with MSBuild.
  echo If it reports "CS1617: invalid option 7.3", set FANHUD_CSC_DIR to a newer Roslyn folder.
)

echo.
echo === Building FanHud ===
"%MSB%" FanHud.csproj -p:Configuration=Release -p:Platform=x64 -v:minimal -nologo
if errorlevel 1 goto fail

echo.
echo === Building FanHudLaunch ===
"%MSB%" launcher\FanHudLaunch.csproj -p:Configuration=Release -p:Platform=x64 -v:minimal -nologo
if errorlevel 1 goto fail

echo.
echo Build finished:
dir /b out\*.exe 2>nul
echo.
echo Run out\FanHud.exe (UAC prompt) or out\FanHudLaunch.exe (silent elevation).
exit /b 0

:fail
echo.
echo Build FAILED.
exit /b 1
