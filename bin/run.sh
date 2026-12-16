#!/usr/bin/env bash
set -e
export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
cd "$(dirname "$0")/.."
dotnet build src/HospitalShiftPlanner/HospitalShiftPlanner.csproj -c Release -v minimal
exec dotnet run --project src/HospitalShiftPlanner/HospitalShiftPlanner.csproj -c Release --no-build -- "$@"
