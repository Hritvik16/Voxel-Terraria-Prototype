// Assets/CoreEngine/Gameplay/EditService.cs
//
// §13 Phase 6, file 3 of 6: "the §8.3 path (mining/building/prefab), tool tiers,
// wake-scan into the Phase-5 fluid pool".
//
// =========================================================================
// THIS IS AN ORCHESTRATOR, NOT A SECOND TERRAIN WRITER
// =========================================================================
// §8.3 opens "All edits go through EditService.SetVoxel", and CLAUDE.md's hard
// invariant says "The CPU is the sole terrain writer (ChunkStore.SetVoxel)".
// Those only look like they disagree. ChunkStore.SetVoxel already implements
// steps 1-4 of §8.3's own pseudocode -- uniform-chunk expansion, brick
// densification, the voxel write, and setting chunk.dirty / chunk.deltaDirty.
// It is frozen (§12) and it stays the writer.
//
// What §8.3 lists that ChunkStore does NOT do, because it cannot:
//   * mark the chunk dirty on the GPU MIRROR (§3.7) -- a different queue from
//     Chunk.dirty, and only a caller can reach it
//   * "scan 26-neighborhood for fluid/falling materials -> wake slots (§7.6)"
// Before this file, every edit path in the repo did that pair BY HAND:
// Playground.Edit, Phase5cEditStress, Phase6PlayerRig, Phase6CcdRig all write
// `SetVoxel(v, m); clipmap.MarkDirty(...); edits.NotifyEdited(v);`. Four
// copies of one sequence is the shape that produced the brush-guard bug
// (19b8ac6): one caller enforcing what another silently skips. This file is
// that sequence, once.
//
// =========================================================================
// WHAT THE PHASE 0.5 STUB USED TO SAY, AND WHY IT NO LONGER DOES
// =========================================================================
// SetVoxel threw NotImplementedException, correctly, because §13 Phase 5b said
// "THIS PHASE ADDS ONLY THE WAKE-SCAN HOOK... the full mining/building tool
// tiers arrive in Phase 6. Do not pull Phase 6's implementation forward." This
// is Phase 6. The wake-scan hook (AttachFluidSimulation / NotifyEdited) is
// unchanged and still additive; SetVoxel is now implemented on top of it.
//
// =========================================================================
// EDITING AN UNLOADED CHUNK IS REPORTED, NOT SWALLOWED (§9.4 again)
// =========================================================================
// ChunkStore.SetVoxel returns silently when the chunk is not resident -- right
// for a frozen low-level writer, wrong for a mining tool. A player digging at
// the edge of the streaming window would see the block simply not break, with
// nothing anywhere saying why. Every entry point here returns whether it
// actually wrote, and EditsRejectedNotResident counts the misses.

using System;
using System.Collections.Generic;
using Unity.Mathematics;
using VoxelEngine.Simulation;

public class EditService : IEditService
{
    /// The fluid simulations to wake on an edit. EMPTY is a supported state
    /// (EditMode tests, the Phase 3/4 scenes): the wake scan simply does
    /// nothing, it never throws.
    ///
    /// A LIST, NOT ONE REFERENCE, and that is a fix rather than generality for
    /// its own sake. §7.6 says "the edit path scans the edit's neighbourhood for
    /// fluid/falling materials and wakes GPU slots". With a single reference it
    /// woke ONE region, so with several simultaneous regions -- which §7.4's
    /// moving radius makes reachable in ordinary play, since you can walk
    /// between two pools you made earlier -- an edit in region B woke only
    /// region A and B's fluid sat inert in terrain forever. Measured: two live
    /// regions, water poured into both, ZERO ops applied in either, both pools
    /// frozen in mid-air. §9.7 listed "several simultaneous regions" as never
    /// tested; this is what that test found.
    ///
    /// RequestWake already drops out-of-region coordinates cheaply, so waking
    /// every attached region is correct without a containment test here.
    private readonly List<FluidGpuSimulation> _fluids = new List<FluidGpuSimulation>();

    /// The world to read materials from when deciding what is worth waking.
    private IWorldQuery _world;

