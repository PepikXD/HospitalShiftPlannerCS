@echo off
setlocal
cd /d "%~dp0\.."

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [CHYBA] Nebyl nalezen .NET SDK ^(prikaz dotnet^).
    echo Nainstalujte .NET 8.0 SDK ^(nebo novejsi^) z https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

echo Spoustim Planovani smen v male nemocnici ^(C# / Avalonia UI^)...
if "%~1"=="" (
    dotnet run --project src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release
) else (
    dotnet run --project src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release -- %*
)

if errorlevel 1 (
    echo.
    echo [CHYBA] Aplikace skoncila s chybou ^(kod %ERRORLEVEL%^).
    pause
    exit /b %ERRORLEVEL%
)
