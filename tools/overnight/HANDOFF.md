270b2 gemini gameplay fixes: DONE, commit 169cefd. 10 pieces kept, 8 dropped (list below). No owner decision needed.

## Kept: the bug, and the test that fails without it
1. PickTables: built before the world loads its stage, same pick = stale costs (cobalt digs as shale after its stage). `PickTables_SamePickAfterAStageChange`.
2. RayHook anchored on grass fringe that cannot hold a body (`-fringe 1` only). `Hook_PassesGrassAndSavannaFringe`.
3. StepClimb swallowed Space on the frame the keys left the wall. `ClimbExit_ConsumesJumpOnlyWhenSpaceExitedClimb`.
4. Ground probe: a body with a block in its side in mid-air counted as standing (air jump + dash given back). `GroundProbe_ABodyStuck...`; equal to the old probe on 8,019 random FREE bodies.
   A body stuck in mid-air can therefore no longer ground-jump out; its air jump and dash remain.
5. MoveAxis leading face: no wrong answer before, but 17 whole-body scans x axes in a fast frame. Reads of one 50 m/s fall frame 15,876 -> 1,372. Equality: 21,943 random free bodies (2,042 blocked), and 19,200 motor frames
   bit-identical to full tests (151 step-ups, 5,533 frames STARTING INSIDE solid, missing chunks, 60 m/s shoves, 3 km from the origin). From an overlapping start the slab alone is wrong 19,709 times of 38,057: the motor then keeps full tests.
6. Crosshair: the 5 cm march aimed past a voxel the ray cuts in 784 of 3,494 random hits and gave a diagonal "cell in front" in 609 more. Now `AimRay` on VoxelRayWalker. **Differs from Gemini:** fluid stays a target (Gemini's skipped it: digging, vents and painting on water would change).
7. Fringe hardness 0 + names, river lip name. `RiverLipAndFringe_AreSoft_AndNamed`. Gemini's MaterialRules change held no fringe entry (see dropped).
8. Config reload: a FileInfo + stat for 2 files every frame -> every 0.5 s (test: a quiet frame allocates nothing, an edit is still seen). **Differs:** separate `PollForChange`; writers' `ReloadIfChanged` and the length check kept (Gemini dropped the length check). A hand edit shows up to 0.5 s later.
9. DetachFluidSimulation cleared AttachWorld's world: the next edit threw NullReference. Test.
10. URP: SSAO, light shadow maps, opaque texture, lens flares OFF in PC_RPAsset / PC_Renderer (authored lines only; the build's own prefilter rewrites not committed).

## Dropped, and why
- DestructionReducer shell wake: WRONG. It scans only the faces of the blast BOX; cells in the box but outside the sphere, touching the crater, are never woken (128 at radius 3, 1,568 at 12, 22,380 at 46; counted by script): water there would hang.
- SphereVoxelCount / RadiusForAtLeast: no bug; one bomb press and a rig use them.
- SphereOffsets: no bug; largest play radius is 3 (3,430 loop steps). Gemini's table also builds the whole sphere (about 50 MB at radius 100) whatever the budget.
- MaterialRules reaction table: no bug; used by the CPU reference and one start-up table.
- ContextBundler: auto-dump on Play is a convenience the file documents, no bug. Owner can ask for it.
- SweptCCD: unused in play, not trivially right. SurvivalBuild scratch / RemoveAll, highlight arrays, MemoryLedger, Phase4Bootstrapper timers: not on this task's list.

## Evidence
- Old code: the 7 tests in existing files all FAIL (`Logs/overnight/270b2/before.out`). The 7 in the new file need the new API; the crosshair and slab ones carry the old code as negative control.
- Final fast suite `PASS 1179 FAIL 0 SKIP 24` (`fast.out`, +14 tests). SUITE=all not run (no TerrainGen change).
- URP pair (noon, 1920x1080, walk_near / walk_open / high). Shells OFF: OFF vs ON **bit-identical** in all 6 native + none images, as is OFF vs OFF. FSR 3 differs as much OFF vs OFF (34.6 / 38.1 / 35.2 % of pixels) as OFF vs ON (25.8 / 40.5 / 36.9 %).
  Shells ON (2 OFF + 2 ON launches): differences only in distant patches whose shell chunks were still loading (walk_near grid and the two crops I looked at; walk_near ground bit-exact); about 0.03 % lay outside both own-noise masks at walk_open and high, which is why I repeated it without shells.
  Not covered: night, torches, Low / Medium, STP. No shader or code in Assets samples the opaque texture, SSAO or URP shadows; no lens flare component in any scene.
- 7 player launches + 3 builds (one pair was planned; the extra ones are the shell noise). `Builds/Playground.app` is the last build = OLD URP settings: `BUILD=1` before relying on it.
- The kept gameplay fixes were proven in EditMode; the look-review launches do not exercise digging, hook or climb. No player launch aimed the crosshair.
- Memory (rule 11): nothing stored per voxel or chunk; URP no longer allocates the SSAO and opaque-copy targets (size not measured; no ledger in these launches). P2: no pass added, SSAO + opaque copy removed. Not timed (rule 10). Slice: none (takes 0 ms, 0 MB).
## Note for the owner
- Swimming: the crosshair's first target is the water cell in front of the eye (unchanged), so you aim at water, not at the rock behind it. Worth a decision when diving matters.
- `PC_RPAsset_STPInclude`, `UniversalRenderPipelineGlobalSettings`, `Playground.unity` are rewritten by every build; restored to HEAD, not committed.
## Next
270b3 onward per the queue.

## For the doc
- 10 fixes kept, 8 dropped; one of the dropped was a real bug in Gemini's patch (blast wake missed 1,568 crater-side cells at radius 12).
- Collision reads of one 50 m/s fall frame 15,876 -> 1,372 (PlayerMotorTests FastMove_*), answers bit-identical over 19,200 frames.
- Crosshair: 784 + 609 of 3,494 random rays were aimed past or placed diagonally by the old march, 0 now (same test).
- URP passes off: 0 of 2,073,600 pixels differ in each of 6 stills (`Screenshots/270b2/urp_diff.txt`).
- Fast suite 1165 -> 1179 passed, 0 failed.
- `Screenshots/270b2/urp_pair.png`: left old URP settings, middle new, right the difference x 20; rows walk_near / walk_open / high at noon. Look at the right column: fully black, nothing changed. Full size: `walk_near_native_off.png` / `_on.png` (also walk_open, high).