    // ---- Phase 6 wiring ----
    private IEditService _writer;          // ChunkStore, in production
    private IVoxelResidency _residency;
    private IChunkDirtySink _dirty;

    // ---- Counters. Rigs assert on these; nothing branches on them. ----
    public long VoxelsWritten { get; private set; }
    public long EditsRejectedNotResident { get; private set; }
    public long EditsNoOp { get; private set; }
    public long WakeScansRun { get; private set; }

    public void ResetCounters()
    {
        VoxelsWritten = 0;
        EditsRejectedNotResident = 0;
        EditsNoOp = 0;
        WakeScansRun = 0;
        LightsRegistered = 0;
        LightsUnregistered = 0;
    }

    // =====================================================================
    // Wiring
    // =====================================================================

    /// Phase 5b hook. Attaching a second simulation ADDS it rather than
    /// replacing the first -- see _fluids.
    public void AttachFluidSimulation(FluidGpuSimulation fluid, IWorldQuery world)
    {
        if (fluid != null && !_fluids.Contains(fluid)) _fluids.Add(fluid);
        if (world != null || _writer == null) _world = world;
    }

    /// Detaches one simulation, or ALL of them when passed null.
    public void DetachFluidSimulation(FluidGpuSimulation fluid = null)
    {
        if (fluid == null) _fluids.Clear();
        else _fluids.Remove(fluid);
        if (_fluids.Count == 0 && _writer == null) _world = null;
    }

    public bool HasFluidSimulation => _fluids.Count > 0;
    public int AttachedFluidSimulations => _fluids.Count;

    /// Phase 6 wiring. `writer` is the frozen ChunkStore.SetVoxel path; in
    /// production the same ChunkStore instance satisfies all three of writer,
    /// world and residency, and TerrainClipmap satisfies `dirty`.
    ///
    /// `dirty` may be null (a headless test with no mirror). `residency` may
    /// not: without it this class cannot tell "you cannot dig there, it is not
    /// loaded" from "you dug and nothing happened", which is the §9.4 mistake.
    public void AttachWorld(IEditService writer, IWorldQuery world,
                            IVoxelResidency residency, IChunkDirtySink dirty)
    {
        if (writer == null) throw new ArgumentNullException(nameof(writer));
        if (world == null) throw new ArgumentNullException(nameof(world));
        if (residency == null)
            throw new ArgumentNullException(nameof(residency),
                "EditService needs a residency source: ChunkStore.SetVoxel drops writes to " +
                "unloaded chunks silently, and a mining tool that cannot tell that apart " +
                "from a successful dig reports success for edits that never happened.");

        _writer = writer;
        _world = world;
        _residency = residency;
        _dirty = dirty;
    }

    public bool IsWired => _writer != null;

    /// Task 93a: while on, writes are not marked as player edits for the
    /// shells' edit summaries (EditOps.Record: an op is in the shells already).
    /// Nests; only a ChunkStore writer marks edits at all.
    public void MuteEditMarks(bool on)
    {
        if (_writer is ChunkStore cs) cs.EditMarksMuted += on ? 1 : -1;
    }

    // =====================================================================
    // §8.3's path
    // =====================================================================

    /// The §8.3 edit. Returns true if a voxel actually changed.
    ///
    /// Order matters and is §8.3's: write, mark the mirror dirty, then wake the
    /// neighbourhood. The wake scan reads the world AFTER the write so that a
    /// cell which just became Air is seen as Air by the fluid that is about to
    /// fall into it.
    public void SetVoxel(int3 worldVoxelCoord, byte material)
    {
        TrySetVoxel(worldVoxelCoord, material);
    }

