#!/usr/bin/env bash
# Regenerates RedStrata.slnx from every *.csproj under src/, tests/, tools/ and samples/.
set -euo pipefail
cd "$(dirname "$0")/../.."
{
  echo "<Solution>"
  for folder in src tests tools samples; do
    mapfile -t projects < <(find "$folder" -name '*.csproj' -not -path '*/bin/*' -not -path '*/obj/*' 2>/dev/null | sort)
    [ ${#projects[@]} -eq 0 ] && continue
    echo "  <Folder Name=\"/$folder/\">"
    for p in "${projects[@]}"; do echo "    <Project Path=\"$p\" />"; done
    echo "  </Folder>"
  done
  echo "</Solution>"
} > RedStrata.slnx
