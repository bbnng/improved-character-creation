@echo off
setlocal
if "%DOTNET%"=="" (
  if defined DOTNET_ROOT (
    set "DOTNET=%DOTNET_ROOT%\dotnet.exe"
  ) else (
    set "DOTNET=dotnet"
  )
)
if "%GAME_DIR%"=="" set "GAME_DIR=C:\Program Files (x86)\Steam\steamapps\common\Tainted Grail The Fall of Avalon"
set "PLUGIN_DIR=%GAME_DIR%\BepInEx\plugins\RacemenuAvalon"

echo [1/2] Building Improved Character Creation (Release)...
"%DOTNET%" build "%~dp0src\RacemenuAvalon\RacemenuAvalon.csproj" -c Release -p:GameDir="%GAME_DIR%" -p:UseSharedCompilation=false --disable-build-servers
if errorlevel 1 exit /b 1

echo [2/2] Deploying RacemenuAvalon.dll to "%PLUGIN_DIR%"...
if not exist "%PLUGIN_DIR%" mkdir "%PLUGIN_DIR%"
if not exist "%PLUGIN_DIR%\Presets" mkdir "%PLUGIN_DIR%\Presets"
if not exist "%PLUGIN_DIR%\CoSaves" mkdir "%PLUGIN_DIR%\CoSaves"
if not exist "%PLUGIN_DIR%\Sculpts" mkdir "%PLUGIN_DIR%\Sculpts"
if not exist "%PLUGIN_DIR%\Assets\Hairs" mkdir "%PLUGIN_DIR%\Assets\Hairs"
if not exist "%PLUGIN_DIR%\Assets\Beards" mkdir "%PLUGIN_DIR%\Assets\Beards"
if not exist "%PLUGIN_DIR%\Assets\Eyes" mkdir "%PLUGIN_DIR%\Assets\Eyes"
if not exist "%PLUGIN_DIR%\Assets\Eyebrows" mkdir "%PLUGIN_DIR%\Assets\Eyebrows"
if not exist "%PLUGIN_DIR%\Assets\FaceTattoos" mkdir "%PLUGIN_DIR%\Assets\FaceTattoos"
if not exist "%PLUGIN_DIR%\Assets\BodyTattoos" mkdir "%PLUGIN_DIR%\Assets\BodyTattoos"
if not exist "%PLUGIN_DIR%\Assets\FaceSkins" mkdir "%PLUGIN_DIR%\Assets\FaceSkins"
if not exist "%PLUGIN_DIR%\Assets\BodySkins" mkdir "%PLUGIN_DIR%\Assets\BodySkins"
if not exist "%PLUGIN_DIR%\Assets\Overlays\Face" mkdir "%PLUGIN_DIR%\Assets\Overlays\Face"
if not exist "%PLUGIN_DIR%\Assets\Overlays\Body" mkdir "%PLUGIN_DIR%\Assets\Overlays\Body"
if not exist "%PLUGIN_DIR%\Packs" mkdir "%PLUGIN_DIR%\Packs"

copy /Y "%~dp0src\RacemenuAvalon\bin\Release\RacemenuAvalon.dll" "%PLUGIN_DIR%\RacemenuAvalon.dll" >nul
if errorlevel 1 (
  echo DEPLOY FAILED: the game is probably running and has the DLL locked. Close it and run build.cmd again.
  exit /b 1
)
echo Done! Deployed to "%PLUGIN_DIR%\RacemenuAvalon.dll"
endlocal