    /// The form callers should prefer: says whether anything happened.
    public bool TrySetVoxel(int3 worldVoxelCoord, byte material)
    {
        if (_writer == null)
            throw new InvalidOperationException(
                "EditService.AttachWorld has not been called. The engine's terrain writer is " +
                "ChunkStore.SetVoxel (§8.3); this class orchestrates it and cannot run alone.");

        int3 chunkCoord = CoordMath.VoxelToChunk(worldVoxelCoord);
        if (!_residency.IsResident(chunkCoord)) { EditsRejectedNotResident++; return false; }
        byte previous = _world.GetVoxel(worldVoxelCoord);
        if (previous == material) { EditsNoOp++; return false; }

        _writer.SetVoxel(worldVoxelCoord, material);
        _dirty?.MarkDirty(chunkCoord);
        VoxelEngine.Rendering.SunCache.NotifyEditedVoxel(worldVoxelCoord);   // task 256: the sun cache's dirty box (no-op while off)
        VoxelsWritten++;

        NotifyLightingEdited(worldVoxelCoord, previous, material);
        if ((previous == 0) != (material == 0))   // task 165: only an air <-> solid change can move light
            VoxelEngine.Rendering.TorchFloodPool.NotifyVoxelChanged(worldVoxelCoord);   // task 158 (no-op while OFF)

        NotifyEdited(worldVoxelCoord);
        return true;
    }

    // =====================================================================
    // §6.6 -- "emissives additionally enqueue into the light system when placed"
    // =====================================================================

    /// The Phase 7 light registry, or null. OPTIONAL BY DESIGN, exactly the way
    /// _fluids and _dirty already are: EditMode tests, the Phase 3/4 scenes and
    /// every pre-Phase-7 rig attach no light buffer and must keep working
    /// unchanged, so a null here is a no-op and never an error.
    private VoxelEngine.Rendering.LightSourceBuffer _lights;

    /// Counters, surfaced so "the torch did not light anything" can be told
    /// apart from "the torch was never registered" without a debugger.
    public long LightsRegistered { get; private set; }
    public long LightsUnregistered { get; private set; }

    /// Phase 7 wiring. Additive, the same shape as AttachFluidSimulation.
    public void AttachLightBuffer(VoxelEngine.Rendering.LightSourceBuffer lights) => _lights = lights;

    public void DetachLightBuffer() => _lights = null;

    public bool HasLightBuffer => _lights != null;

    /// §6.6's enqueue, and its counterpart.
    ///
    /// WHY IT LIVES HERE AND NOT IN A SECOND EDIT PATH. §6.6 says emissives
    /// "enqueue into the light system WHEN PLACED", and §8.3 is the one place a
    /// voxel is ever placed -- ChunkStore.SetVoxel through this orchestrator.
    /// Registering lights anywhere else (a Playground key handler, a rig, a
    /// torch "entity") would mean a torch written by the fluid op-list apply,
    /// by a batch fill, or by a delta reload would not light anything, because
    /// those all come through here and through nothing else. One hook at the
    /// choke point is the only version that cannot be bypassed.
    ///
    /// THE REMOVAL HALF IS NOT IN §6.6 AND IS STILL REQUIRED. §6.6 only
    /// describes placement, but a torch that keeps lighting a room after it has
    /// been mined out is wrong under any reading, and the light registry is
    /// keyed by voxel precisely so the inverse is exact rather than heuristic.
    ///
    /// ORDER: this runs AFTER the write, beside MarkDirty, and BEFORE the fluid
    /// wake scan. After the write because the registry mirrors committed terrain
    /// state, never intent; before the wake scan only because the wake scan is
    /// the more expensive of the two and there is no ordering dependency between
    /// them.
    private void NotifyLightingEdited(int3 worldVoxelCoord, byte previous, byte material)
    {
        if (_lights == null) return;

        bool wasLight = MaterialRules.IsEmissiveMaterial(previous);
        bool isLight = MaterialRules.IsEmissiveMaterial(material);

        if (wasLight && !isLight)
        {
            if (_lights.Unregister(worldVoxelCoord)) LightsUnregistered++;
            return;
        }
        if (isLight)
        {
            // Register is idempotent, so re-placing the same emissive material
            // over itself refreshes the record rather than stacking a second
            // light in the same cell.
            if (_lights.Register(worldVoxelCoord, material)) LightsRegistered++;
        }
    }

