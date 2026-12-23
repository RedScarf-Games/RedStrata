# Generates Delve textures/sounds into samples/Delve/content and cooks artifacts/delve/delve.rspak.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..\..')
dotnet run --project tools/delve-assetgen -c Release -- --out samples/Delve/content --cook artifacts/delve/delve.rspak
exit $LASTEXITCODE
