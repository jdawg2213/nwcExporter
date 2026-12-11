#!/usr/bin/env bash
# Starts the Finance Agent demo on macOS or Linux. Press Ctrl+C to stop it.
cd "$(dirname "$0")"
if ! command -v dotnet >/dev/null; then
  echo "The .NET 8 SDK isn't installed. Get it from https://dotnet.microsoft.com/download/dotnet/8.0"
  exit 1
fi
echo "Starting Finance Agent. Open http://localhost:5048 once it says 'Now listening'."
dotnet run --project src/FinanceAgent.Api --launch-profile FinanceAgent
