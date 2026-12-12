@echo off
setlocal
cd /d "%~dp0"

rem 本机 dotnet restore 会报 NuGet "path1" 空参数错误（V1 也一样），
rem 因此复用 V1 已经还原好的 obj 产物，再用 --no-restore 构建。
if not exist "obj\project.assets.json" (
  echo [i] 缺少 obj\project.assets.json，从 V1 复制 NuGet 产物...
  if not exist "obj" mkdir "obj"
  copy /Y "..\ArchivumU\obj\project.assets.json" "obj\" >nul
  copy /Y "..\ArchivumU\obj\project.nuget.cache" "obj\" >nul
  copy /Y "..\ArchivumU\obj\ArchivumU.csproj.nuget.g.props" "obj\ArchivumU_v2.csproj.nuget.g.props" >nul
  copy /Y "..\ArchivumU\obj\ArchivumU.csproj.nuget.g.targets" "obj\ArchivumU_v2.csproj.nuget.g.targets" >nul
)

dotnet build ArchivumU_v2.csproj --no-restore %*
if errorlevel 1 (
  echo.
  echo [x] 构建失败
  exit /b 1
)

echo.
echo [ok] 产物: bin\Debug\net8.0\ArchivumU_v2.exe
