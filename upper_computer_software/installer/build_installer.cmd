@echo off
rem ============================================================
rem  ArchivumU v2 发行版一键构建：
rem  1) Release 自包含单文件发布（win-x64，目标机无需 .NET Runtime）
rem  2) 拷贝产物到 installer\publish\
rem  3) WiX 编译 MSI（per-user 安装，开始菜单 + 桌面快捷方式）
rem  前置：dotnet tool install --global wix（已装则跳过）
rem         wix extension add -g WixToolset.UI.wixext
rem ============================================================
setlocal
cd /d "%~dp0"

rem ★ 本机 NuGet 的 path1 之谜：ProgramFiles(x86) 环境变量缺失，
rem   NuGet 解析离线包目录时拿到 null。任何 dotnet restore / wix 都要带上。
set "ProgramFiles(x86)=C:\Program Files (x86)"
set WIX_EULA_ACCEPTED=true

rem ---------- 1) Release 发布 ----------
echo [1/3] Release 发布（自包含单文件）...
dotnet publish "%~dp0..\ArchivumU_v2\ArchivumU_v2.csproj" -c Release -r win-x64 ^
  --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true
if errorlevel 1 (
  echo [x] 发布失败
  exit /b 1
)

rem ---------- 2) 收集产物 ----------
echo [2/3] 收集产物到 installer\publish ...
if not exist "%~dp0publish" mkdir "%~dp0publish"
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\ArchivumU_v2.exe" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\av_libglesv2.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\libHarfBuzzSharp.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\bin\Release\net8.0\win-x64\publish\libSkiaSharp.dll" "%~dp0publish\" >nul
copy /Y "%~dp0..\ArchivumU_v2\Assets\app.ico" "%~dp0publish\" >nul

rem ---------- 3) WiX 编译 MSI ----------
echo [3/3] 编译 MSI ...
wix build -arch x64 -ext WixToolset.UI.wixext ^
  -o "%~dp0ArchivumU_v2_Setup.msi" "%~dp0installer.wxs"
if errorlevel 1 (
  echo [x] MSI 编译失败
  exit /b 1
)

echo.
echo [ok] 产物: %~dp0ArchivumU_v2_Setup.msi
endlocal
