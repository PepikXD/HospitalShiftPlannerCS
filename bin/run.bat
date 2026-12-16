@echo off
setlocal
set DOTNET_NOLOGO=1
set DOTNET_CLI_TELEMETRY_OPTOUT=1
cd /d "%~dp0\.."

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [CHYBA] Nebyl nalezen .NET SDK ^(prikaz dotnet^).
    echo Nainstalujte .NET 8.0 SDK ^(nebo novejsi^) z https://dotnet.microsoft.com/download
    pause
    exit /b 1
)

echo Pripravuji aplikaci ^(prvni spusteni stahuje balicky Avalonia UI a kompiluje, prosim pockejte^)...
dotnet build src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release -v minimal
if errorlevel 1 (
    echo.
    echo [CHYBA] Kompilace selhala ^(kod %ERRORLEVEL%^).
    pause
    exit /b %ERRORLEVEL%
)

echo Oteviram aplikaci Planovani smen v male nemocnici...
if "%~1"=="" (
    dotnet run --project src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release --no-build
) else (
    dotnet run --project src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release --no-build -- %*
)

if errorlevel 1 (
    echo.
    echo [CHYBA] Aplikace skoncila s chybou ^(kod %ERRORLEVEL%^).
    pause
    exit /b %ERRORLEVEL%
)
