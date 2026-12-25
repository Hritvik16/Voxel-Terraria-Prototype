#!/usr/bin/env python3
"""budget_median.py -- task 261 (G-258 (C)): a budget baseline from the MEDIAN of several warm budget checks.

One launch per pose was not enough (255 vs 258: jungle_eye noon 61.2 / 75.5 / 79.9 ms, forest_eye FULL +27 ms, same code).
This takes N run-budget-check.sh output folders (each has check.txt naming the four cost-split logs it judged), builds the
same per-pose numbers budget_compare.py does for each, and per pose x number takes the MEDIAN and the SPREAD (max - min).
A number whose spread exceeds its global tolerance gets a per-pose tolerance floor = the spread (data-derived, not tuned),
written to PERF_BUDGET.json "tolerance_by_pose" (budget_compare.py's compare() uses max(global, floor)).

  python3 -I tools/overnight/budget_median.py --run Logs/budget/A --run Logs/budget/B --run Logs/budget/C
          [--budget PERF_BUDGET.json] [--rebaseline "<who approved>" --count-file tools/overnight/BUDGET_COUNT]

Prints the proposal table (old baseline, each run, median, spread, old tol, new tol, median vs old baseline) and the
budget_compare verdict of the median against the OLD baseline. A run is unusable if its check.txt says "not clean" for
anything but SKIPWARM (runs 2..N reuse run 1's warm-up: the chip is warm, they follow it with no idle gap).
"""
import argparse, datetime, json, math, os, re, statistics, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import budget_compare as bc   # noqa: E402

NUMS = ('full_p50_ms', 'full_p95_ms', 'frames_over_33ms_pct', 'full_noise_ms', 'ceiling_p50_ms', 'ceiling_noise_ms',
        'points_full_p50_ms', 'deficit')
TOL_KEY = {'full_p50_ms': 'full_p50_ms', 'full_p95_ms': 'full_p95_ms', 'ceiling_p50_ms': 'full_p50_ms'}


def run_logs(d):
    txt = open(os.path.join(d, 'check.txt')).read()
    logs = dict(re.findall(r'^(\w+)\s+log (\S+)$', txt, re.M))
    nc = re.search(r'^not clean: (.*)$', txt, re.M)
    dirt = None
    if nc:
        parts = [p for p in nc.group(1).split('; ') if not p.startswith('SKIPWARM=1')]
        dirt = '; '.join(parts) or None
    return logs, dirt


