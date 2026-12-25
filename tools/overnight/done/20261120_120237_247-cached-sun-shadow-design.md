# 247-cached-sun-shadow-design

Model: opus

Approval: owner, 2026-11-20, chose "change how sunlight is computed, keep the leaves" over "chunky solid leaf clumps": "1 looks better than 2 as 2
doesnt account for the player messing with the leaves potentially". This is `PERF_SLICE_BUDGETS.md` sec. 7 alternative (a): a sun-space shadow map of
the near window, built by compute from the CPU-written mirror, refreshed in slices (guess there: forest sun 54.7 ms -> 3-8 ms). PLAN ONLY: no engine
code, no timing arms (the owner uses the Mac all day). It changes the render architecture, so the output is a DRAFT amendment for the owner to adopt.

Goal: `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` (DRAFT, NOT ADOPTED) -- a design precise enough that the next task can build a prototype behind a switch.

Read first: `ARCHITECTURE_v8.6.md` §6 (lighting, §6.5 shadow rungs), amendments 8.12, 8.14 (shells), 8.17 (render steps), `PERF_SLICE_BUDGETS.md`
sec. 6-7, `PLAN_PATH_TO_33MS.md`, KNOWN_ISSUES entries on temporal shadow reuse ("shadow dots", task 56) and the 228/232 coarse-sun failures (228's
triangle field on slopes is the trap to avoid), 244's ray-step tables, and task 246's `WORLD_FILL_BUDGET.md` if it is committed by then.

Must answer, with sections cited:
1. Representation: what the cache stores (first-hit depth along the sun, or a visibility bit/volume per voxel or brick), cascades vs one map,
   resolution near the camera (the leaf dapples must survive near the player: say at what distance shadows soften and by how much), shells and far band.
2. Build: compute from the mirror (the CPU stays the sole terrain writer; the cache is derived GPU state like the mirror), cost of a full build, how
   it is refreshed in slices as the sun moves, and how a voxel edit (player cutting leaves, digging, building) updates only the affected region the
   same or next frame -- the owner's reason for choosing this design. Fluids and torches: what changes, what does not.
3. Lookup: what replaces `TraceShadowRay`'s sun leg for the camera ray, the sky fill's sun leg and the bounce's sun ray; what stays traced
   (e.g. a short contact ray for the last few voxels so small detail still self-shadows). Precision traps: acne, peter-panning, the 228 triangle field
   on steep slopes, the camera moving between slices, teleports.
4. Budget (estimates, labelled as guesses): ms per frame steady and while the sun moves, ms per edit, MB GPU, against tier A's slices (rule 14).
   What it saves at forest_eye 16 deg / noon, walk_near, jungle, torch night, using 244's step counts.
5. Look: what changes vs today (state it per pose). Which owner give-up items (long low-sun shadows, bounce sun ray at low sun) this makes
   unnecessary.
6. Prototype plan: 2-4 queue-ready task outlines in order (each behind a switch, OFF by default, with its proof: pictures OFF/ON/diff at the
   standard poses, an edit test, memory per rule 11, a pass card per rule 12), and the one timed check that would confirm the saving (for an idle Mac).
7. Risks and the cheapest early test that would kill the idea if it is wrong.
Rules: no engine code. Commit the draft. `## For the doc`: a plain-words summary (one screen), the budget table, a simple diagram if it helps, and the
question "adopt amendment 8.18 and build the prototype?" with a recommendation.
