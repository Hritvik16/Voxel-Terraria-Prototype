#!/bin/bash
# run-editmode-tests.sh
#
# Headless EditMode test run + summary, so Claude Code (or you) doesn't have
# to parse raw XML by eye every time. Run from the project root.
#
# Usage: ./run-editmode-tests.sh             FAST suite (<= 3 min): everything
#                                            except [Category("Slow")] -- every change
#        SUITE=all ./run-editmode-tests.sh   (<= 15 min target) everything except
#                                            [Category("Nightly")]: every generator /
#                                            rule test at least once -- on every
#                                            terrain-generator change
#        SUITE=nightly ./run-editmode-tests.sh  ONLY [Category("Nightly")] (~90 min):
#                                            the queue runs it once a night after the
#                                            timing tasks (task 184b's third tier: big
#                                            shell fills, long fuzzers, cost reports,
#                                            seeds 42 / 7 / 2026 of the per-seed generator
#                                            tests, 184c's serial-vs-parallel equivalence
#                                            tests; task 263: every test >= 25 s in all)
#        SUITE=everything ./run-editmode-tests.sh  all + nightly in ONE run (~105 min):
#                                            the gate before a merge to main
#        FILTER='<testFilter>' ...           only those tests (regex: escape "(42)"
#                                            as "\(42\)"); overrides SUITE
#        REPORTS=1 ...                       also the report-only tests
#                                            (TerrainGen.Tests/ReportOnly.cs)
# Tiers (task 184b): a Nightly test is ALSO Slow, so fast = !Slow, all = !Nightly,
# nightly = Nightly only (task 263), everything = no category filter.
# Exit code: 0 if every test passed, 1 otherwise (including compile failure).
# A SUITE=all run also leaves a copy in TestResults_all.xml (nightly: TestResults_nightly.xml,
# everything: TestResults_everything.xml); fast / all / nightly compare against the newest
# everything (else all + nightly) to say how many cases their tier left out.

set -uo pipefail
# Task 148: the shared one-Unity-at-a-time lock (CLAUDE.md); a no-op wait when an outer wrapper already holds it.
source tools/unity-lock.sh
unity_lock_acquire

UNITY_BIN="/Applications/6000.3.10f1/Unity.app/Contents/MacOS/Unity"
PROJECT_PATH="$(pwd)"
RESULTS_XML="TestResults.xml"
ALL_XML="TestResults_all.xml"
LOG_FILE="unity_test.log"
SUITE="${SUITE:-fast}"

case "$SUITE" in
  fast)    CATEGORY_ARGS=(-testCategory "!Slow") ;;
  all)     CATEGORY_ARGS=(-testCategory "!Nightly") ;;
  nightly) CATEGORY_ARGS=(-testCategory "Nightly") ;;   # task 263: ONLY the Nightly set
  everything) CATEGORY_ARGS=() ;;                     # task 263: all + nightly (merge-to-main gate)
  *)       echo "SUITE must be 'fast' (default), 'all', 'nightly' or 'everything', not '$SUITE'"; exit 1 ;;
esac
# FILTER=<-testFilter value>: run only those tests (overrides SUITE's category).
FILTER="${FILTER:-}"
[ -n "$FILTER" ] && CATEGORY_ARGS=(-testFilter "$FILTER")
# EXTRA = more Unity args (task 184b). The Editor already runs managed code in Release
# (EditorPrefs ScriptDebugInfoEnabled = 0); -releaseCodeOptimization measured no gain.
read -r -a EXTRA_ARGS <<< "${EXTRA:-}"

rm -f "$RESULTS_XML" "$LOG_FILE"
START=$SECONDS

