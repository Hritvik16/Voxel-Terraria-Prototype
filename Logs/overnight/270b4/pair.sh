#!/bin/bash
# Task 270b4 old/new pair: OLD = the 17 Assets files at b2d426c, NEW = HEAD (9a67bde). One build + one launch each,
# forest_eye + jungle_eye (PERF_BUDGET.json pinned poses), -mirrorprobe 1 for [mem]/[refused]/[mirror gpuview].
cd "/Users/hritvikjv/Desktop/Personal Projects/Unity/Voxel Terraria 1 Byte BrickMap"
PL="$HOME/Library/Logs/DefaultCompany/Voxel Terraria 1 Byte BrickMap/Player.log"
O=Logs/overnight/270b4
P="forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0;jungle_eye|5772.8,530.4,5001.2|5772.8,535.3,4979.2"
FILES=$(git diff --name-only b2d426c 9a67bde -- Assets)
for n in old new; do
  if [ $n = old ]; then git checkout b2d426c -- $FILES; else git checkout 9a67bde -- $FILES; fi
  echo "=== $n $(date +%T) $(git diff --stat 9a67bde -- Assets | tail -1)"
  SKIP_BUILD=0 PRESETS=high EXTRA="-worldsurvey 1 -mapversion 4 -wsarms native_sf0 -lookwait 45 -wsposes fixed -wsfixed $P -mirrorprobe 1" ./run-look-review.sh > $O/look_$n.out 2>&1 < /dev/null
  cp "$PL" $O/player_$n.log
  grep -h "build OK\|BUILD FAIL\|BUILD ERROR\|error CS" $O/look_$n.out | head -3
  R=$(grep -h "shots:" $O/look_$n.out | tail -1 | sed "s/^shots: //"); echo "dir: $R"
  mkdir -p Screenshots/270b4/$n; cp "$R"/*.png "$R"/lookreview.txt Screenshots/270b4/$n/ 2>/dev/null
done
git checkout 9a67bde -- $FILES
git status --short -- Assets | head
echo "ALLDONE"
