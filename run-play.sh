#!/bin/bash
# run-play.sh -- hop into the NEWEST world and play it like a player sees it.
#   ./run-play.sh            the tg2 island on map v4 (surface rebuild B1+) + the far band
#   MAPV=3 ./run-play.sh     the old generator (map v3), for comparison
#   BUILD=1 ./run-play.sh    rebuild the Playground first (scene + release player)
#   KEEP=1 ./run-play.sh     keep your edits, Survival inventory (player.json) and where you stood (player_pose.json) from
#                            the last session (default: fresh world at the play start, the best easy area, task 93c1;
#                            v3 and v4 share one delta folder, so edits would cross over)
#   PLAYTEST=1 ./run-play.sh  start at the TEST YARD beside the start with the Playtest menu (F7) open once (task 267;
#                            -playtest); F7 in any play session opens it: go-to stations, the yard, god mode, clock
#   SHOT=60 ./run-play.sh    one screenshot 60 s after startup (-playshot; path printed at exit)
#                            (EXTRA="-playshotquit" quits after it; EXTRA="-worldseed 7" another tg2 island, own folder)
#   EXTRA="-upscaler fsr1 -renderrows 540" ...   extra player flags (e.g. -detailspeed 1)
# Upscaler (task 52, owner Q38 (a)): play STARTS WITH FSR 3 DYNAMIC -- 1080p output from
# 540-720 internal rows chosen on frame time, as `-upscaler fsr3 -renderrows dyn`. Override
# with EXTRA="-upscaler none|taa|fsr1|stp|fsr3 -renderrows 540|720|dyn"; EXTRA="-renderpreset
# quality" (or -taa 1 / -checker 1) gives the old preset path. F3 leaves the upscaler for
# the presets (restart to get it back). The F1 HUD and the strip show "UPSCALE fsr3 dyn <rows>".
# Settings menu (task 58): F6 in play -- shadows, roof skip, upscaler, rows, shadow edges, perf
# overlay, minimap; live, saved to PlaySettings.json (beside PlayerConfig.json) and applied at the next
# start. Roof skip (exact sun shadows) is OFF by default: task 59 measured it slower on tg2.
# -upscaler / -renderrows / -shadowlevel / -roofskip 0|1 in EXTRA override the file PER FIELD for that
# run (so -renderrows 720 alone keeps the saved upscaler). Rigs never read the file.
# LOD shells (task 93c, owner Q63 (a)): play STARTS WITH THE SHELLS ON (3 shell workers), F6 "LOD shells"
# (applies at the next start); EXTRA="-shells 0" turns them off for one run, -shellworkers N sets the workers.
# Sun shadow cache (task 269, owner Q-264 (a)): play starts with the sun cache ON (task 256); F6 "Sun shadow
# cache" switches it live; EXTRA="-suncache 0" = old (a shadow ray per pixel) for one run.
# Start pose (task 32d): the fluid arena's basin can be a lake bed (v4) or the pose can
# sit inside a hill (v3), so a tg2 session stands on the nearest dry column instead;
# the Player.log "[Playground] start pose" lines say where, and what the eye is in.
# Start view (task 33b): -startview also sets the clock to noon (the M key) and levels
# the camera (yaw kept); the clock runs on from there. Only this script passes it.
# Day length (task 33b, owner Q28 (b)): -daylength 1200, a 20-minute day; rigs and
# capture runs keep LightingConfig's 120 s (the player ignores the flag in them).
# UI (task 268): the play screen shows only crosshair, hotbar, minimap, bars while not full and one message
# area; everything else is behind F1. EXTRA="-hudlegacy 1" = the old UI (kept for one release).
# Interactive: no capture flags, so Playground applies the interactive render
# preset (RenderPreset.Default) and then FSR 3 dyn, exactly as a player session would. Holds the
# shared Unity lock while the player is open (like run-demo.sh).
set -uo pipefail
UNITY_BIN="/Applications/6000.3.10f1/Unity.app/Contents/MacOS/Unity"
APP="Builds/Playground.app"
INFO="$APP.buildinfo.txt"
MAPV="${MAPV:-4}"
source tools/unity-lock.sh
unity_lock_acquire
mkdir -p Logs

if [ "${BUILD:-0}" = "1" ]; then
  echo "building the Playground (Logs/play_scene.log, Logs/play_build.log) ..."
  rm -rf "$APP"
  "$UNITY_BIN" -batchmode -quit -nographics -projectPath "$(pwd)" -executeMethod Phase5aSceneBuilder.GeneratePlayground -logFile Logs/play_scene.log
  "$UNITY_BIN" -batchmode -quit -projectPath "$(pwd)" -executeMethod CommandLineBuild.BuildPlaygroundStandalone -logFile Logs/play_build.log
  if grep -q "error CS" Logs/play_scene.log Logs/play_build.log; then grep -h "error CS" Logs/play_*.log | sort -u; exit 1; fi
  if grep -q "Shader error" Logs/play_build.log; then grep "Shader error" Logs/play_build.log; exit 1; fi
  [ -d "$APP" ] || { echo "BUILD FAILED (see Logs/play_build.log)"; exit 1; }
  echo "build OK"
fi
[ -d "$APP" ] || { echo "no $APP -- run BUILD=1 ./run-play.sh"; exit 1; }

