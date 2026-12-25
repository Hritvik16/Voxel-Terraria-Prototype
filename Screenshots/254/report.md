# Task 254 -- does FSR 3's jitter cost the ~59 ms `ups_none` found at forest_eye 16 deg? (2026-11-21)

Capture: play's player (DEV_KERNELS=0, built 11:19 at `f1bded0`), `$PLAY_SETTINGS_FLAGS -quality high -renderrows 432 -shellwait 60
-startsun 16 -costfixed forest_eye|3366.4,532.5,4950.0|3366.4,529.7,4928.0 -costtimedpaths forest_eye -costarms fsr3_j0,ups_none,reuse16`.
WARM STEADY STATE: warm-up `MODE=stream MOTION=walk ./run-tg2world.sh` 11:19-11:23 (`Logs/tg2world_20261121_111900.txt`, discarded),
then the launch straight after, 11:23-12:07 (`Logs/costsplit_2026-11-21_112423.txt`, copy `costsplit.txt`). Owner input: 0 events in every
run (`Logs/budget/hididle` 6,230 -> 8,857 s; per-run check `python3 Screenshots/238/perrun.py Logs/overnight/254/idlewatch.txt 2026-11-21_112423`).

| arm | p50 ms | passes | saved vs bracketing FULL | noise |
|---|---|---|---|---|
| FULL | **155.6** | 158.2 / 153.9 / 155.3 / 152.3 | -- | range 5.9 |
| `fsr3_j0` (FSR 3, zero jitter) | **97.6** | 97.1 / 99.5 | **+58.5** | 4.3 |
| `ups_none` (no FSR 3) | **91.1** | 91.2 / 91.0 | **+63.5** | 1.4 |
| `reuse16` (sun reuse 1 in 16) | **147.9** | 147.2 / 149.2 | +5.9 | 3.0 |

**Decision row 1** (`fsr3_j0` saves >= ~40): the jitter alone is 58.5 of `ups_none`'s 63.5 ms; the remaining ~5 ms is the FSR 3 pass
itself (146's 5.6 at walk_near). FULL is ~18 ms above 238's 138 (same pose and flags; later code -- 253's tree/prop work -- and a 4-run
range of only 5.9 here), but every arm is bracketed by FULLs of this launch, so the savings stand.

What it does NOT say yet: WHICH temporal history the jitter breaks. Prime suspect is the keyed temporal sun reuse (238 sec. 3: keyed by
shadow-origin voxel with a 4-pixel probe; `reuse16` saving only 5.9 fits: a longer period does not help if every jittered pixel misses
its key). Sky fill's history (res 4x4) is the other candidate. The design task should confirm that first (e.g. `fsr3_j0` against
`sun_off` / `skyfill0` in one launch) before building the fix.

Stills (`Screenshots/254/stills/`, not committed): `forest_eye_full_clean` vs `forest_eye_fsr3_j0_clean` are the same picture; j0 shows
slightly harder, more stair-stepped leaf and trunk edges (no sub-pixel accumulation), no shadow or colour change.

Memory (one launch, the arm is capture-only and allocates nothing): process peak 2,521.1 MB; GPU body pool peak 245,704 / 254,400, refused 0;
CPU brick pool peak 496,183 (valve 484,500), 0 `[valve]` lines.
