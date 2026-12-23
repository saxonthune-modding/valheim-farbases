#!/usr/bin/env bash
# Runs a local Valheim dedicated server with BepInEx, for testing FarBases' server side.
#
#   tools/test-server.sh            start the server in the test world FarBasesTest (fresh each run)
#   tools/test-server.sh --keep     keep the test world from the previous run
#
# The server lives in ~/.local/share/far-bases-test/server (see README.md for how it was installed). Each run writes
# its logs to ~/.local/share/far-bases-test/runs/<UTC time>/ and points runs/latest at it.
set -euo pipefail

settings="$(dirname "$(readlink -f "$0")")/local.env"
if [[ -f "$settings" ]]; then source "$settings"; fi

root="${FARBASES_TEST_ROOT:-$HOME/.local/share/far-bases-test}"
server="$root/server"
saves="$root/saves"
run="$root/runs/$(date -u +%Y%m%d-%H%M%S)"

if [[ "${1:-}" == "--keep" ]]; then
    shift
else
    rm -rf "$saves/worlds_local/FarBasesTest" "$saves/worlds_local/FarBasesTest".*
fi
mkdir -p "$run" "$saves"
ln -sfn "$run" "$root/runs/latest"

cd "$server"
export DOORSTOP_ENABLED=1
export DOORSTOP_TARGET_ASSEMBLY=./BepInEx/core/BepInEx.Preloader.dll
export LD_LIBRARY_PATH="./doorstop_libs:./linux64:${LD_LIBRARY_PATH:-}"
export LD_PRELOAD="libdoorstop_x64.so:${LD_PRELOAD:-}"
export SteamAppId=892970

# A random password: the server is not meant for players.
password="test$RANDOM$RANDOM"
status=0
./valheim_server.x86_64 -batchmode -nographics -name "FarBasesTest" -port "${FARBASES_TEST_PORT:-2476}" -world "FarBasesTest" \
    -password "$password" -public 0 -savedir "$saves" -logFile "$run/server.log" "$@" || status=$?
cp BepInEx/LogOutput.log "$run/bepinex.log" 2>/dev/null || true
echo "Server exited with status $status; logs in $run"
exit "$status"
