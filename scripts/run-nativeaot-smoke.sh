#!/usr/bin/env bash
# Publishes DuckDB.NET.NativeAotSmoke with NativeAOT and runs it. Exits non-zero if any check fails.
# Usage: scripts/run-nativeaot-smoke.sh [runtime-identifier]
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

if [[ $# -ge 1 ]]; then
  rid="$1"
else
  case "$(uname -s)-$(uname -m)" in
    Darwin-arm64) rid="osx-arm64" ;;
    Darwin-x86_64) rid="osx-x64" ;;
    Linux-aarch64) rid="linux-arm64" ;;
    Linux-x86_64) rid="linux-x64" ;;
    *) echo "Pass a runtime identifier for $(uname -s)-$(uname -m)." >&2; exit 2 ;;
  esac
fi

out="$root/DuckDB.NET.NativeAotSmoke/bin/publish/$rid"
dotnet publish "$root/DuckDB.NET.NativeAotSmoke/NativeAotSmoke.csproj" -c Release -r "$rid" -o "$out"
"$out/DuckDB.NET.NativeAotSmoke"
