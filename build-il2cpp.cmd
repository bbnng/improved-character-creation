@echo off
setlocal
rem IL2CPP build of Improved Character Creation (BepInEx 6 IL2CPP). The Mono build stays build.cmd.
if "%DOTNET%"=="" (
  if defined DOTNET_ROOT (
    set "DOTNET=%DOTNET_ROOT%\dotnet.exe"
  ) else (
    set "DOTNET=dotnet"
  )
)
if "%GAME_DIR%"=="" set "GAME_DIR=C:\Program Files (x86)\Steam\steamapps\common\Tainted Grail The Fall of Avalon"
set "PLUGIN_DIR=%GAME_DIR%\BepInEx\plugins\RacemenuAvalon"

echo [1/2] Building Improved Character Creation IL2CPP (Release)...
"%DOTNET%" build "%~dp0src\RacemenuAvalon.IL2CPP\RacemenuAvalon.IL2CPP.csproj" -c Release -p:GameDir="%GAME_DIR%" -p:UseSharedCompilation=false --disable-build-servers
if errorlevel 1 exit /b 1

echo [2/2] Deploying RacemenuAvalon.dll to "%PLUGIN_DIR%"...
if not exist "%PLUGIN_DIR%" mkdir "%PLUGIN_DIR%"
copy /Y "%~dp0src\RacemenuAvalon.IL2CPP\bin\Release\RacemenuAvalon.dll" "%PLUGIN_DIR%\RacemenuAvalon.dll" >nul
if errorlevel 1 (
  echo DEPLOY FAILED: the game is probably running and has the DLL locked. Close it and run build-il2cpp.cmd again.
  exit /b 1
)
echo Done! Deployed to "%PLUGIN_DIR%\RacemenuAvalon.dll"
endlocal
