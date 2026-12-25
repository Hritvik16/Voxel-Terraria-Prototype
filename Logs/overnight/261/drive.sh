#!/bin/bash
# task 261: three budget checks back to back; build + warm-up once (run 1), runs 2-3 reuse the build, chip already warm
cd "$(dirname "$0")/../../.."
echo "run1 $(date)"; tools/overnight/run-budget-check.sh; echo "run1 rc=$?"
echo "run2 $(date)"; SKIP_BUILD=1 SKIPWARM=1 tools/overnight/run-budget-check.sh; echo "run2 rc=$?"
echo "run3 $(date)"; SKIP_BUILD=1 SKIPWARM=1 tools/overnight/run-budget-check.sh; echo "run3 rc=$?"
echo "ALLDONE $(date)"
