#!/bin/bash
# task 256 driver: build (ALL kernels: the -raystats counters live in the *Diag kernels), then ONE stills-only launch (no timing:
# -costarms none -costtimedpaths none). Poses walk_near (+ its far hill = 228's walk_far_hill), cliff1, forest_eye, jungle_eye;
# still arms = FULL (cache ON, 16 deg) + suncache_off + startsun_off (noon ON) + startsun_off_sc0 (noon OFF); raw stills for diffs;
# then -suncachedemo 1 (near dapples 50 deg ON/OFF, the 3-leaf edit demo at forest_eye).
cd "$(dirname "$0")/../.."
set -uo pipefail
D=Logs/overnight/256
mkdir -p "$D"
source tools/play-flags.sh
source tools/unity-lock.sh
unity_lock_acquire
trap 'unity_lock_release' EXIT
echo "start $(date +%T)"
if [ "${SKIP_BUILD:-0}" != "1" ]; then
  DEV_KERNELS=1 BUILD_ONLY=1 ./run-cost-split.sh > "$D/build.out" 2>&1
  tail -1 "$D/build.out" | grep -q DONE || { echo "BUILD FAILED"; tail -5 "$D/build.out"; exit 2; }
  echo "build end $(date +%T)"
fi
COMMON="$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 40 -startsun 16 -suncache 1 -costpaths cliff"
COMMON="$COMMON -costfixed forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0;jungle_eye|5772.8,530.4,5001.2|5772.8,535.3,4979.2"
COMMON="$COMMON -costarms none -costtimedpaths none -coststillarms suncache_off,startsun_off,startsun_off_sc0 -coststillraw -raystats 1 -rsnoident 1 -suncachedemo 1 -suncachediag 1"
echo "launch start $(date +%T)"
SKIP_BUILD=1 EXTRA="$COMMON ${MORE:-}" ./run-cost-split.sh > "$D/launch.out" 2>&1 < /dev/null
r=$(sed -n 's/^report: \([^ ]*\) .*/\1/p' "$D/launch.out"); cp "$r" "$D/costsplit.txt" 2>/dev/null
echo "$(sed -n 's/^report: [^ ]* *data: \(.*\)$/\1/p' "$D/launch.out")" > "$D/data.txt"
echo "launch end $(date +%T) report $r"
echo ALLDONE
