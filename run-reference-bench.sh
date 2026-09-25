#!/bin/bash
# run-reference-bench.sh -- the three-way comparison hook
# (VoxelTerraria_compare/docs/REFERENCE_BENCH_SPEC.md). Builds the Playground
# player, then runs either mode with the spec's settings. Takes the build lock.
#
#   ./run-reference-bench.sh build                     build only
#   ./run-reference-bench.sh scenarios <shotdir> [tag] [extra args]
#   ./run-reference-bench.sh bench     <shotdir>        [extra args]
#   ./run-reference-bench.sh smoke                      build + a SHORT run of both (verification only)
set -uo pipefail
UNITY_BIN="/Applications/6000.3.10f1/Unity.app/Contents/MacOS/Unity"
APP="$(pwd)/Builds/Playground.app"
DATA="$HOME/Library/Application Support/DefaultCompany/Voxel Terraria 1 Byte BrickMap"
COMMON=(-worldseed 1337 -sizeclass 0 -screen-fullscreen 1 -screen-width 960 -screen-height 540 -cleardeltas)
mkdir -p Logs
source tools/unity-lock.sh
unity_lock_acquire

build () {
  rm -rf "$APP"
  "$UNITY_BIN" -batchmode -quit -nographics -projectPath "$(pwd)" \
    -executeMethod Phase5aSceneBuilder.GeneratePlayground -logFile Logs/refbench_scene.log
  "$UNITY_BIN" -batchmode -quit -projectPath "$(pwd)" \
    -executeMethod CommandLineBuild.BuildPlaygroundStandalone -logFile Logs/refbench_build.log
  if grep -q "Shader error" Logs/refbench_build.log; then echo "SHADER ERROR:"; grep "Shader error" Logs/refbench_build.log; exit 1; fi
  [ -d "$APP" ] || { echo "BUILD FAILED"; tail -n 40 Logs/refbench_build.log; exit 1; }
  echo "built $APP"
}

case "${1:-}" in
  build) build ;;
  scenarios)
    shift; OUT="$1"; TAG="${2:-ref}"; shift; [ $# -gt 0 ] && shift
    caffeinate -dims open -n -W "$APP" --args "${COMMON[@]}" -comparescenarios -shotdir "$OUT" -tag "$TAG" "$@" ;;
  bench)
    shift; OUT="$1"; shift
    caffeinate -dims open -n -W "$APP" --args "${COMMON[@]}" -playgroundbench -shotdir "$OUT" "$@" ;;
  smoke)
    build
    OUT="$(pwd)/Logs/refbench_smoke_$(date +%Y%m%d_%H%M%S)"; mkdir -p "$OUT"
    caffeinate -dims open -n -W "$APP" --args "${COMMON[@]}" -comparescenarios -shotdir "$OUT" -tag smoke \
      -warmup 15 -settle 2 -scendur 3
    caffeinate -dims open -n -W "$APP" --args "${COMMON[@]}" -playgroundbench -shotdir "$OUT"
    echo "smoke output: $OUT"; ls -R "$OUT" | head -40 ;;
  *) sed -n 2,11p "$0"; exit 1 ;;
esac
