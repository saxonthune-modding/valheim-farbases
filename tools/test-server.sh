#!/usr/bin/env bash
# Runs a local Valheim dedicated server with BepInEx, for testing FarBases' server side.
#
#   tools/test-server.sh                    start the server in the test world FarBasesTest (fresh each run)
#   tools/test-server.sh --keep             keep the test world from the previous run
#   tools/test-server.sh --world <name>     run another world from the server's saves, kept as it is
#
# The server lives in ~/.local/share/far-bases-test/server (see .rhidoc/01-notes.md for how it was installed). Each
# run writes its logs to ~/.local/share/far-bases-test/runs/<UTC time>/ and points runs/latest at it. The password
# is FARBASES_TEST_PASSWORD from tools/local.env, or a random one printed at start.
set -euo pipefail

settings="$(dirname "$(readlink -f "$0")")/local.env"
if [[ -f "$settings" ]]; then source "$settings"; fi

root="${FARBASES_TEST_ROOT:-$HOME/.local/share/far-bases-test}"
server="$root/server"
saves="$root/saves"
run="$root/runs/$(date -u +%Y%m%d-%H%M%S)"
world="FarBasesTest"

case "${1:-}" in
    --keep) shift ;;
    --world) world="${2:?give the world name}"; shift 2 ;;
    *) rm -rf "$saves/worlds_local/FarBasesTest" "$saves/worlds_local/FarBasesTest".* ;;
esac
mkdir -p "$run" "$saves"
ln -sfn "$run" "$root/runs/latest"

cd "$server"
export DOORSTOP_ENABLED=1
# FARBASES_TEST_BEPINEX can name another folder holding a BepInEx setup, such as a copy of a mod pack; BepInEx then
# loads its plugins and config from there instead of the server's own.
bepinex="${FARBASES_TEST_BEPINEX:-$server}"
export DOORSTOP_TARGET_ASSEMBLY="$bepinex/BepInEx/core/BepInEx.Preloader.dll"
export LD_LIBRARY_PATH="./doorstop_libs:./linux64:${LD_LIBRARY_PATH:-}"
export LD_PRELOAD="libdoorstop_x64.so:${LD_PRELOAD:-}"
export SteamAppId=892970

password="${FARBASES_TEST_PASSWORD:-test$RANDOM$RANDOM}"
echo "World $world, port ${FARBASES_TEST_PORT:-2476}, password $password"
status=0
./valheim_server.x86_64 -batchmode -nographics -name "FarBasesTest" -port "${FARBASES_TEST_PORT:-2476}" -world "$world" \
    -password "$password" -public 0 -savedir "$saves" -logFile "$run/server.log" "$@" || status=$?
cp "$bepinex/BepInEx/LogOutput.log" "$run/bepinex.log" 2>/dev/null || true
echo "Server exited with status $status; logs in $run"
exit "$status"