    /// THE HOOK. Call after any terrain edit to re-promote fluid the edit may
    /// have disturbed. §8.3's edit sequence ends with "scan 26-neighborhood for
    /// fluid/falling materials -> wake slots (§7.6)", and this is that step,
    /// factored out so it can be called from wherever the edit actually happened.
    ///
    /// Safe to call with no simulation attached, and safe to call for a cell
    /// outside the fluid region -- both are no-ops rather than errors, because
    /// an edit far from the player legitimately has no slots to wake.
    public void NotifyEdited(int3 worldVoxelCoord)
    {
        if (_fluids.Count == 0) return;
        WakeScansRun++;

        // The edited cell itself, plus its 26 neighbours. The full 3x3x3 rather
        // than the 6 faces because §7.4's Intent hierarchy includes diagonals:
        // a drop diagonally above a cell that just became Air has a legal move
        // into it and must not sleep through the change.
        for (int dz = -1; dz <= 1; dz++)
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int3 n = worldVoxelCoord + new int3(dx, dy, dz);
            if (_world != null && !MaterialRules.IsMobile(_world.GetVoxel(n))) continue;
            for (int i = 0; i < _fluids.Count; i++) _fluids[i].RequestWake(n);
        }
    }

    /// Batch form, for an edit that touched a box (§8.5's mass destruction will
    /// want this in Phase 6). Scans the box's shell plus its interior; callers
    /// with a huge box should prefer waking only the shell.
    public void NotifyEditedRegion(int3 minVoxel, int3 maxVoxel)
    {
        if (_fluids.Count == 0) return;
        WakeScansRun++;
        WakeBox(minVoxel, maxVoxel);
    }

    /// Shell-only form of NotifyEditedRegion: scans only the 1-voxel outer shell
    /// (the 6 disjoint boundary faces of [minVoxel - 1, maxVoxel + 1]), skipping
    /// the interior. Intended for huge blasts where the interior was cleared to
    /// Air (DestructionReducer.Finish).
    public void NotifyEditedShell(int3 minVoxel, int3 maxVoxel)
    {
        if (_fluids.Count == 0) return;
        WakeScansRun++;
        int3 lo = math.min(minVoxel, maxVoxel) - 1;
        int3 hi = math.max(minVoxel, maxVoxel) + 1;

        for (int y = lo.y; y <= hi.y; y++)
        for (int x = lo.x; x <= hi.x; x++)
        {
            TryWakeCell(new int3(x, y, lo.z));
            TryWakeCell(new int3(x, y, hi.z));
        }

        for (int z = lo.z + 1; z <= hi.z - 1; z++)
        for (int x = lo.x; x <= hi.x; x++)
        {
            TryWakeCell(new int3(x, lo.y, z));
            TryWakeCell(new int3(x, hi.y, z));
        }

        for (int z = lo.z + 1; z <= hi.z - 1; z++)
        for (int y = lo.y + 1; y <= hi.y - 1; y++)
        {
            TryWakeCell(new int3(lo.x, y, z));
            TryWakeCell(new int3(hi.x, y, z));
        }
    }

    private void TryWakeCell(int3 n)
    {
        if (_world != null && !MaterialRules.IsMobile(_world.GetVoxel(n))) return;
        for (int i = 0; i < _fluids.Count; i++) _fluids[i].RequestWake(n);
    }

    /// NotifyEditedRegion's scan without the counter: the box plus a one-cell margin.
    private void WakeBox(int3 minVoxel, int3 maxVoxel)
    {
        for (int z = minVoxel.z - 1; z <= maxVoxel.z + 1; z++)
        for (int y = minVoxel.y - 1; y <= maxVoxel.y + 1; y++)
        for (int x = minVoxel.x - 1; x <= maxVoxel.x + 1; x++)
            TryWakeCell(new int3(x, y, z));
    }

    // =====================================================================
    // Batch variants (§8.3 "and batch variants"; §8.5 will build on these)
    // =====================================================================

    /// Fills an inclusive voxel box. Returns the number of voxels changed.
    ///
    /// ONE wake scan for the whole box, not one per voxel. A 40x40x40 fill is
    /// 64,000 voxels and 1.7 million neighbour probes if scanned per cell; the
    /// region form covers the same cells once. This is the difference between a
    /// prefab placement costing a frame and costing a second.
    public int SetBox(int3 lo, int3 hi, byte material)
    {
        RequireWired();
        int3 a = math.min(lo, hi), b = math.max(lo, hi);
        int changed = 0;

        for (int z = a.z; z <= b.z; z++)
        for (int y = a.y; y <= b.y; y++)
        for (int x = a.x; x <= b.x; x++)
            if (WriteOne(new int3(x, y, z), material)) changed++;

        if (changed > 0) NotifyEditedRegion(a, b);
        return changed;
    }

    /// Mines (or fills) a sphere. Returns voxels changed.
    ///
    /// Shares FluidGpuSimulation.SphereCovers with every other sphere brush in
    /// the engine, so "which cells does a radius-r brush touch" has exactly one
    /// answer -- the same reason that helper exists at all.
    public int SetSphere(int3 centre, int radius, byte material)
    {
        RequireWired();
        int changed = 0;
        for (int z = -radius; z <= radius; z++)
        for (int y = -radius; y <= radius; y++)
        for (int x = -radius; x <= radius; x++)
        {
            if (!FluidGpuSimulation.SphereCovers(x, y, z, radius)) continue;
            if (WriteOne(centre + new int3(x, y, z), material)) changed++;
        }

        if (changed > 0)
        {
            int3 r3 = new int3(radius, radius, radius);
            NotifyEditedRegion(centre - r3, centre + r3);
        }
        return changed;
    }

    /// §8.3's "prefab": stamps a dense block of materials with its origin at
    /// `origin`. `materials` is x-major within y within z, matching SetBox's
    /// iteration order. Materials.Air cells are SKIPPED rather than written, so
    /// a prefab can have a non-box silhouette.
    public int PlacePrefab(int3 origin, int3 dims, byte[] materials)
    {
        RequireWired();
        if (materials == null) throw new ArgumentNullException(nameof(materials));
        int expected = dims.x * dims.y * dims.z;
        if (materials.Length != expected)
            throw new ArgumentException(
                $"prefab is {dims.x}x{dims.y}x{dims.z} = {expected} cells but {materials.Length} " +
                "materials were given", nameof(materials));

        int changed = 0;
        int i = 0;
        for (int z = 0; z < dims.z; z++)
        for (int y = 0; y < dims.y; y++)
        for (int x = 0; x < dims.x; x++)
        {
            byte m = materials[i++];
            if (m == Materials.Air) continue;                 // silhouette, not a box
            if (WriteOne(origin + new int3(x, y, z), m)) changed++;
        }

        if (changed > 0) NotifyEditedRegion(origin, origin + dims - new int3(1, 1, 1));
        return changed;
    }

    /// GAMEPLAY BLD1 (task 93a1): a STROKE -- the first `count` edge-aligned
    /// cubes of `los` (origins, edge a power of two) stamped in ONE call, so a
    /// drag is one edit however long it is. `fillOnly` (placing): only Air and
    /// fluid cells take `material`, solid ones are left alone. Otherwise
    /// (digging, `material` = Air) every cell becomes `material`.
    /// `removedByMaterial` (optional, length 256) is INCREMENTED by the previous
    /// material of every changed cell, as MineSphereBudgeted's reporting overload.
    ///
    /// ONE wake scan for the stroke (WakeScansRun +1), over only the cubes that
    /// changed, each with NotifyEditedRegion's one-cell margin -- not the
    /// stroke's bounding box, which for a long diagonal is mostly untouched air.
    public int SetCubes(IReadOnlyList<int3> los, int count, int edge, byte material, bool fillOnly,
                        int[] removedByMaterial = null)
        => SetCubes(los, count, edge, material, fillOnly, removedByMaterial, null, out _);

    /// Task 105 (step 10): the same, leaving every cell whose current material
    /// has `keep[m]` set (a dig stroke's too-hard cells, Tools.TooHard) as it
    /// is; `kept` counts them.
    public int SetCubes(IReadOnlyList<int3> los, int count, int edge, byte material, bool fillOnly,
                        int[] removedByMaterial, bool[] keep, out int kept)
    {
        kept = 0;
        RequireWired();
        if (los == null) throw new ArgumentNullException(nameof(los));
        if (edge <= 0 || (edge & (edge - 1)) != 0) throw new ArgumentException("edge must be a power of two", nameof(edge));
        if (removedByMaterial != null && removedByMaterial.Length < 256)
            throw new ArgumentException("needs one counter per material id (256)", nameof(removedByMaterial));
        count = math.min(count, los.Count);

        int changed = 0;
        _strokeChanged.Clear();
        for (int c = 0; c < count; c++)
        {
            int3 lo = los[c];
            int before = changed;
            for (int z = 0; z < edge; z++)
            for (int y = 0; y < edge; y++)
            for (int x = 0; x < edge; x++)
            {
                int3 v = lo + new int3(x, y, z);
                byte old = _world.GetVoxel(v);
                if (fillOnly && old != Materials.Air && !MaterialRules.IsFluidMaterial(old)) continue;
                if (keep != null && keep[old]) { kept++; continue; }
                int3 chunkCoord = CoordMath.VoxelToChunk(v);
                if (!_residency.IsResident(chunkCoord)) { EditsRejectedNotResident++; continue; }
                if (old == material) { EditsNoOp++; continue; }
                WriteOneCommitted(v, chunkCoord, old, material);
                changed++;
                if (removedByMaterial != null) removedByMaterial[old]++;
            }
            if (changed > before) _strokeChanged.Add(c);
        }

        if (_strokeChanged.Count > 0 && _fluids.Count > 0)
        {
            WakeScansRun++;
            int3 e1 = new int3(edge - 1, edge - 1, edge - 1);
            foreach (int c in _strokeChanged) WakeBox(los[c], los[c] + e1);
        }
        return changed;
    }

    private readonly List<int> _strokeChanged = new List<int>();   // SetCubes' changed cube indices (main thread only)

    /// One voxel, WITHOUT the wake scan -- for a caller driving its own batch
    /// across frames, which cannot use SetBox because it does not process the
    /// whole region at once.
    ///
    /// THE CONTRACT YOU ARE TAKING ON: you MUST call NotifyEditedRegion over
    /// the area you touched when the batch finishes, or fluid beside the edit
    /// never wakes and a breach silently does nothing. This is exactly the
    /// hand-rolled sequence EditService exists to stop people writing, and it
    /// is public only because §8.5's frame-split destruction genuinely cannot
    /// express itself with SetBox -- 400K voxels through TrySetVoxel would run
    /// a 27-cell wake scan per voxel, ~10.8 million probes for one detonation.
    /// DestructionReducer is the intended caller; EditOps (8.14 row 9) is the
    /// other, applying a recorded op to resident chunks one chunk at a time.
    public bool WriteVoxelDeferred(int3 v, byte material) => WriteOne(v, material);

    /// The per-voxel half of a batch: everything TrySetVoxel does EXCEPT the
    /// wake scan, which the batch does once at the end.
    private bool WriteOne(int3 v, byte material) => WriteOne(v, material, out _);

    private bool WriteOne(int3 v, byte material, out byte previous)
    {
        int3 chunkCoord = CoordMath.VoxelToChunk(v);
        if (!_residency.IsResident(chunkCoord)) { EditsRejectedNotResident++; previous = 0; return false; }
        previous = _world.GetVoxel(v);
        if (previous == material) { EditsNoOp++; return false; }

        WriteOneCommitted(v, chunkCoord, previous, material);
        return true;
    }

    private void WriteOneCommitted(int3 v, int3 chunkCoord, byte previous, byte material)
    {
        _writer.SetVoxel(v, material);
        _dirty?.MarkDirty(chunkCoord);
        VoxelEngine.Rendering.SunCache.NotifyEditedVoxel(v);   // task 256: the sun cache's dirty box (no-op while off)
        VoxelsWritten++;

        NotifyLightingEdited(v, previous, material);
        if ((previous == 0) != (material == 0))   // task 165: only an air <-> solid change can move light
            VoxelEngine.Rendering.TorchFloodPool.NotifyVoxelChanged(v);   // task 158 (no-op while OFF)
    }

    private void RequireWired()
    {
        if (_writer == null)
            throw new InvalidOperationException("EditService.AttachWorld has not been called.");
    }

    // =====================================================================
    // Tool tiers (§13's "tools at 10/40/200 vox/s")
    // =====================================================================

    /// A mining tool: a rate and a brush size. §13's Phase 6 scene calls for
    /// three, at 10 / 40 / 200 voxels per second.
    ///
    /// THE RATE IS THE POINT. Without it a "tool" is just a sphere fill and
    /// every tier behaves identically at frame rate; the tiers only mean
    /// anything if a slower tool takes longer to remove the same rock. Budget
    /// below is what enforces that.
    public readonly struct ToolTier
    {
        public readonly string Name;
        public readonly float VoxelsPerSecond;
        public readonly int RadiusVoxels;

        public ToolTier(string name, float voxelsPerSecond, int radiusVoxels)
        {
            Name = name;
            VoxelsPerSecond = voxelsPerSecond;
            RadiusVoxels = radiusVoxels;
        }
    }

    public static readonly ToolTier[] Tiers =
    {
        new ToolTier("hand",  10f, 1),
        new ToolTier("drill", 40f, 2),
        new ToolTier("bore", 200f, 3),
    };

    /// Accumulates a fractional voxel allowance across frames.
    ///
    /// A 10 vox/s tool at 60 Hz earns 0.167 voxels per frame. Truncating that
    /// per frame yields zero forever and the tool never digs; carrying the
    /// remainder is what makes a rate below one-per-frame work at all.
    public struct ToolBudget
    {
        private float _carry;

        /// Adds dt seconds of allowance and returns whole voxels available now.
        public int Accrue(float dt, float voxelsPerSecond)
        {
            if (dt <= 0f || voxelsPerSecond <= 0f) return 0;
            _carry += dt * voxelsPerSecond;
            int whole = (int)_carry;
            _carry -= whole;
            return whole;
        }

        public void Reset() => _carry = 0f;
        public float Carry => _carry;
    }

    /// Mines up to `budget` voxels from a sphere, nearest the centre first, and
    /// returns how many it actually removed.
    ///
    /// Nearest-first so a rate-limited tool eats a visible hole outward from
    /// where it is pointed, rather than scattering removals across the brush.
    public int MineSphereBudgeted(int3 centre, int radius, int budget, byte material = 0)
        => MineSphereCore(centre, radius, budget, material, null);

    /// GAMEPLAY STEP 1 (task 64): the same dig, also reporting WHAT it removed.
    /// `removedByMaterial` (length 256, indexed by material id) is INCREMENTED
    /// by one for the previous material of every voxel actually changed to Air;
    /// the caller clears it. Survival's inventory is credited from it
    /// (SurvivalBuild.Dig). The overload above is unchanged (plan guardrail 1).
    public int MineSphereBudgeted(int3 centre, int radius, int budget, int[] removedByMaterial)
    {
        if (removedByMaterial == null) throw new ArgumentNullException(nameof(removedByMaterial));
        if (removedByMaterial.Length < 256)
            throw new ArgumentException("needs one counter per material id (256)", nameof(removedByMaterial));
        return MineSphereCore(centre, radius, budget, Materials.Air, removedByMaterial);
    }

    private readonly Dictionary<int, int3[]> _sphereOffsetCache = new Dictionary<int, int3[]>();
    private int _lastLargeSphereRadius = -1;
    private int3[] _lastLargeSphereOffsets;

    /// Returns all offsets (x, y, z) within `radius` (x^2 + y^2 + z^2 <= radius^2),
    /// ordered by ascending d2 and then ascending (z, y, x) within each shell.
    /// Built in O(R^3) via counting sort by d2 and cached to avoid per-tick work/alloc.
    private int3[] GetSphereOffsets(int radius)
    {
        if (radius <= 32)
        {
            if (!_sphereOffsetCache.TryGetValue(radius, out int3[] cached))
            {
                cached = BuildSphereOffsets(radius);
                _sphereOffsetCache[radius] = cached;
            }
            return cached;
        }
        if (_lastLargeSphereRadius != radius)
        {
            _lastLargeSphereOffsets = BuildSphereOffsets(radius);
            _lastLargeSphereRadius = radius;
        }
        return _lastLargeSphereOffsets;
    }

    private static int3[] BuildSphereOffsets(int radius)
    {
        int maxD2 = radius * radius;
        int[] head = new int[maxD2 + 1];
        int total = 0;
        for (int z = -radius; z <= radius; z++)
        {
            int z2 = z * z;
            for (int y = -radius; y <= radius; y++)
            {
                int yz2 = z2 + y * y;
                if (yz2 > maxD2) continue;
                for (int x = -radius; x <= radius; x++)
                {
                    int d2 = yz2 + x * x;
                    if (d2 <= maxD2) { head[d2]++; total++; }
                }
            }
        }

        int acc = 0;
        for (int d2 = 0; d2 <= maxD2; d2++)
        {
            int c = head[d2];
            head[d2] = acc;
            acc += c;
        }

        var offsets = new int3[total];
        for (int z = -radius; z <= radius; z++)
        {
            int z2 = z * z;
            for (int y = -radius; y <= radius; y++)
            {
                int yz2 = z2 + y * y;
                if (yz2 > maxD2) continue;
                for (int x = -radius; x <= radius; x++)
                {
                    int d2 = yz2 + x * x;
                    if (d2 <= maxD2) offsets[head[d2]++] = new int3(x, y, z);
                }
            }
        }
        return offsets;
    }

    private int MineSphereCore(int3 centre, int radius, int budget, byte material, int[] removed)
    {
        RequireWired();
        if (budget <= 0 || radius < 0) return 0;

        // Visit every covered cell once in nearest-first (d2, z, y, x) order.
        int changed = 0;
        int3[] offsets = GetSphereOffsets(radius);
        for (int i = 0; i < offsets.Length && changed < budget; i++)
        {
            if (WriteOne(centre + offsets[i], material, out byte before))
            {
                changed++;
                if (removed != null) removed[before]++;
            }
        }

        if (changed > 0)
        {
            int3 r3 = new int3(radius, radius, radius);
            NotifyEditedRegion(centre - r3, centre + r3);
        }
        return changed;
    }

    /// GAMEPLAY STEP 10 (task 105): a dig that PAYS per voxel by material.
    /// `costByMaterial[m]` (length 256) = work units one voxel of m costs
    /// (Tools.Cost), 0 = too hard: left in place and counted in `tooHard`.
    /// Nearest-first as MineSphereBudgeted; `work` is spent voxel by voxel and
    /// the dig STOPS (`waiting` = true) at the first voxel costing more than
    /// is left, which is then dug first next time, so a hard voxel costs the
    /// same however the work arrives. Air costs nothing. Credits
    /// `removedByMaterial` (length 256, incremented) as the reporting overload.
    public int MineSphereCosted(int3 centre, int radius, ref int work, byte[] costByMaterial,
                                int[] removedByMaterial, out int tooHard, out bool waiting)
    {
        RequireWired();
        if (costByMaterial == null || costByMaterial.Length < 256)
            throw new ArgumentException("needs one cost per material id (256)", nameof(costByMaterial));
        if (removedByMaterial == null || removedByMaterial.Length < 256)
            throw new ArgumentException("needs one counter per material id (256)", nameof(removedByMaterial));
        tooHard = 0;
        waiting = false;
        if (radius < 0) return 0;
        int changed = 0;
        int3[] offsets = GetSphereOffsets(radius);
        for (int i = 0; i < offsets.Length; i++)
        {
            int3 v = centre + offsets[i];
            byte before = _world.GetVoxel(v);
            if (before == Materials.Air) continue;
            int cost = costByMaterial[before];
            if (cost == 0) { tooHard++; continue; }
            if (cost > work) { waiting = true; break; }
            int3 chunkCoord = CoordMath.VoxelToChunk(v);
            if (!_residency.IsResident(chunkCoord)) { EditsRejectedNotResident++; continue; }
            WriteOneCommitted(v, chunkCoord, before, Materials.Air);
            work -= cost;
            changed++;
            removedByMaterial[before]++;
        }

        if (changed > 0)
        {
            int3 r3 = new int3(radius, radius, radius);
            NotifyEditedRegion(centre - r3, centre + r3);
        }
        return changed;
    }
}
