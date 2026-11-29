@echo off

REM The version is required, as in make_action.bat: a build without one used to get a placeholder version, which the
REM update check always saw as older than any release.
SET VERSION=%1
IF "%VERSION%"=="" GOTO usage
IF /I "%VERSION%"=="raw" GOTO usage

dotnet restore LenovoLegionToolkit.sln || exit /b

REM Use PowerShell to get the current date in YYYYMMDD format
for /f %%i in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd"') do set BUILD_DATE=%%i

SET PATH=%PATH%;"C:\Program Files (x86)\Inno Setup 6"

REM Debug info is embedded in the DLLs, so error reports in the log folder name the file and line. Build paths in it
REM are replaced by /_/ (ContinuousIntegrationBuild), so no local folder names end up in the release.

dotnet publish LenovoLegionToolkit.WPF -c release -o build /p:DebugType=embedded /p:ContinuousIntegrationBuild=true /p:FileVersion=%VERSION% /p:Version=%VERSION% || exit /b
dotnet publish LenovoLegionToolkit.SpectrumTester -c release -o build /p:DebugType=embedded /p:ContinuousIntegrationBuild=true /p:FileVersion=%VERSION% /p:Version=%VERSION% || exit /b
dotnet publish LenovoLegionToolkit.Probe -c release -o build /p:DebugType=embedded /p:ContinuousIntegrationBuild=true /p:FileVersion=%VERSION% /p:Version=%VERSION% || exit /b
dotnet publish LenovoLegionToolkit.CLI -c release -o build /p:DebugType=embedded /p:ContinuousIntegrationBuild=true /p:FileVersion=%VERSION% /p:Version=%VERSION% || exit /b

echo Copying packaging files...
SET USE_MANIFEST=
FOR %%A IN (%*) DO IF "%%A"=="raw" SET USE_MANIFEST=-UseManifest
powershell -NoProfile -ExecutionPolicy Bypass -File ".\build_identity_package.ps1" -Version %VERSION% -OutputDir "build" %USE_MANIFEST% || exit /b

iscc make_installer.iss /DMyAppVersion=%VERSION% /DMyBuildDate=%BUILD_DATE% || exit /b

echo Stamping installer executable...
powershell -NoProfile -ExecutionPolicy Bypass -File ".\sign_installer.ps1" -InstallerPath "build_installer\LenovoLegionToolkitSetup-v%VERSION%_Build%BUILD_DATE%.exe" || exit /b

exit /b 0

:usage
echo Usage: make.bat ^<version^> [raw]
echo   for example: make.bat 2.36.27.0
exit /b 1