def med(vals):
    v = [x for x in vals if x is not None]
    if not v:
        return None, None
    return round(statistics.median(v), 1), round(max(v) - min(v), 1)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--run', action='append', required=True)
    ap.add_argument('--budget', default='PERF_BUDGET.json')
    ap.add_argument('--rebaseline', default=None)
    ap.add_argument('--count-file', default=None)
    ap.add_argument('--widen-memory', default=None, metavar='WHO',
                    help='task 264: write the process-peak / refusal spreads of these runs into the GLOBAL memory tolerances '
                         'where they exceed them (baseline, ms floors and BUDGET_COUNT untouched)')
    a = ap.parse_args()
    bud = json.load(open(a.budget))
    arms = bc.all_arms(bud)
    curs, srcs, dirty = [], [], []
    for d in a.run:
        logs, dirt = run_logs(d)
        if dirt:
            dirty.append('%s: %s' % (d, dirt))
        parsed = {}
        for L, p in logs.items():
            parsed[L], notes = bc.parse_costsplit(p, arms)
            if notes:
                dirty.append('%s %s: %s' % (d, L, '; '.join(notes)))
        cur, problems = bc.build_current(parsed, bud)
        if problems:
            print('PROBLEMS in %s: %s' % (d, '; '.join(problems))); return 2
        curs.append(cur); srcs += [logs[L] for L in bud['launches'] if L in logs]
    n = len(curs)
    base, tol = bud.get('baseline', {}), bud['tolerance']
    medc = {'poses': {}, 'memory': {}}
    floors, table = {}, []
    for pd in bud['poses']:
        k = pd['key']; ds = [c['poses'][k] for c in curs]; b = bc.get(base, 'poses', k) or {}
        m = {'role': pd['role'], 'step_ms': {}, 'step_noise_ms': {}}
        for f in NUMS:
            if any(f in x for x in ds):
                v, sp = med([x.get(f) for x in ds])
                m[f] = int(v) if f == 'deficit' and v is not None else v
                if f in TOL_KEY and (pd['role'] == 'worst' or f == 'full_p50_ms'):
                    t = bc.tol_of(tol[TOL_KEY[f]], b.get(f))
                    newt = sp if sp is not None and sp > t else None
                    if newt is not None and pd['role'] == 'worst':
                        floors.setdefault(k, {})[f] = sp
                    table.append((k, f, b.get(f), [x.get(f) for x in ds], v, sp, t, newt if pd['role'] == 'worst' else None))
        steps = sorted(set().union(*[x['step_ms'].keys() for x in ds]) - {'rest'})
        for s in steps:
            v, sp = med([x['step_ms'].get(s) for x in ds]); m['step_ms'][s] = v
            nv, _ = med([x['step_noise_ms'].get(s) for x in ds])
            if nv is not None:
                m['step_noise_ms'][s] = nv
            t = bc.tol_of(tol['step_delta_ms'], bc.get(b, 'step_ms', s))
            newt = sp if sp > t and pd['role'] == 'worst' else None
            if newt is not None:
                floors.setdefault(k, {}).setdefault('step_ms', {})[s] = sp
            table.append((k, 'step ' + bc.STEP_LABEL.get(s, s), bc.get(b, 'step_ms', s), [x['step_ms'].get(s) for x in ds], v, sp, t, newt))
        if pd['role'] == 'worst' and all(s in m['step_ms'] for s in ('sun_shadow', 'sky_fill', 'torch_flood')):
            m['step_ms']['rest'] = round(m['full_p50_ms'] - sum(m['step_ms'][s] for s in ('sun_shadow', 'sky_fill', 'torch_flood')), 1)
            table.append((k, 'rest (FULL - steps)', bc.get(b, 'step_ms', 'rest'), [x['step_ms'].get('rest') for x in ds],
                          m['step_ms']['rest'], med([x['step_ms'].get('rest') for x in ds])[1], None, None))
        fs = sorted(set().union(*[set(x.get('flood_state', [])) for x in ds]))
        if fs:
            m['flood_state'] = fs
        medc['poses'][k] = m
    mk = sorted(set().union(*[c['memory'].keys() for c in curs]))
    memrows = []
    for key in mk:
        v, sp = med([c['memory'].get(key) for c in curs])
        medc['memory'][key] = v if v is None or not float(v).is_integer() or 'peak_mb' in key else int(v)
        if key in ('process_peak_mb', 'gpu_refusals_max', 'gpu_refusals_walk_near', 'gpu_body_pool_peak_max', 'cpu_pool_peak_max',
                   'cpu_valve') or key.endswith('_peak_mb'):
            memrows.append((key, bc.get(base, 'memory', key), [c['memory'].get(key) for c in curs], v, sp))

    f = lambda x: '-' if x is None else ('%.1f' % x if isinstance(x, float) else '{:,}'.format(x))
    print('TASK 261: MEDIAN OF %d WARM BUDGET CHECKS -- %s' % (n, datetime.datetime.now().strftime('%Y-%m-%d %H:%M')))
    for d in a.run:
        print('  run %s' % d)
    print()
    print('PROPOSAL (ms; spread = max - min of the %d launches; new tol = spread where spread > old tol, worst-case rows only)' % n)
    print('%-17s %-20s %8s %-22s %8s %7s %7s %7s %9s  %s' % ('pose', 'number', 'old base', 'runs', 'median', 'spread', 'old tol',
                                                           'new tol', 'med-base', 'vs old tol'))
    for (k, nm, b, runs, v, sp, t, newt) in table:
        dl = None if (v is None or b is None) else v - b
        st = '' if dl is None or t is None else ('ABOVE TOL' if dl > t else 'below -tol (better)' if dl < -t else 'within')
        print('%-17s %-20s %8s %-22s %8s %7s %7s %7s %9s  %s' % (k, nm, f(b), ' / '.join(f(x) for x in runs), f(v), f(sp),
              f(t), f(newt) if newt is not None else '-', '-' if dl is None else '%+.1f' % dl, st))
    print()
    print('%-28s %10s %-32s %10s %8s' % ('memory', 'old base', 'runs', 'median', 'spread'))
    for (key, b, runs, v, sp) in memrows:
        print('%-28s %10s %-32s %10s %8s' % (key, f(b), ' / '.join(f(x) for x in runs), f(v), f(sp)))
    print()
    print('per-pose tolerance floors proposed: %s' % (json.dumps(floors) if floors else 'none'))
    print()
    print('--- budget_compare on the MEDIAN vs the OLD baseline (old tolerances) ---')
    rows = bc.compare(medc, bud)
    for (nm, v, b, d, t, ex, st, note) in rows:
        print('%-44s %9s %9s %8s %7s  %-6s  %s' % (nm, bc.fmt(v).strip(), bc.fmt(b).strip(), '-' if d is None else '%+.1f' % d,
                                                  '-' if t is None else '%.1f' % t, st, '; '.join(x for x in (ex, note) if x)))
    stt = [r[6] for r in rows]
    verdict = 'NOT CLEAN' if dirty else 'FAIL' if 'FAIL' in stt or 'MISSING' in stt else 'WARN' if 'WARN' in stt else 'PASS'
    if dirty:
        print('not clean: %s' % '; '.join(dirty))
    print('MEDIAN BUDGET %s' % verdict)
    if a.widen_memory:
        return widen_memory(a, bud, memrows, n)
    if not a.rebaseline:
        return 0
    hard_fail = any(r[6] == 'FAIL' and '(hard)' in r[0] for r in rows)
    if dirty or hard_fail:
        print('REBASELINE REFUSED: %s' % ('not clean' if dirty else 'a hard limit failed')); return 2
    old = bud.get('baseline')
    bud.setdefault('previous_baselines', []).insert(0, {'_note': 'v2 worst-case baseline (one check, task 235), replaced by task 261 median of %d' % n,
                                                        'baseline': old})
    medc['date'] = datetime.date.today().isoformat()
    medc['method'] = 'median of %d warm run-budget-check.sh runs (task 261); spread in PROPOSAL table' % n
    medc['sources'] = srcs
    medc['settings'] = bc.get(old, 'settings')
    bud['baseline'] = medc
    bud['tolerance_by_pose'] = dict(floors, _what='task 261: ms floors per pose = the spread of %d warm checks where it exceeded '
                                    'the global tolerance; compare() uses max(global, floor)' % n)
    bud['status'] = 'ACCEPTED -- baseline = median of %d checks, %s (%s)' % (n, medc['date'], a.rebaseline)
    bud.setdefault('history', []).append({'date': medc['date'], 'by': a.rebaseline,
                                          'what': 'task 261 median rebaseline of %d checks; median vs the previous baseline: %s' % (n, verdict)})
    json.dump(bud, open(a.budget, 'w'), indent=2); open(a.budget, 'a').write('\n')
    print('REBASELINED %s (%s)' % (a.budget, a.rebaseline))
    bc.set_count(a.count_file, 0, 'task 261 median rebaseline (%s)' % a.rebaseline)
    return 0


