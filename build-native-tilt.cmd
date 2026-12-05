@echo off
setlocal
if "%~1"=="" (
  echo Usage: build-native-tilt.cmd output-directory
  exit /b 1
)
for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "buildtools=%%V"
if not defined buildtools exit /b 1
call "%buildtools%\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x86 -host_arch=x64
if errorlevel 1 exit /b 1
if not exist "%~f1" mkdir "%~f1"
pushd "%~f1" || exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 /LD /I"%~dp0src\mapper" "%~dp0src\native-tilt\native_tilt.cpp" /Fe:xinput1_3.dll /link /DEF:"%~dp0src\native-tilt\native_tilt.def"
set "result=%errorlevel%"
popd
exit /b %result%
