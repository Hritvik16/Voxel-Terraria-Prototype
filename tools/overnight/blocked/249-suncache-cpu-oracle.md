# 249-suncache-cpu-oracle

Model: opus

Approval: SUPERVISOR 2026-11-20. The owner chose the cached-sun direction ("1 looks better than 2 ... player messing with the leaves"); task 247
wrote the DRAFT `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` and recommends a staged trial (owner question Q-247 still open). This is step 247a of that
trial: the correctness kill test. It is CPU reference code + EditMode tests ONLY -- nothing in play changes, no player launch, no timing, so it
runs while the owner works and is queued now so the queue is not idle. It does NOT adopt the amendment.

Do exactly "247a -- CPU twin + oracle tests" in `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` (the prototype tasks section): `SunCacheReference`
(CPU) and the 9 oracle cases against `ShadowRayReference.Trace`, the per-map error table in `Logs/overnight/249/oracle.txt`, and the build-steps
vs reference-steps proxy. Apply the kill rule written there; if it fires, say so plainly in the HANDOFF (STOP_FOR_OWNER with the evidence) --
that result is as useful as a pass. Fast suite before and after; tag slow cases `[Category("Slow")]`.
`## For the doc`: plain-words verdict (does the cache's answer match today's exact sun ray, and where not), the error table, and one picture of the
worst case if one can be drawn from the CPU data (e.g. a lit/shadow map of the slope sweep), with a caption saying what to look at.
