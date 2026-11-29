@echo off
rem Builds two flavours of HD2QD.HD2Music.dll, a plugin of HD2 Mod Quick Deploy:
rem   release\HD2QD.HD2Music.dll       default, system decoders, external ffmpeg optional (~450 KB)
rem   release\HD2QD.HD2Music-Full.dll  Full, FFmpeg inside (~21 MB)
rem Needs the .NET SDK (8 or later): dotnet on PATH, or set DOTNET.
rem Verify.exe checks each file's contract, text, icon, framework references, the tab path and
rem builds the view and windows off-screen; it needs no game, network or manager.
cd /d "%~dp0"
if "%DOTNET%"=="" set DOTNET=dotnet
if not exist release mkdir release
if not exist release\default mkdir release\default
if not exist release\full mkdir release\full

echo Building default (system decoders)...
"%DOTNET%" build src\HD2QD.HD2Music.csproj -c Release -p:EmbeddedFfmpeg=false -p:BaseIntermediateOutputPath=obj\default\ -o release\default || exit /b 1
echo Building Full (embedded FFmpeg)...
"%DOTNET%" build src\HD2QD.HD2Music.csproj -c Release -p:EmbeddedFfmpeg=true -p:BaseIntermediateOutputPath=obj\full\ -o release\full || exit /b 1

copy /y "release\default\HD2QD.HD2Music.dll" "release\HD2QD.HD2Music.dll" >nul || exit /b 1
copy /y "release\full\HD2QD.HD2Music.dll" "release\HD2QD.HD2Music-Full.dll" >nul || exit /b 1

"%DOTNET%" build tests\Verify.csproj -c Release || exit /b 1
"tests\bin\Release\net48\Verify.exe" "release\HD2QD.HD2Music.dll" || exit /b 1
echo.
"tests\bin\Release\net48\Verify.exe" "release\HD2QD.HD2Music-Full.dll" || exit /b 1

echo.
echo Built: release\HD2QD.HD2Music.dll       (default, system decoders)
echo Built: release\HD2QD.HD2Music-Full.dll  (Full, FFmpeg inside)
