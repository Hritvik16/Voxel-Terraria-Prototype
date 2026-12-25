#!/bin/bash
# Task 271b: -roads 0 vs -roads 1, seed 42, midday (sun behind the camera: poses look -z), 4 poses from RoadTests.Poses_Seed42_Report.
cd "/Users/hritvikjv/Desktop/Personal Projects/Unity/Voxel Terraria 1 Byte BrickMap"
PL="$HOME/Library/Logs/DefaultCompany/Voxel Terraria 1 Byte BrickMap/Player.log"
O=Logs/overnight/271b
P="path_forest|1897.4,515.1,5057.0|1918.2,515.5,5023.0;path_ford|3167.4,653.8,3128.0|3168.0,652.5,3098.0;town_entry|2757.4,635.6,3350.5|2724.0,636.7,3268.0;town_overhead|2724.0,733.7,3368.0|2724.0,633.7,3268.0"
SB=${SB:-0}
mkdir -p Screenshots/271b
run() {  # name flags
  echo "=== $1  $(date +%T)"
  SKIP_BUILD=$SB PRESETS=high EXTRA="-worldseed 42 -worldsurvey 1 -mapversion 4 -wsarms native -lookwait 60 -wsposes fixed -wsfixed $P -tod 12 $2" ./run-look-review.sh > $O/look_$1.out 2>&1
  SB=1
  cp "$PL" $O/player_$1.log
  grep -h 'BUILD\|build OK\|shots:' $O/look_$1.out | tail -3
  R=$(grep -h "shots:" $O/look_$1.out | tail -1 | sed "s/^shots: //"); echo "dir: $R"
  for f in "$R"/ws_fixed_*_native.png; do n=$(basename "$f" _native.png); n=${n#ws_fixed_}; cp "$f" "Screenshots/271b/${n}_$1.png"; done
  cp "$R/lookreview.txt" "Screenshots/271b/lookreview_$1.txt"
  grep -h "\[Towns\]\|\[Roads\]\|POOL FULL" $O/player_$1.log | cut -c1-400 | head -4
  grep -h "WSPOSE\|\[shells\]\|\[pools\]\|\[mem\]\|missing" "$R/lookreview.txt" | cut -c1-400
}
run off "-roads 0"
run on "-roads 1"
echo "=== ALL DONE $(date +%T)"
