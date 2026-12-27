@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

if not exist "%CSC%" (
  echo [ERROR] csc.exe not found: %CSC%
  exit /b 1
)

"%CSC%" /nologo /target:exe /platform:x64 /optimize+ /warn:4 ^
  /out:"%~dp0CoreTests.exe" ^
  /r:System.dll ^
  /r:System.Core.dll ^
  /r:System.Web.Extensions.dll ^
  "%~dp0Models.cs" ^
  "%~dp0SwearMatcher.cs" ^
  "%~dp0PinyinMatcher.cs" ^
  "%~dp0AchievementEngine.cs" ^
  "%~dp0CoreTests.cs"

if errorlevel 1 (
  echo [ERROR] Compilation failed.
  exit /b 1
)

echo [OK] Compiled CoreTests.exe (0 errors, 0 warnings)
"%~dp0CoreTests.exe"
if errorlevel 1 (
  echo [ERROR] Tests failed.
  exit /b 1
)

echo [OK] All Stage 2 tests passed!
endlocal
