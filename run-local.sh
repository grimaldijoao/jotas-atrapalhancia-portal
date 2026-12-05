#!/usr/bin/env bash
set -eu
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
if [[ -x "$HOME/.local/share/jotas-portal/dotnet/dotnet" ]]; then
  dotnet="$HOME/.local/share/jotas-portal/dotnet/dotnet"
else
  dotnet="$(command -v dotnet)" || { echo "Install the .NET 8 SDK first." >&2; exit 1; }
fi
exec "$dotnet" run --project JotasAtrapalhanciaPortal.csproj -- --local
