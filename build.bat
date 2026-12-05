@echo off
:: Builds the free version of LabDashboard (needs the .NET SDK).
::   Result: deploy\release\LabDashboard.exe
cd /d "%~dp0"
tasklist /fi "imagename eq LabDashboard.exe" | find /i "LabDashboard.exe" >nul && (echo Quit LabDashboard from the tray first, then run this again. & pause & exit /b 1)
dotnet build LabDashboard.csproj -c Release --nologo --no-incremental
if errorlevel 1 (echo BUILD FAILED & pause & exit /b 1)
echo.
echo Built: deploy\release\LabDashboard.exe
pause
