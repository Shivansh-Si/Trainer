@echo off
setlocal
cd /d "%~dp0"
echo Belmont's Curse trainer - build
echo.

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo ERROR: the C# compiler that normally ships with Windows was not found.
  echo Expected: %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
  echo Tell me this message and I will find another way to build it.
  pause
  exit /b 1
)

echo Using compiler: %CSC%
echo Compiling BCTrainer.cs ...
"%CSC%" /nologo /target:exe /platform:x64 /optimize+ /out:BCTrainer.exe BCTrainer.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED. Copy ALL the lines above (the ones that say error CS....) and send them to me.
  pause
  exit /b 1
)

echo.
echo Build OK: %~dp0BCTrainer.exe
echo.
echo Next steps:
echo   1. Run  BCTrainer.exe --shortcuts   to create desktop shortcuts (optional)
echo   2. Start the game, then double-click BCTrainer.exe (or use a shortcut)
echo   See README.txt for details.
echo.
pause
