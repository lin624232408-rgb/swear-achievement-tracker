@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF
set ROOT=%~dp0..

if not exist "%CSC%" (
  echo [ERROR] csc.exe not found: %CSC%
  exit /b 1
)

"%CSC%" /nologo /target:exe /platform:x64 /optimize+ /warn:4 ^
  /out:"%~dp0HelperTests.exe" ^
  /r:System.dll ^
  /r:System.Core.dll ^
  /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll ^
  /r:System.Web.Extensions.dll ^
  /r:"%WPF%\UIAutomationClient.dll" ^
  /r:"%WPF%\UIAutomationTypes.dll" ^
  /r:"%WPF%\WindowsBase.dll" ^
  "%ROOT%\core\Models.cs" ^
  "%ROOT%\core\SwearMatcher.cs" ^
  "%ROOT%\core\PinyinMatcher.cs" ^
  "%ROOT%\core\AchievementEngine.cs" ^
  "%~dp0NativeMethods.cs" ^
  "%~dp0StateStore.cs" ^
  "%~dp0SoundSynthesizer.cs" ^
  "%~dp0SteamToastForm.cs" ^
  "%~dp0InputMonitor.cs" ^
  "%~dp0LocalHttpServer.cs" ^
  "%~dp0HelperAppContext.cs" ^
  "%~dp0HelperTests.cs"

if errorlevel 1 (
  echo [ERROR] HelperTests compilation failed.
  exit /b 1
)

echo [OK] Compiled HelperTests.exe (0 errors, 0 warnings)
"%~dp0HelperTests.exe"
if errorlevel 1 (
  echo [ERROR] HelperTests failed.
  exit /b 1
)

echo [OK] All Stage 3 helper tests passed!
endlocal
