@echo off
cd /d "%~dp0\.."
dotnet run --project tests\HospitalShiftPlanner.Tests\HospitalShiftPlanner.Tests.csproj -c Release
