#!/bin/bash
# task 256: re-shoot cliff1 FULL vs suncache_off after the F refresh (normal kernels, no raystats / demo / diag)
cd "$(dirname "$0")/../.."
set -uo pipefail
D=Logs/overnight/256
source tools/play-flags.sh
source tools/unity-lock.sh
unity_lock_acquire
trap 'unity_lock_release' EXIT
echo "start $(date +%T)"
BUILD_ONLY=1 ./run-cost-split.sh > "$D/build_fcheck.out" 2>&1
tail -1 "$D/build_fcheck.out" | grep -q DONE || { echo "BUILD FAILED"; tail -5 "$D/build_fcheck.out"; exit 2; }
echo "build end $(date +%T)"
COMMON="$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 40 -startsun 16 -suncache 1 -costpaths cliff"
COMMON="$COMMON -costarms none -costtimedpaths none -coststillarms suncache_off -coststillraw"
SKIP_BUILD=1 EXTRA="$COMMON" ./run-cost-split.sh > "$D/launch_fcheck.out" 2>&1 < /dev/null
r=$(sed -n 's/^report: \([^ ]*\) .*/\1/p' "$D/launch_fcheck.out"); cp "$r" "$D/costsplit_fcheck.txt" 2>/dev/null
echo "launch end $(date +%T) report $r"
echo ALLDONE