# Provenance (BuildStamp.cs writes $INFO beside the bundle).
if [ -f "$INFO" ]; then
  BC=$(awk '$1=="commit"{print $2}' "$INFO")
  BDIRTY=$(grep -q '^commit.*(DIRTY)' "$INFO" && echo "DIRTY (uncommitted edits were built in)" || echo "clean")
  BDATE=$(awk '$1=="built"{print $2, $3}' "$INFO")
  echo "build: commit $BC, built $BDATE, $BDIRTY"
  HEAD=$(git rev-parse --short HEAD)
  if [ -n "$BC" ] && ! git merge-base --is-ancestor "$HEAD" "$BC" 2>/dev/null; then
    if git merge-base --is-ancestor "$BC" "$HEAD" 2>/dev/null; then
      N=$(git rev-list --count "$BC..$HEAD")
      CODE=$(git rev-list --count "$BC..$HEAD" -- Assets Packages ProjectSettings)
      echo "WARNING: build is $N commit(s) older than the branch tip $HEAD ($CODE touch Assets/Packages/ProjectSettings) -- BUILD=1 to rebuild"
    else
      echo "WARNING: build commit $BC is not on this branch's history (tip $HEAD) -- BUILD=1 to rebuild"
    fi
  fi
else
  echo "WARNING: no $INFO -- build provenance unknown; BUILD=1 to rebuild"
fi

cat <<KEYS
world: -world tg2 -mapversion $MAPV (far band always on in tg2), far shadows on
keys (F2 in play shows the same list, from Assets/CoreEngine/Gameplay/KeyTable.cs):
  click         capture the mouse (first click only captures)   Esc  release it
  Tab           walk <-> fly      R back to the start (best easy area; task 93c1)    F go to the fluid arena (fly)
  WASD          move; walk: Space jump; fly: E up, Q down, Left Shift fast (E/Q: Survival keys in walk)
  walk moves    Space in the air: double jump   Left Shift: dash (0.8 s cooldown bar above the hotbar)
                in water: WASD swims where you look, Space up / jump out at the surface, Left Ctrl down
                walk into a wall 0.9 m+ (or ground over 60 deg) and keep W held: climb (W up, A/D sideways,
                Left Ctrl down, release W or Space to drop; stamina bar, refills on a 0.6 m ledge;
                sand/snow and ice/glass climb slower); slopes over 30 deg slide you down: Space to scramble
                after the double jump keep Space HELD: glide (10 m/s forward, 2 m/s down; the mouse steers,
                S brakes, A/D drift, let go of Space to drop) -- jump off a summit
  grapple       F (or middle mouse) in walk: hook the solid under the crosshair within 25 m (a ring on the
                crosshair = in range); HOLD F to reel in (12 m/s, stops at the wall), let go in the air to
                swing (WASD pumps), Space lets go (and still jumps), F again re-aims (task 100)
  SURVIVAL (default; F6 Game mode or -gamemode creative switches):
  mouse L / R   dig into the inventory (held) / place a cube of the held block (cyan box)
  wheel or 1-9  hotbar slot    Q cube size 0.1/0.2/0.4/0.8 m    E inventory (click two slots to swap)
  CREATIVE: mouse L / R dig / place the held brush (held), wheel or 1-9 pick brush
  Z / X         dig tool smaller / larger
  V vent here (pours the held fluid or sand)   0 stop vents   B bomb   G chaos burst   T shoot
  F1 dev overlay: off (default) -> one line (fps, ms, position, biome) -> full   F2 controls   F3 render preset quality/balanced/performance (leaves the FSR 3 default)
  F4 TAA on/off, preset path only (also hides/shows the minimap -- both listen to F4)
  F5 voxel detail radius at speed on/off
  F6 SETTINGS menu: game mode + graphics (saved; Esc or F6 closes)
  F7 PLAYTEST menu: go to any feature (town, forest, river ford, waterfall, lake, sea, summit, cliff, cave, ore,
                lava / odd / quicksand ponds), the test yard, god mode, give all, clock, live switches (task 267)
  C far band on/off   I far band view (beauty -> bands -> far step heat)
  O dev map (whole island + underground slice; Esc/O closes)
  N golden hour  M noon  L midnight  P pause clock  , / . scrub time
  J shadow quality 0-3   K hard/soft shadows   U look Brickmap/Phase 7
  [ / ] light preset   Y lighting view (sun vis -> shadow heat)
KEYS

DELTA="-cleardeltas"; [ "${KEEP:-0}" = "1" ] && DELTA="-keepdeltas"
SHOTARG=""; [ -n "${SHOT:-}" ] && SHOTARG="-playshot $SHOT"
[ "${PLAYTEST:-0}" = "1" ] && SHOTARG="$SHOTARG -playtest"
# Task 145b: the world flags live in tools/play-flags.sh (shared with run-tg2world.sh MODE=playwalk). The
# PLAY_SETTINGS_FLAGS there are NOT passed here: this run reads PlaySettings.json, and flags would override it.
source tools/play-flags.sh
open -n -W "$APP" --args $PLAY_WORLD_FLAGS -startview -daylength 1200 $DELTA $SHOTARG ${EXTRA:-}
PL="$HOME/Library/Logs/DefaultCompany/Voxel Terraria 1 Byte BrickMap/Player.log"
grep -E "\[FarField\] tg2 WORLD|\[Playground\] (-playshot|start pose)|\[Phase4Bootstrapper\] (play start|-keepdeltas: (resuming|pose))" "$PL" 2>/dev/null | cut -c1-200
grep "\[UpscalerSelect\]" "$PL" 2>/dev/null | sed -n '1p;$p' | cut -c1-200   # the start and the last dyn step
