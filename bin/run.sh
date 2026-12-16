#!/usr/bin/env bash
set -e
cd "$(dirname "$0")/.."
exec dotnet run --project src/HospitalShiftPlanner/HospitalShiftPlanner.csproj -c Release -- "$@"
