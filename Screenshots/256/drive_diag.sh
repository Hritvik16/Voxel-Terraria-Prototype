#!/bin/bash
# task 256 DIAGNOSTIC launch (-suncachediag 1): normal kernels, poses walk_near + cliff1 + forest_eye, still arms FULL + startsun_off
# (noon); per cache-ON still: GPU word check vs CPU lines, lookup check vs exact rays, cold-rebuild and clock-running counters.
cd "$(dirname "$0")/../.."
set -uo pipefail
D=Logs/overnight/256
source tools/play-flags.sh
source tools/unity-lock.sh
unity_lock_acquire
trap 'unity_lock_release' EXIT
echo "start $(date +%T)"
if [ "${SKIP_BUILD:-0}" != "1" ]; then
  BUILD_ONLY=1 ./run-cost-split.sh > "$D/build_diag.out" 2>&1
  tail -1 "$D/build_diag.out" | grep -q DONE || { echo "BUILD FAILED"; tail -5 "$D/build_diag.out"; exit 2; }
  echo "build end $(date +%T)"
fi
COMMON="$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 40 -startsun 16 -suncache 1 -costpaths cliff"
COMMON="$COMMON -costfixed forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0"
COMMON="$COMMON -costarms none -costtimedpaths none -coststillarms startsun_off -coststillraw -suncachediag 1"
echo "launch start $(date +%T)"
SKIP_BUILD=1 EXTRA="$COMMON ${MORE:-}" ./run-cost-split.sh > "$D/launch_diag.out" 2>&1 < /dev/null
r=$(sed -n 's/^report: \([^ ]*\) .*/\1/p' "$D/launch_diag.out"); cp "$r" "$D/costsplit_diag.txt" 2>/dev/null
echo "launch end $(date +%T) report $r"
echo ALLDONE
