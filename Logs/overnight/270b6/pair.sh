#!/bin/bash
# Task 270b6 old/new pair: OLD = the task's Assets files at the commit before it, NEW = HEAD. One build + one fluid-probe
# launch each: tg2 world, play's flags (run 2; run 1 lacked -farshade 1, so the cache never drew), sun cache ON, sun at 16 deg, water pour (+ lava at 6 s), settle <= 45 s, -memledger.
cd "/Users/hritvikjv/Desktop/Personal Projects/Unity/Voxel Terraria 1 Byte BrickMap"
source tools/play-flags.sh
PL="$HOME/Library/Logs/DefaultCompany/Voxel Terraria 1 Byte BrickMap/Player.log"
O=Logs/overnight/270b6
NEW=$(git rev-parse HEAD); OLD=28535fd   # the commit before task 270b6
FILES=$(git diff --name-only $OLD $NEW -- Assets | grep -v '\.meta$')
ADDED=$(git diff --name-only --diff-filter=A $OLD $NEW -- Assets)
for n in old new; do
  if [ $n = old ]; then
    git checkout $OLD -- $(git diff --name-only --diff-filter=M $OLD $NEW -- Assets)
    for f in $ADDED; do mv "$f" "/tmp/270b6_$(basename $f)"; done
  else
    git checkout $NEW -- Assets
  fi
  echo "=== $n $(date +%T) $(git diff --stat $NEW -- Assets | tail -1)"
  BUILD=1 MODE=fluidprobe EXTRA="$PLAY_SETTINGS_FLAGS -suncache 1 -startsun 16 -fluidsettle 45 -memledger" ./run-tg2world.sh > $O/probe_$n.out 2>&1 < /dev/null
  cp "$PL" $O/player_$n.log
  grep -h "build OK\|BUILD FAIL\|error CS" $O/probe_$n.out | head -3
  R=$(grep -h "shots:" $O/probe_$n.out | tail -1 | sed "s/^shots: //"); echo "dir: $R"
  mkdir -p Screenshots/270b6/$n; cp "$R"/*.png "$R"/*.txt Screenshots/270b6/$n/ 2>/dev/null
done
git checkout $NEW -- Assets
git status --short -- Assets | head
echo "ALLDONE"
