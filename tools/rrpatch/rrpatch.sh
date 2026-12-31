#!/usr/bin/env bash
# Linux CLI wrapper for the adapted RoadRash30thEnhancement v2.0.0 patcher.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DLL="$HERE/bin/rrpatch.dll"
if [ ! -f "$DLL" ]; then
  export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
  dotnet build "$HERE/rrpatch.csproj" -c Release -o "$HERE/bin" >/dev/null
fi
exec dotnet "$DLL" "$@"
