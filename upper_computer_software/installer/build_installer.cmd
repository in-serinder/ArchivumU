@echo off
rem ============================================================
rem  ArchivumU v2 release build (all-in-one):
rem  1) self-contained single-file publish (win-x64, no .NET runtime needed)
rem  2) collect artifacts into installer\publish
rem  3) build MSI with WiX (per-user install, shortcuts)
rem  Prereqs: dotnet tool install -g wix
rem           wix eula accept wix7
rem           wix extension add -g WixToolset.UI.wixext
rem ============================================================
setlocal
cd /d "%~dp0"

rem NOTE: this env var is MISSING on this machine and breaks every
rem dotnet restore / wix run with NuGet "path1 is null". Keep it set.
set "ProgramFiles(x86)=C:\Program Files (x86)"
set WIX_EULA_ACCEPTED=true

rem ---------- 1) Release publish ----------
echo [1/3] Release publish (self-contained single file)...
dotnet publish "%~dp0..\ArchivumU_v2\ArchivumU_v2.csproj" -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
if errorlevel 1 (
  echo [x] publish failed
  exit /b 1
)

rem ---------- 2) collect artifacts ----------
echo [2/3] collect artifacts into installer\publish ...
if not exist "%~dp0publish" mkdir "%~dp0publish"
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\ArchivumU_v2.exe" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\av_libglesv2.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\libHarfBuzzSharp.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\libSkiaSharp.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\Assets\app.ico" "%~dp0publish\" >nul

rem ---------- 3) build MSI ----------
echo [3/3] build MSI ...
wix build -arch x64 -ext WixToolset.UI.wixext ^
  -o "%~dp0ArchivumU_v2_Setup.msi" "%~dp0installer.wxs"
if errorlevel 1 (
  echo [x] MSI build failed
  exit /b 1
)

echo.
echo [ok] %~dp0ArchivumU_v2_Setup.msi
endlocal
