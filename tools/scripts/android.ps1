# Builds and runs the sample apps on a connected Android device.
#
#   tools/scripts/android.ps1 build|install|run|test|logs|pull|screenshot [-App hellovoxel|delve|terraces] [-Release] [-DebugSign] [-Measure] [-Online] [-Artifacts dir] [-Nodes n] [-GameArgs "..."]
#
# -DebugSign signs Release with the SDK debug key, -Measure (with -DebugSign) makes Release debuggable so that it takes arguments, and -Online lets
# the restore use the configured NuGet sources; the default restores offline.
# Delve needs its content: run tools/scripts/build-delve-assets.sh before building it.
# Environment: ANDROID_HOME (Android SDK), RS_JDK_HOME (JDK 17 or 21), ANDROID_SERIAL (if several devices are connected).
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet('build', 'install', 'run', 'test', 'logs', 'pull', 'screenshot')]
    [string] $Command,
    [switch] $Release,
    [switch] $DebugSign,
    [switch] $Measure,
    [switch] $Online,
    [ValidateSet('hellovoxel', 'delve', 'terraces')]
    [string] $App = 'hellovoxel',
    [string] $Artifacts = '',
    [int] $Nodes = 0,
    [string] $GameArgs = ''
)

$ErrorActionPreference = 'Stop'
$id = "dev.redstrata.$($App.ToLowerInvariant())"
$project, $logDirectory = switch ($App) { 'delve' { 'Delve.Android', 'saves/logs' } 'terraces' { 'Terraces.Android', 'logs' } default { 'HelloVoxel.Android', 'logs' } }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$out = Join-Path $root 'artifacts/sessions/android'
$configuration = $Release ? 'Release' : 'Debug'
$artifactsRoot = $Artifacts ? $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Artifacts) : (Join-Path $root 'artifacts')

if (-not $env:ANDROID_HOME) { throw 'Set ANDROID_HOME to the Android SDK.' }
$adb = Join-Path $env:ANDROID_HOME 'platform-tools/adb'
# Arguments reach the device shell inside single quotes.
if ($GameArgs.Contains("'")) { throw 'Game arguments must not contain a single quote.' }

function Build-App {
    $properties = @()
    if ($DebugSign) { $properties += '-p:RsDebugSign=true' }
    if ($Measure) { $properties += '-p:RsMeasure=true' }
    if ($Artifacts) { $properties += "-p:ArtifactsPath=$artifactsRoot" }
    if ($Nodes -gt 0) { $properties += "-m:$Nodes" }
    if (-not $Online) {
        # An empty feed: a restore can then only use packages that are already on this machine.
        $feed = Join-Path $root 'artifacts/offline-feed'
        New-Item -ItemType Directory -Force $feed | Out-Null
        $properties += "-p:RestoreSources=$feed"
    }
    $path = Join-Path $root "android/$project/$project.csproj"
    dotnet build $path -c $configuration @properties | Tee-Object -Variable output
    # Packing an APK sometimes fails to rename its own temporary file (XABAA7000). That alone is worth one more try.
    if ($LASTEXITCODE -ne 0) {
        $errors = @(@($output) -match '(^|: )error ')
        if ($errors.Count -gt 0 -and @($errors -notmatch 'error XABAA7000').Count -eq 0) {
            'Packing failed with XABAA7000, building once more.'
            dotnet build $path -c $configuration @properties
        }
    }
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
}

function Start-App([string] $arguments) {
    & $adb shell am force-stop $id
    & $adb shell am start -W -n "$id/.MainActivity" --es args "'$arguments'"
}

# exec-out is binary, so the process is redirected to the file without going through the pipeline.
function Save-Output([string[]] $arguments, [string] $file) {
    $process = Start-Process $adb -ArgumentList $arguments -RedirectStandardOutput $file -NoNewWindow -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "adb failed with code $($process.ExitCode)." }
}

function Get-AppFiles {
    New-Item -ItemType Directory -Force $out | Out-Null
    foreach ($file in 'exit-code.txt', 'logs/android.log', "$logDirectory/game.log", 'logs/stdout.log', 'shot.png') {
        & $adb shell run-as $id ls "files/$file" *> $null
        if ($LASTEXITCODE -eq 0) {
            $name = Split-Path $file -Leaf
            Save-Output @('exec-out', 'run-as', $id, 'cat', "files/$file") (Join-Path $out $name)
            "artifacts/sessions/android/$name"
        }
    }
}

switch ($Command) {
    'build' { Build-App }
    'install' {
        Build-App
        & $adb install -r (Join-Path $artifactsRoot "bin/$project/$($configuration.ToLowerInvariant())/$id-Signed.apk")
        if ($LASTEXITCODE -ne 0) { throw 'The installation failed.' }
    }
    'run' { Start-App $GameArgs }
    'pull' { Get-AppFiles }
    'logs' {
        $processId = "$(& $adb shell pidof $id)".Trim()
        if (-not $processId) { throw 'The app is not running; use pull for its log files.' }
        & $adb logcat -d "--pid=$processId"
    }
    'screenshot' {
        if (-not ((& $adb shell dumpsys window) -match "mCurrentFocus.*$id")) {
            throw 'The app is not in the foreground; no screenshot is taken.'
        }
        New-Item -ItemType Directory -Force $out | Out-Null
        Save-Output @('exec-out', 'screencap', '-p') (Join-Path $out 'screen.png')
        'artifacts/sessions/android/screen.png'
    }
    'test' {
        & $adb shell run-as $id rm -f files/exit-code.txt files/shot.png
        Remove-Item (Join-Path $out 'exit-code.txt'), (Join-Path $out 'shot.png') -ErrorAction Ignore
        Start-App "--seconds 20 --screenshot shot.png $GameArgs"
        $code = ''
        foreach ($attempt in 1..60) {
            Start-Sleep -Seconds 2
            $code = "$(& $adb shell run-as $id cat files/exit-code.txt 2>$null)".Trim()
            if ($code -match '^\d+$') { break }
            if (-not (& $adb shell pidof $id)) { break }
        }
        Get-AppFiles
        if ($code -ne '0') { throw "The run failed: exit code '$code' (empty: the process ended or hung)." }
        if (-not (Test-Path (Join-Path $out 'shot.png'))) { throw 'The run wrote no screenshot.' }
        'The run succeeded.'
    }
}
