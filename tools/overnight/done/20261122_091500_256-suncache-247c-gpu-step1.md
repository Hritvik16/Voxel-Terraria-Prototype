# 256-suncache-247c-gpu-step1
Model: opus
Requires: 257-plan-jitter-proof-reuse
Approval: OWNER 2026-11-21, Q-252b answer (b) "go to 247c" (Queue decisions doc). Spec: `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` sec. 6, the
247c outline, with sec. 1.3a's near zone (task 251) and task 249's two twin fixes (1/8-voxel line offset; build each slot with the sun
2 periods ahead). Everything behind `-suncache 1`, OFF by default: play does not change.
Not a timing task: no frame-time arms (PREAMBLE rule 10). It is HEAVY (a new pass): the supervisor queues the budget check after it.

## Context (from 252b, `tools/overnight/blocked/252b-suncache-kill-timing.HANDOFF.md`)
forest_eye 16 deg: the sun step costs 64-70 ms of a ~140 ms frame. 252b's lower-bound arm (contact ray only) cost 16.4 ms over sun_off; the
upper-bound near arm ~27 ms. Expected with the real rule (near legs only where the cache says shade, reused 1 in 4): ~18-20 ms lookup, so
~30-40 ms saved -- BEFORE the build cost, which nobody has measured. 57 % of the remaining sun steps are task 80's shell-hit ray (247d
replaces that later; NOT in this task).

## Do (247c as written in 8.18 sec. 6)
1. `CSSunCacheBuild` + `SunCache` (C#: slots, anchors, demand tiles, dirty boxes from `TerrainClipmap`, line budget). Maps N0-N3 + F.
2. Lookup in the far-shading primary kernels (uniform branch; the old path stays the OFF twin) and in `CSSkyFillTrace`'s bounce leg (no near leg).
3. Near zone (sec. 1.3a) in the primary kernels: `-suncachenear 0|1` (default 1 under `-suncache 1`), `-suncachenearreuse 1|4` (default 4 =
   legs on the keyed `-tshadow` history + near-edit invalidation; allocate that history ONLY when reuse is on).
4. Tests: shader pins; twin test of the shader's answers against `SunCacheReference` (C4b's rows included). Own tests while iterating, the
   fast suite once at the end.
5. Capture-only cost arm `suncache_off` (`-costarms`), as rule 12 requires for a new pass.

## Proof (ONE launch, <= 10 min, PREAMBLE rule 3)
- Stills OFF / ON / diff: forest_eye 16 deg + noon, walk_near 16 deg, jungle_eye noon, cliff1, walk_far_hill (228's pose).
- Near-dapple close-up: forest floor < 10 m, sun 45-60 deg, ON vs OFF (the dapples must stay sharp: 251's 100 % rule).
- Edit demo: cut 3 leaf voxels in view; stills at frame +0 / +1 / +8 (no stale shadow past the staleness bound).
- **Build cost (owner asked for it with (b))**, as counters, not timing: build lines per frame (mean / max), steps per line per map, dirty lines
  after the edit, line-budget hits; next to `-raystats` sun steps and rays ON vs OFF (rule 12 P5) and the near-leg counters (legs/frame,
  steps/leg, capped share). Write an est. build ms from the steps ratio, labelled est. The timed answer comes from the budget check after it.
- Memory (rule 11): process peak, GPU body pool peak + refusals, CPU pool + valve, ON vs OFF; the cache's own GPU bytes. Budget: refusals not
  up, peak +50 MB (default) -- if the maps need more, say how much and why, STOP_FOR_OWNER rather than ship it over.
- Pass card (rule 12 P2), slice (rule 14), `HEAVY` in HANDOFF.

## Stop for the owner if
- the ON stills show a visible look change other than far-shadow softening named in 8.18 (false shadows, light leaks, flicker), or
- any twin test fails and the fix would change the spec.

## For the doc
OFF / ON / diff at forest_eye 16 deg (one sheet), the near-dapple close-up, sun steps and rays ON vs OFF, build lines/steps, memory ON vs OFF.