def widen_memory(a, bud, memrows, n):
    """Task 264: the memory rows' tolerances = the launch-to-launch spread of the given warm checks where the spread is
    larger (261: process peak spread 141 MB vs tol 50; refusals spread 668 vs ~407). Data-derived; the spread is rounded UP
    to a whole MB / refusal. Only the two ratchet rows that compare() judges: process_peak_mb and gpu_refusals (max)."""
    tol, base = bud['tolerance'], bud.get('baseline', {})
    sp = {k: s for (k, b, runs, v, s) in memrows}
    changed = []
    pk = sp.get('process_peak_mb')
    old_pk = bc.tol_of(tol['process_peak_mb'], bc.get(base, 'memory', 'process_peak_mb'))
    if pk is not None and pk > old_pk:
        tol['process_peak_mb'] = int(math.ceil(pk))
        changed.append('process_peak_mb %g -> %d MB (spread %.1f)' % (old_pk, tol['process_peak_mb'], pk))
    rf = sp.get('gpu_refusals_max')
    old_rf = bc.tol_of(tol['gpu_refusals'], bc.get(base, 'memory', 'gpu_refusals_max'))
    if rf is not None and rf > old_rf:
        m = re.match(r'max\(\s*[0-9.]+\s*,\s*([0-9.]+)\s*%\s*\)', str(tol['gpu_refusals']))
        pct = m.group(1) if m else '10'
        tol['gpu_refusals'] = 'max(%d, %s %%)' % (int(math.ceil(rf)), pct)
        changed.append('gpu_refusals %g -> %s (spread %g)' % (old_rf, tol['gpu_refusals'], rf))
    if not changed:
        print('WIDEN MEMORY: no spread exceeds its tolerance; nothing written'); return 0
    srcs = ', '.join(a.run)
    tol['_basis'] = tol.get('_basis', '') + (' Task 264 (%s): memory tolerances = the launch-to-launch spread of %d warm checks '
                                            '(%s): %s.' % (a.widen_memory, n, srcs, '; '.join(changed)))
    bud.setdefault('history', []).append({'date': datetime.date.today().isoformat(), 'by': a.widen_memory,
                                          'what': 'task 264: memory tolerances widened to the measured spread: ' + '; '.join(changed)})
    json.dump(bud, open(a.budget, 'w'), indent=2); open(a.budget, 'a').write('\n')
    print('WIDENED %s: %s' % (a.budget, '; '.join(changed)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
