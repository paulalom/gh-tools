@echo off
setlocal
if "%~1"=="" (
  echo Usage: build.cmd output-directory
  exit /b 1
)
for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "buildtools=%%V"
if not defined buildtools exit /b 1
call "%buildtools%\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64
if errorlevel 1 exit /b 1
if not exist "%~f1" mkdir "%~f1"
pushd "%~f1" || exit /b 1
set "mapper=%~dp0src\mapper"
set "singalong=%~dp0src\singalong"
set "replay=%~dp0src\replay"
set "tests=%~dp0tests"
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 /I"%mapper%" "%tests%\controls_test.cpp" /Fe:controls_test.exe
if errorlevel 1 exit /b 1
controls_test.exe
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE "%mapper%\mapper.cpp" /Fe:RiffmasterGH3.exe /link /SUBSYSTEM:WINDOWS ole32.lib
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /utf-8 /W4 /DUNICODE /D_UNICODE "%~dp0tools\diagnostics\tilt.cpp" /Fe:tilt_probe.exe /link /SUBSYSTEM:CONSOLE ole32.lib
if errorlevel 1 exit /b 1
set "csc=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 /LD "%singalong%\game_audio.cpp" /Fe:GH3Audio.dll /link ole32.lib mmdevapi.lib
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /EHsc /std:c++17 /permissive- /utf-8 /W4 /LD "%replay%\replay_video.cpp" /Fe:GH3Replay.dll /link d3d11.lib dxgi.lib windowsapp.lib user32.lib
if errorlevel 1 exit /b 1
"%csc%" /nologo /optimize+ /platform:x64 /target:winexe /out:GH3Lyrics.exe /r:System.Web.Extensions.dll ^
  "%singalong%\SongTiming.cs" "%singalong%\Singalong.cs" "%singalong%\AudioRecognition.cs" "%singalong%\MusicCatalog.cs" "%singalong%\NoteLog.cs" ^
  "%replay%\Replay.cs" "%replay%\ReplayFeedback.cs"
if errorlevel 1 exit /b 1
"%csc%" /nologo /optimize+ /platform:x64 /target:exe /main:GH3Singalong.LyricsTests /out:lyrics_test.exe /r:System.Web.Extensions.dll ^
  "%tests%\LyricsTests.cs" "%singalong%\SongTiming.cs" "%singalong%\Singalong.cs" "%singalong%\AudioRecognition.cs" ^
  "%singalong%\MusicCatalog.cs" "%singalong%\NoteLog.cs" "%replay%\Replay.cs" "%replay%\ReplayFeedback.cs"
if errorlevel 1 exit /b 1
lyrics_test.exe
set "result=%errorlevel%"
popd
exit /b %result%
