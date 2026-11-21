@echo off
setlocal
if "%~1"=="" (
  echo Usage: build.cmd output-directory [GameInput-NuGet-native-include-directory]
  exit /b 1
)
set "gameinputinc=%USERPROFILE%\.nuget\packages\microsoft.gameinput\4.1.314\native\include"
if not "%~2"=="" set "gameinputinc=%~f2"
if not exist "%gameinputinc%\v4\GameInput.h" (
  echo Provide the native\include directory from the Microsoft.GameInput NuGet package.
  exit /b 1
)
for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "buildtools=%%V"
if not defined buildtools exit /b 1
call "%buildtools%\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64
if errorlevel 1 exit /b 1
if not exist "%~f1" mkdir "%~f1"
pushd "%~f1" || exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 "%~dp0controls_test.cpp" /Fe:controls_test.exe
if errorlevel 1 exit /b 1
controls_test.exe
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE /I"%gameinputinc%" "%~dp0mapper.cpp" /Fe:RiffmasterGH3.exe /link /SUBSYSTEM:WINDOWS ole32.lib
set "result=%errorlevel%"
popd
exit /b %result%
