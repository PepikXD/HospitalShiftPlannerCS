@echo off
cd /d "%~dp0\.."
dotnet run --project src\HospitalShiftPlanner\HospitalShiftPlanner.csproj -c Release -- %*
