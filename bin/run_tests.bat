@echo off
setlocal
cd /d "%~dp0\.."

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [CHYBA] Nebyl nalezen .NET SDK ^(prikaz dotnet^).
    pause
    exit /b 1
)

dotnet run --project tests\HospitalShiftPlanner.Tests\HospitalShiftPlanner.Tests.csproj -c Release
if errorlevel 1 (
    echo.
    echo [CHYBA] Nektere testy selhaly ^(kod %ERRORLEVEL%^).
    pause
    exit /b %ERRORLEVEL%
)
pause
