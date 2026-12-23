#!/usr/bin/env bash
# Runs FarBases' server test on a local dedicated server, through valheim-testkit: copies the freshly built FarBases.dll
# and FarBases.ServerTest.dll into the test profile, then starts a fresh world named FarBasesTest. The test plugin
# logs SERVER TEST PASS or FAIL for each check, then SERVER TEST: ALL PASSED, and quits the server.
#
#   tools/test-server.sh
#
# Needs valheim-testkit (TESTKIT in tools/local.env; default ~/code/valheim/testkit) and its test profile, made once:
#   testkit/bin/make-profile.sh farbases-server --from "<Gale profile>" --minimal
# with ScanIntervalMinutes = 1 in that profile's BepInEx/config/local.farbases.cfg, so the rescan check runs quickly.
set -euo pipefail

here="$(dirname "$(readlink -f "$0")")"
settings="$here/local.env"
if [[ -f "$settings" ]]; then source "$settings"; fi
testkit="${TESTKIT:-$HOME/code/valheim/testkit}"
profile="${FARBASES_SERVER_PROFILE:-$HOME/.local/share/valheim-testkit/profiles/farbases-server}"

plugins="$profile/BepInEx/plugins/local-FarBases"
mkdir -p "$plugins"
cp "$here/../bin/Release/netstandard2.1/FarBases.dll" "$here/../test-server/bin/Release/netstandard2.1/FarBases.ServerTest.dll" "$plugins/"

"$testkit/bin/server.sh" --profile "$profile" --world FarBasesTest --fresh
grep -E "SERVER TEST" "$profile/BepInEx/LogOutput.log"
