#!/usr/bin/env bash
# Generates Delve textures/sounds into samples/Delve/content and cooks artifacts/delve/delve.rspak.
set -euo pipefail
cd "$(dirname "$0")/../.."
dotnet run --project tools/delve-assetgen -c Release -- --out samples/Delve/content --cook artifacts/delve/delve.rspak
