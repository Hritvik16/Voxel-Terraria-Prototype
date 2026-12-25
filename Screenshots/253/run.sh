#!/bin/bash
# Task 253 (WORLD_FILL_BUDGET sec. 5 E4): solid voxel props, COUNTS + MEMORY ONLY (rule 10: no frame-time arm is quoted).
# 250's runner: ONE dev-kernel build (run-cost-split.sh, VE_ALL_KERNELS=1), then 4 cost-split launches at 16 deg,
# -solidprops 0 / 1 / 2 / 3. Poses: walk_near (always first in a -costfixed launch), forest_eye (248's dense forest pose),
# props_close (an eye ~6 m from props near forest_eye, from Logs/TerrainGen/props253/bodies.txt: the stills).
# -raystats 1 (32-frame GPU windows), 244-250's budget settings: -quality high -renderrows 432 -shellwait 60.
cd "/Users/hritvikjv/Desktop/Personal Projects/Unity/Voxel Terraria 1 Byte BrickMap"
source tools/play-flags.sh
O=Logs/overnight/253
mkdir -p $O
COMMON="$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 60 -startsun 16"
FIX="forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0;props_close|${PROPS_CLOSE:?set PROPS_CLOSE=ex,ey,ez|ax,ay,az}"
RS="-costarms none -costtimedpaths none -raystats 1 -rsnoident 1"
if [ "${SKIP_BUILD:-0}" != "1" ]; then
  echo "build start $(date +%T)"
  BUILD_ONLY=1 ./run-cost-split.sh > $O/build.out 2>&1
  tail -2 $O/build.out
  tail -1 $O/build.out | grep -q DONE || { echo "BUILD FAILED"; exit 1; }
fi
for lv in ${LEVELS:-0 2 1 3}; do
  tag=p$lv
  [ -f $O/costsplit_$tag.txt ] && { echo "skip $tag (done)"; continue; }
  echo "launch $tag start $(date +%T)"
  SKIP_BUILD=1 EXTRA="$COMMON -solidprops $lv -costfixed $FIX $RS" ./run-cost-split.sh > $O/launch_$tag.out 2>&1 < /dev/null
  tail -2 $O/launch_$tag.out
  rep=$(grep -o 'report: [^ ]*' $O/launch_$tag.out | cut -d' ' -f2); cp "$rep" $O/costsplit_$tag.txt 2>/dev/null
  d=$(grep -o 'data: .*' $O/launch_$tag.out | cut -d' ' -f2-); echo "data_$tag: $d" >> $O/dirs.txt
  cp "$HOME/Library/Logs/DefaultCompany/Voxel Terraria 1 Byte BrickMap/Player.log" $O/player_$tag.log
  for p in forest_eye props_close; do cp "$d/stills/${p}_full_clean.png" "Screenshots/253/${p}_${tag}.png" 2>/dev/null; done
done
echo "=== ALL DONE $(date +%T)"
