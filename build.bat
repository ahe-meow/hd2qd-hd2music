@echo off
rem Builds HD2QD.HD2Music.dll, a plugin of HD2 Mod Quick Deploy:
rem   release\HD2QD.HD2Music.dll  system decoders (Media Foundation/WIC), external ffmpeg optional (~450 KB)
rem Needs the .NET SDK (8 or later): dotnet on PATH, or set DOTNET.
rem Verify.exe checks the contract, text, icon, framework references, the tab path and
rem builds the view and windows off-screen; it needs no game, network or manager.
cd /d "%~dp0"
if "%DOTNET%"=="" set DOTNET=dotnet
if not exist release mkdir release

echo Building HD2QD.HD2Music (system decoders)...
"%DOTNET%" build src\HD2QD.HD2Music.csproj -c Release -p:BaseIntermediateOutputPath=obj\default\ -o release || exit /b 1

"%DOTNET%" build tests\Verify.csproj -c Release || exit /b 1
"tests\bin\Release\net48\Verify.exe" "release\HD2QD.HD2Music.dll" || exit /b 1

echo.
echo Built: release\HD2QD.HD2Music.dll (system decoders)
