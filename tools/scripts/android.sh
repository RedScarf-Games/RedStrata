#!/usr/bin/env bash
# Builds and runs the sample apps on a connected Android device.
#
#   tools/scripts/android.sh build|install|run|test|logs|pull|screenshot [options] [-- game arguments]
#
# Options: --app hellovoxel|delve|terraces (default hellovoxel)  --release  --debug-sign (Release signed with the SDK debug key)  --measure (debuggable Release, takes arguments; with --debug-sign)
#          --online   (let the restore use the configured NuGet sources; the default restores offline)
#          --artifacts <dir> (build output instead of artifacts/)  --nodes <n> (parallel build nodes)
# Delve needs its content: run tools/scripts/build-delve-assets.sh before building it.
#
# Environment: ANDROID_HOME (Android SDK), RS_JDK_HOME (JDK 17 or 21), ANDROID_SERIAL (if several devices are connected).
# run and test with arguments need a debuggable build (Debug, or --release --debug-sign --measure).
set -euo pipefail
export MSYS_NO_PATHCONV=1

root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/artifacts/sessions/android"
cd "$root"

fail() { echo "$*" >&2; exit 1; }

[ $# -ge 1 ] || fail "usage: android.sh build|install|run|test|logs|pull|screenshot [--app hellovoxel|delve|terraces] [--release] [--debug-sign] [--measure] [--online] [--artifacts dir] [--nodes n] [-- args]"
command="$1"; shift
configuration=Debug
online=0
properties=()
args=""
name=hellovoxel
artifacts=artifacts
while [ $# -gt 0 ]; do
    case "$1" in
        --app) [ $# -ge 2 ] || fail "--app needs a value"; name="$2"; shift ;;
        --artifacts) [ $# -ge 2 ] || fail "--artifacts needs a value"; artifacts="$2"; shift ;;
        --nodes) [ $# -ge 2 ] || fail "--nodes needs a value"; properties+=("-m:$2"); shift ;;
        --release) configuration=Release ;;
        --debug-sign) properties+=(-p:RsDebugSign=true) ;;
        --measure) properties+=(-p:RsMeasure=true) ;;
        --online) online=1 ;;
        --) shift; args="$*"; break ;;
        *) fail "unknown option $1" ;;
    esac
    shift
done

case "$name" in
    hellovoxel) project=HelloVoxel.Android; log_directory=logs ;;
    delve) project=Delve.Android; log_directory=saves/logs ;;
    terraces) project=Terraces.Android; log_directory=logs ;;
    *) fail "unknown app $name" ;;
esac
app="dev.redstrata.$name"
if [ "$artifacts" != artifacts ]; then
    mkdir -p "$artifacts"
    artifacts="$(cd "$artifacts" && pwd)"
    directory="$artifacts"
    command -v cygpath >/dev/null && directory="$(cygpath -w "$artifacts")"
    properties+=("-p:ArtifactsPath=$directory")
fi

[ -n "${ANDROID_HOME:-}" ] || fail "Set ANDROID_HOME to the Android SDK."
adb="$ANDROID_HOME/platform-tools/adb"
command -v cygpath >/dev/null && adb="$(cygpath -u "$ANDROID_HOME")/platform-tools/adb"
# Arguments reach the device shell inside single quotes.
case "$args" in *\'*) fail "Game arguments must not contain a single quote." ;; esac

build() {
    if [ "$online" -eq 0 ]; then
        # An empty feed: a restore can then only use packages that are already on this machine.
        mkdir -p artifacts/offline-feed
        feed="$root/artifacts/offline-feed"
        command -v cygpath >/dev/null && feed="$(cygpath -w "$feed")"
        properties+=("-p:RestoreSources=$feed")
    fi
    log="$(mktemp)"
    code=0
    compile 2>&1 | tee "$log" || code=$?
    # Packing an APK sometimes fails to rename its own temporary file (XABAA7000). That alone is worth one more try.
    if [ "$code" -ne 0 ] && grep -q "error XABAA7000" "$log" && ! grep -E "(^|: )error " "$log" | grep -qv "error XABAA7000"; then
        echo "Packing failed with XABAA7000, building once more."
        code=0
        compile || code=$?
    fi
    rm -f "$log"
    return "$code"
}

compile() { dotnet build "android/$project/$project.csproj" -c "$configuration" ${properties[@]+"${properties[@]}"}; }

apk() { echo "$artifacts/bin/$project/$(echo "$configuration" | tr '[:upper:]' '[:lower:]')/$app-Signed.apk"; }

start() {
    "$adb" shell am force-stop "$app"
    "$adb" shell am start -W -n "$app/.MainActivity" --es args "'$1'"
}

foreground() { "$adb" shell dumpsys window | grep mCurrentFocus | grep -q "$app"; }

private_file() { "$adb" exec-out run-as "$app" cat "files/$1"; }

pull() {
    mkdir -p "$out"
    for file in exit-code.txt logs/android.log "$log_directory/game.log" logs/stdout.log shot.png; do
        if "$adb" shell run-as "$app" ls "files/$file" >/dev/null 2>&1; then
            private_file "$file" > "$out/$(basename "$file")"
            echo "artifacts/sessions/android/$(basename "$file")"
        fi
    done
}

case "$command" in
    build) build ;;
    install) build; "$adb" install -r "$(apk)" ;;
    run) start "$args" ;;
    pull) pull ;;
    logs)
        pid="$("$adb" shell pidof "$app" | tr -d '\r')"
        [ -n "$pid" ] || fail "The app is not running; use pull for its log files."
        "$adb" logcat -d --pid="$pid"
        ;;
    screenshot)
        foreground || fail "The app is not in the foreground; no screenshot is taken."
        mkdir -p "$out"
        "$adb" exec-out screencap -p > "$out/screen.png"
        echo "artifacts/sessions/android/screen.png"
        ;;
    test)
        "$adb" shell run-as "$app" rm -f files/exit-code.txt files/shot.png
        rm -f "$out/exit-code.txt" "$out/shot.png"
        start "--seconds 20 --screenshot shot.png $args"
        code=""
        for _ in $(seq 1 60); do
            sleep 2
            code="$("$adb" shell run-as "$app" cat files/exit-code.txt 2>/dev/null | tr -d '\r' || true)"
            case "$code" in [0-9]*) break ;; esac
            "$adb" shell pidof "$app" >/dev/null || break
        done
        pull
        [ "$code" = 0 ] || fail "The run failed: exit code '${code:-none, the process ended or hung}'."
        [ -s "$out/shot.png" ] || fail "The run wrote no screenshot."
        echo "The run succeeded."
        ;;
    *) fail "unknown command $command" ;;
esac
