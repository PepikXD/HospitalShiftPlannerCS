#!/usr/bin/env bash
set -e
cd "$(dirname "$0")/.."
exec dotnet run --project tests/HospitalShiftPlanner.Tests/HospitalShiftPlanner.Tests.csproj -c Release
