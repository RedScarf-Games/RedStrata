# Makes a zip per sample game for Windows x64. A player unpacks it and starts the .exe in it.
#
#   tools/scripts/publish-windows.ps1 [-App hellovoxel|terraces|delve] [-FrameworkDependent] [-Online]
#
# Without -App it makes all of them. The zips are written to artifacts/publish-windows/<name>-<version>-win-x64.zip.
# The game holds its own .NET runtime. With -FrameworkDependent it is much smaller, but the player has to install the .NET 10 runtime.
# The restore uses only packages that are already on this machine; -Online lets it use the configured NuGet sources.
# The content of Delve is cooked first when it is missing or older than its generator.
#requires -Version 7
param(
    [ValidateSet('hellovoxel', 'terraces', 'delve')]
    [string[]] $App = @('hellovoxel', 'terraces', 'delve'),
    [switch] $FrameworkDependent,
    [switch] $Online
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$out = Join-Path $root 'artifacts/publish-windows'
$rid = 'win-x64'
$pak = Join-Path $root 'artifacts/delve/delve.rspak'
$games = @{
    hellovoxel = @{ Name = 'HelloVoxel'; Title = 'HelloVoxel'; Data = 'hello-voxel' }
    terraces   = @{ Name = 'Terraces'; Title = 'Terraces'; Data = 'terraces' }
    delve      = @{ Name = 'Delve'; Title = 'Strata Delve'; Data = 'saves' }
}

function Update-DelveContent {
    $generator = 'samples/Delve.Assets', 'tools/delve-assetgen' | ForEach-Object { Join-Path $root $_ }
    if (Test-Path $pak) {
        $written = (Get-Item $pak).LastWriteTimeUtc
        $newer = Get-ChildItem $generator -Recurse -File | Where-Object { $_.LastWriteTimeUtc -gt $written }
        if (-not $newer) { return }
    }
    Push-Location
    try { & (Join-Path $PSScriptRoot 'build-delve-assets.ps1') | Out-Host }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'Cooking the content of Delve failed.' }
}

# Makes the program start without a console window, whatever the OutputType of its project is: the subsystem field of the PE header.
function Set-WindowsSubsystem([string] $exe) {
    $stream = [IO.File]::Open($exe, 'Open', 'ReadWrite')
    try {
        $reader = New-Object IO.BinaryReader $stream
        $stream.Position = 0x3C
        $header = $reader.ReadInt32()
        $stream.Position = $header
        if ($reader.ReadUInt32() -ne 0x4550) { throw "$exe is not a Windows program." }
        $stream.Position = $header + 92
        $stream.Write([byte[]](2, 0), 0, 2)
    }
    finally { $stream.Dispose() }
}

function Get-PlayerReadme($game, [string] $version) {
    $runtime = if ($FrameworkDependent) { "- The .NET 10 runtime for x64: https://dotnet.microsoft.com/download/dotnet/10.0`r`n" } else { '' }
    return @"
$($game.Title) $version, a sample game of the RedStrata engine
https://github.com/RedScarf-Games/RedStrata

Start $($game.Name).exe. Keep it in a folder that you may write to, so not in "Program Files".

It needs:
- Windows 10 or 11, 64 bit
- A graphics driver with OpenGL 3.3
$runtime
The program is not signed, so Windows may warn you at the first start.

Your worlds, settings and logs are in the folder $($game.Data) beside the program.
To move to a new version, copy that folder into the new one. To uninstall, delete the whole folder.

"@ -replace "`r?`n", "`r`n"
}

function Publish-Game($game) {
    $project = Join-Path $root "samples/$($game.Name)/$($game.Name).csproj"
    $version = "$(dotnet msbuild $project -getProperty:Version)".Trim()
    if ($LASTEXITCODE -ne 0 -or -not $version) { throw "Could not read the version of $($game.Name)." }

    $kind = if ($FrameworkDependent) { "$rid-needs-dotnet10" } else { $rid }
    $folder = Join-Path $out "stage/$kind/$($game.Name)-$version"
    $zip = Join-Path $out "$($game.Name)-$version-$kind.zip"
    foreach ($old in $folder, $zip) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }

    # Without symbols and with mapped paths, so that no path of this machine gets into the files.
    $properties = @(
        '-p:DebugType=none'
        '-p:PublishDocumentationFiles=false'
        '-p:PublishReferencesDocumentationFiles=false'
        "-p:PathMap=$root=/_"
        '-p:DisableTransitiveFrameworkReferenceDownloads=true'
    )
    # One file with the runtime in it. The other variant stays a folder of files, because one file needs the runtime package too.
    if (-not $FrameworkDependent) { $properties += '-p:PublishSingleFile=true', '-p:EnableSingleFileAnalyzer=false' }
    if (-not $Online) {
        # An empty feed: a restore can then only use packages that are already on this machine.
        $feed = Join-Path $root 'artifacts/offline-feed'
        New-Item -ItemType Directory -Force $feed | Out-Null
        $properties += "-p:RestoreSources=$feed"
    }
    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    $build = Join-Path $out 'build'
    dotnet publish $project -c Release -r $rid --self-contained $selfContained --artifacts-path $build -o $folder --nologo @properties | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing $($game.Name) failed. If a package was not found (NU1101, NU1102), use -Online or -FrameworkDependent."
    }

    Set-WindowsSubsystem (Join-Path $folder "$($game.Name).exe")
    if ($game.Name -eq 'Delve' -and -not (Test-Path (Join-Path $folder 'content/delve.rspak'))) { throw 'The cooked content of Delve is not in the output.' }

    foreach ($file in 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md') { Copy-Item (Join-Path $root $file) $folder }
    if (-not $FrameworkDependent) {
        # The runtime is inside the program, so its own license and notices go with it.
        $pack = dotnet msbuild $project -t:ResolveFrameworkReferences -getItem:ResolvedRuntimePack -p:RuntimeIdentifier=$rid -p:SelfContained=true "-p:ArtifactsPath=$build" | Out-String | ConvertFrom-Json
        $directory = @($pack.Items.ResolvedRuntimePack | Where-Object { $_.FrameworkName -eq 'Microsoft.NETCore.App' })[0].PackageDirectory
        if (-not $directory) { throw 'The .NET runtime pack was not found.' }
        Copy-Item (Join-Path $directory 'LICENSE.TXT') (Join-Path $folder 'DOTNET-LICENSE.txt')
        Copy-Item (Join-Path $directory 'THIRD-PARTY-NOTICES.TXT') (Join-Path $folder 'DOTNET-THIRD-PARTY-NOTICES.txt')
    }
    [IO.File]::WriteAllText((Join-Path $folder 'README.txt'), (Get-PlayerReadme $game $version))

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $zip
}

if ($App -contains 'delve') { Update-DelveContent }
$zips = foreach ($name in $App) { Publish-Game $games[$name] }
$zips | ForEach-Object { '{0}  {1:n1} MB' -f $_.Substring($root.Length + 1).Replace('\', '/'), ((Get-Item $_).Length / 1MB) }