# NOTE: do NOT add -quit here. With -runTests, -quit makes the editor shut down
# as soon as the initial asset refresh finishes, BEFORE the test runner starts:
# you get a clean "Exiting batchmode successfully" log, no TestResults.xml, and
# zero tests run. The test runner terminates the editor itself when it is done.
"$UNITY_BIN" \
  -batchmode -nographics \
  -projectPath "$PROJECT_PATH" \
  -runTests -testPlatform EditMode \
  ${CATEGORY_ARGS[@]+"${CATEGORY_ARGS[@]}"} \
  ${EXTRA_ARGS[@]+"${EXTRA_ARGS[@]}"} \
  -testResults "$RESULTS_XML" \
  -logFile "$LOG_FILE"

WALL=$((SECONDS - START))

if [ ! -f "$RESULTS_XML" ]; then
  echo "FAIL: no TestResults.xml produced — this is almost always a compile error,"
  echo "not a failing test. Check the tail of $LOG_FILE:"
  echo "---"
  tail -n 60 "$LOG_FILE"
  exit 1
fi

[ "$SUITE" = "all" ] && [ -z "$FILTER" ] && cp "$RESULTS_XML" "$ALL_XML"
[ "$SUITE" = "nightly" ] && [ -z "$FILTER" ] && cp "$RESULTS_XML" TestResults_nightly.xml
[ "$SUITE" = "everything" ] && [ -z "$FILTER" ] && cp "$RESULTS_XML" TestResults_everything.xml

python3 - "$RESULTS_XML" "$SUITE" "$WALL" "$ALL_XML" "$FILTER" <<'PY'
import sys, os, time, xml.etree.ElementTree as ET
xml_path, suite, wall, all_path, filt = sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4], sys.argv[5]
root = ET.parse(xml_path).getroot()
passed = failed = skipped = 0
failures = []
names = set()
for tc in root.iter('test-case'):
    names.add(tc.get('fullname'))
    r = tc.get('result')
    if r == 'Passed': passed += 1
    elif r == 'Failed':
        failed += 1
        f = tc.find('failure')
        msg = f.find('message').text.strip() if f is not None and f.find('message') is not None else ''
        failures.append(f"{tc.get('name')}: {msg.splitlines()[0] if msg else '(no message)'}")
    elif r in ('Skipped', 'Ignored'): skipped += 1

print(f"PASS {passed}  FAIL {failed}  SKIP {skipped}  suite={suite}  wall={wall // 60}m{wall % 60:02d}s")
def cases(p):
    return {tc.get('fullname') for tc in ET.parse(p).getroot().iter('test-case')}
def stamp(p):
    return time.strftime('%Y-%m-%d %H:%M', time.localtime(os.path.getmtime(p)))
# Task 263: say what this tier left out, against the newest full case list:
# TestResults_everything.xml, else TestResults_all.xml + TestResults_nightly.xml.
if not filt and suite != 'everything':
    ev, al, ni = 'TestResults_everything.xml', all_path, 'TestResults_nightly.xml'
    full, src = None, None
    if os.path.exists(ev) and (not (os.path.exists(al) and os.path.exists(ni))
                               or os.path.getmtime(ev) >= min(os.path.getmtime(al), os.path.getmtime(ni))):
        full, src = cases(ev), f"{ev} of {stamp(ev)}"
    elif os.path.exists(al) and os.path.exists(ni):
        full, src = cases(al) | cases(ni), f"{al} of {stamp(al)} + {ni} of {stamp(ni)}"
    elif suite == 'fast' and os.path.exists(al):
        full, src = cases(al), f"{al} of {stamp(al)} (no nightly list yet)"
    why = {'fast': 'Category Slow', 'all': 'Category Nightly', 'nightly': 'everything not Nightly'}[suite]
    if full is not None:
        print(f"  {suite} suite left out {len(full - names)} of {len(full)} cases ({why}; vs {src})")
    else:
        print(f"  {suite} suite: {why} left out (no full case list yet to count against; run SUITE=everything once)")
for line in failures:
    print("  FAILED:", line)

sys.exit(1 if failed > 0 else 0)
PY
