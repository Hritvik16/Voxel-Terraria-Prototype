#!/bin/bash
# task 264: the timed ABBA for the cached sun shadow (AMENDMENT_8_18 sec. 6, "the one timed check").
# Build (dev kernels: the [raystats]/[hist] counters), ONE warm-up (discarded), then 4 launches = the budget check's
# poses, each with -suncache 1 (FULL = cache ON) and the OFF arms (_sc0 / suncache_off) inside the SAME launch, each arm
# bracketed by FULL runs (F X X F) and suncache_off at both ends (A B ... B A). Idle watch + one rerun when input hit a
# timed path, copied from tools/overnight/run-budget-check.sh (which is not used: it would reset BUDGET_COUNT).
cd "$(dirname "$0")/../../.."
set -uo pipefail
D=Logs/overnight/264
mkdir -p "$D"
source tools/play-flags.sh
source tools/unity-lock.sh
unity_lock_acquire
HID=Logs/budget/hididle
[ -x "$HID" ] || cc -O -o "$HID" tools/overnight/hididle.c -framework ApplicationServices || { echo "hididle build failed"; exit 2; }
DATA="$HOME/Library/Application Support/DefaultCompany/Voxel Terraria 1 Byte BrickMap"
touch "$D/.watch"
( while true; do
    R=$(find "$DATA/UpscalerClips" -mindepth 1 -maxdepth 1 -type d -newer "$D/.watch" 2>/dev/null | sort | tail -n 1); P=0
    [ -n "$R" ] && [ -f "$R/costsplit.txt" ] && P=$(grep -c '^== ' "$R/costsplit.txt")
    echo "$(date +%s) $("$HID") $P"; sleep 5
  done ) > "$D/idlewatch.txt" 2>&1 &
WPID=$!
trap 'kill $WPID 2>/dev/null; unity_lock_release' EXIT
echo "start $(date +%T)"
if [ "${SKIP_BUILD:-0}" != "1" ]; then
  DEV_KERNELS=1 BUILD_ONLY=1 ./run-cost-split.sh > "$D/build.out" 2>&1
  tail -1 "$D/build.out" | grep -q DONE || { echo "BUILD FAILED"; tail -5 "$D/build.out"; exit 2; }
  echo "build end $(date +%T)"
fi
if [ "${SKIPWARM:-0}" != "1" ]; then
  echo "warm-up start $(date +%T)"
  MODE=stream MOTION=walk ./run-tg2world.sh > "$D/warmup.out" 2>&1
  echo "warm-up end $(date +%T)  $(grep '^log:' "$D/warmup.out")"
fi
COMMON="$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 60 -suncache 1 -raystats 1 -rsnoident 1"
FOREST="forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0"
JUNGLE="jungle_eye|5772.8,530.4,5001.2|5772.8,535.3,4979.2"
launch() {   # tag flags timed
  local tag="$1" x="$2" timed="$3" s e r
  touch "$D/.watch"; s=$(date +%s); echo "$tag start $(date +%T)"
  SKIP_BUILD=1 EXTRA="$x" ./run-cost-split.sh > "$D/launch_$tag.out" 2>&1 < /dev/null
  e=$(date +%s); echo "$tag end $(date +%T) ($(( (e - s) / 60 )) min)"
  r=$(sed -n 's/^report: \([^ ]*\) .*/\1/p' "$D/launch_$tag.out")
  LOG="$D/costsplit_$tag.txt"; cp "$r" "$LOG" 2>/dev/null || { echo "no report from $tag:"; tail -5 "$D/launch_$tag.out"; return 1; }
  sed -n 's/^report: [^ ]* *data: \(.*\)$/\1/p' "$D/launch_$tag.out" > "$D/data_$tag.txt"
  local names; names=$(grep '^== ' "$LOG" | sed 's/^== \([^:]*\):.*/\1/' | tr '\n' ' ')
  awk -v a=$((s + 30)) -v b=$((e - 30)) -v names="$names" -v tim="$timed" '
    BEGIN { n = split(names, nm, " ") }
    $2 ~ /^[0-9]+$/ { t = $1 - $2; if (t > a && t < b && !(t in seen)) { seen[t] = 1; p = ($3 > 0 && $3 <= n) ? nm[$3] : "loading"; c[p]++ } }
    END { for (p in c) print p, c[p], (index(" " tim " ", " " p " ") ? "counts" : "untimed") }' "$D/idlewatch.txt" > "$D/input_$tag.txt"
  DIRTY=""
  grep -q ' counts$' "$D/input_$tag.txt" && DIRTY="input during a timed path: $(tr '\n' ';' < "$D/input_$tag.txt")"
  grep -q 'NOTE: owner paused during this run' "$LOG" && DIRTY="${DIRTY:+$DIRTY; }owner paused"
  [ -n "$DIRTY" ] && echo "  $tag dirty: $DIRTY"
  return 0
}
run_clean() { launch "$1" "$2" "$3"; if [ -n "$DIRTY" ]; then echo "  $1 dirty -> once more"; launch "$1_rerun" "$2" "$3"; fi; }
ONLY="${ONLY:-walk forest jungle night}"
for L in $ONLY; do case $L in
  walk)   run_clean walk "$COMMON -startsun 16 -costtimedpaths walk_near -costarms suncache_off,sun_off,sun_off_sc0,skyfill0,skyfill0_sc0,clock,clock_sc0,clock_sc0,clock,suncache_off" walk_near;;
  forest) run_clean forest "$COMMON -startsun 16 -costfixed $FOREST -costtimedpaths forest_eye -costarms suncache_off,sun_off,sun_off_sc0,skyfill0,skyfill0_sc0,startsun_off,startsun_off_sc0,startsun_off_sc0,startsun_off,clock,clock_sc0,clock_sc0,clock,suncache_off" forest_eye;;
  jungle) run_clean jungle "$COMMON -startsun 0 -costfixed $JUNGLE -costtimedpaths jungle_eye -costarms suncache_off,sun_off,sun_off_sc0,skyfill0,skyfill0_sc0,clock,clock_sc0,suncache_off" jungle_eye;;
  night)  run_clean night "$COMMON -costpaths torch -costarms tf_on,tf_on_sc0,tl_none,skyfill0,skyfill0_sc0,tf_on_sc0,tf_on" torch_camp;;
esac; done
echo "ALLDONE $(date +%T)"
