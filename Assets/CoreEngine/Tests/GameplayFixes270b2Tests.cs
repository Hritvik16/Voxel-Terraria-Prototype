// Assets/CoreEngine/Tests/GameplayFixes270b2Tests.cs
//
// Task 270b2 (pieces of agy/improvements): the crosshair's voxel DDA, the
// leading-face collision test against the full one, and the throttled config
// poll. The other fixes' tests sit beside their features (ToolTierTests,
// GrappleTests, ClimbSlopeTests, EditServiceTests, PlayerMotorTests).

using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

public class GameplayFixes270b2Tests
{
    /// Solid noise: a pure function of the cell, so any coordinate works.
    private sealed class NoiseWorld : IWorldQuery
    {
        public uint Seed;
        public int Percent;                        // of cells solid
        public int FloorY = int.MinValue;          // solid at and below
        public bool Ledges;                        // the floor rises 0-4 voxels per 8 x 8 patch
        public int3 AirLo, AirHi;                  // a pocket kept empty ...
        public bool Pocket;
        public int3 BlockLo = int.MaxValue, BlockHi = int.MinValue;   // ... and a block set into it
        public byte GetVoxel(int3 v)
        {
            if (math.all(v >= BlockLo) && math.all(v <= BlockHi)) return Materials.Stone;
            if (v.y <= FloorY) return Materials.Stone;
            if (Ledges && v.y <= FloorY + (int)(math.hash(new uint3((uint)(v.x >> 3), (uint)(v.z >> 3), Seed)) % 5u)) return Materials.Stone;
            if (Pocket && math.all(v >= AirLo) && math.all(v <= AirHi)) return Materials.Air;
            // 4 x 4 x 2 clumps: ledges and walls rather than dust.
            int3 c = new int3(v.x >> 2, v.y >> 1, v.z >> 2);
            return (math.hash(new uint4((uint3)c, Seed)) % 100u) < (uint)Percent ? Materials.Stone : Materials.Air;
        }
    }

    private sealed class HoleyResidency : IVoxelResidency
    {
        public uint Seed;
        public int MissingPercent;
        public bool IsResident(int3 c) => (math.hash(new uint4((uint3)c, Seed)) % 100u) >= (uint)MissingPercent;
    }

    // =====================================================================
    // The crosshair
    // =====================================================================

    /// The march Playground.UpdateTarget ran before this task, verbatim.
    private static bool OldMarch(IWorldQuery world, float3 originM, float3 dir, float reachM, out int3 voxel, out int3 adjacent)
    {
        int3 prev = CoordMath.WorldToVoxel(originM);
        for (float t = 0.15f; t < reachM; t += 0.05f)
        {
            int3 v = CoordMath.WorldToVoxel(originM + dir * t);
            if (v.Equals(prev)) continue;
            if (world.GetVoxel(v) != Materials.Air) { voxel = v; adjacent = prev; return true; }
            prev = v;
        }
        voxel = adjacent = default;
        return false;
    }

    [Test]
    public void Crosshair_HitsTheVoxelTheRayCuts_AndPlacesOnAFace()
    {
        var rng = new Unity.Mathematics.Random(270);
        int oldMissed = 0, oldDiagonal = 0, hits = 0;
        for (int i = 0; i < 4000; i++)
        {
            var w = new NoiseWorld { Seed = rng.NextUInt(), Percent = 4 };
            float3 o = rng.NextFloat3(-40f, 40f);
            float3 d = rng.NextFloat3Direction();
            bool hit = AimRay.FirstNonAir(w, o, d, 12f, out int3 v, out int3 adj, out byte m, out float dist);

            // Independent oracle: the nearest solid cell by a slab test of every cell near the ray.
            bool oracle = NearestBySlab(w, o, d, 12f, out int3 ov, out float odist);
            if (math.abs(odist - 12f) < 1e-3f) continue;                 // at the reach: either answer is right
            Assert.AreEqual(oracle, hit, $"ray {i}");
            if (!hit) continue;
            hits++;
            Assert.AreEqual(odist, dist, 2e-3f, $"ray {i}: distance");
            if (!ov.Equals(v)) continue;                                 // two cells entered within the float's reach of each other
            Assert.AreNotEqual(Materials.Air, m);
            Assert.AreEqual(1, math.csum(math.abs(v - adj)), $"ray {i}: the cell in front shares a face");
            bool old = OldMarch(w, o, d, 12f, out int3 pv, out int3 padj);
            if (!old || !pv.Equals(v)) oldMissed++;
            else if (math.csum(math.abs(pv - padj)) != 1) oldDiagonal++;
        }
        TestContext.WriteLine($"hits {hits}; the old 5 cm march aimed past the voxel {oldMissed} times, placed diagonally {oldDiagonal} times");
        Assert.Greater(hits, 1000);
        Assert.Greater(oldMissed, 50, "negative control: the old march does skip cut voxels");
        Assert.Greater(oldDiagonal, 50, "negative control: and calls a diagonal cell the one in front");
    }

    /// Walks t in 1 mm steps and slab-tests the 27 cells around: slow, shares no code with the DDA.
    private static bool NearestBySlab(IWorldQuery w, float3 o, float3 d, float reach, out int3 best, out float bestT)
    {
        best = default; bestT = reach;
        bool any = false;
        int3 start = CoordMath.WorldToVoxel(o);
        for (float t = 0f; t < reach && t < bestT + 0.3f; t += 0.05f)
        {
            int3 c = CoordMath.WorldToVoxel(o + d * t);
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                int3 v = c + new int3(x, y, z);
                if (v.Equals(start) || w.GetVoxel(v) == Materials.Air) continue;
                float3 a = ((float3)v * 0.1f - o) / d, b = (((float3)v + 1f) * 0.1f - o) / d;
                float t0 = math.cmax(math.min(a, b)), t1 = math.cmin(math.max(a, b));
                if (t1 - t0 < 1e-4f || t1 <= 0f || t0 >= bestT) continue;   // grazes under 0.1 mm: not a cut
                best = v; bestT = math.max(t0, 0f); any = true;
            }
        }
        return any;
    }

    [Test]
    public void Crosshair_SkipsOnlyTheEyesOwnCell_AndStillAimsAtFluid()
    {
        var w = new NoiseWorld { BlockLo = new int3(0, 0, 0), BlockHi = new int3(0, 0, 0) };
        Assert.IsFalse(AimRay.FirstNonAir(w, new float3(0.05f), new float3(1, 0, 0), 12f, out _, out _, out _, out _), "its own cell is not a target");
        Assert.IsTrue(AimRay.FirstNonAir(w, new float3(-0.07f, 0.05f, 0.05f), new float3(1, 0, 0), 12f, out int3 v, out int3 adj, out _, out float d));
        Assert.AreEqual(int3.zero, v);
        Assert.AreEqual(new int3(-1, 0, 0), adj);
        Assert.AreEqual(0.07f, d, 1e-4f);
    }

    // =====================================================================
    // The leading-face test
    // =====================================================================

    [Test]
    public void LeadingFace_EqualsTheFullTest_OnRandomFreeBodies()
    {
        var rng = new Unity.Mathematics.Random(2702);
        int compared = 0, blocked = 0, nonResident = 0, overlappingStarts = 0, wrongFromOverlap = 0;
        for (int i = 0; i < 60000; i++)
        {
            var w = new NoiseWorld { Seed = rng.NextUInt(), Percent = rng.NextInt(0, 8) };
            var r = new HoleyResidency { Seed = rng.NextUInt(), MissingPercent = (i & 3) == 0 ? 40 : 0 };
            float width = rng.NextFloat(0.2f, 1.2f), height = rng.NextFloat(0.3f, 2.5f);
            float3 origin = (i % 3) switch { 0 => float3.zero, 1 => new float3(3000f, 40f, -2500f), _ => new float3(-90f, -30f, 700f) };
            float3 p = origin + rng.NextFloat3(-20f, 20f);
            if ((i & 7) == 0) p = math.round(p * 10f) * 0.1f;                                   // exactly on voxel faces
            if ((i & 7) == 1) p = math.round(p * 10f) * 0.1f + VoxelCollision.SkinM;            // where a snap leaves a body
            int axis = rng.NextInt(0, 3);
            if ((i & 15) == 4) p[axis] = math.round(p[axis] / 12.8f) * 12.8f + rng.NextFloat(-1.4f, 1.4f);   // beside a chunk border
            float span = (i % 5) == 0 ? 4f : (i % 5) == 1 ? 0.01f : 0.2f;                       // also longer than the body
            float3 q = p; q[axis] += rng.NextFloat(-span, span);

            bool full = VoxelCollision.OverlapsSolid(w, r, q, width, height, out bool nrFull);
            bool lead = VoxelCollision.OverlapsSolidLeadingFace(w, r, p, q, axis, width, height, out bool nrLead);
            if (VoxelCollision.OverlapsSolid(w, r, p, width, height))
            {
                overlappingStarts++;
                if (full != lead) wrongFromOverlap++;
                continue;
            }
            compared++;
            Assert.AreEqual(full, lead, $"case {i}: {p} -> {q} axis {axis}");
            Assert.AreEqual(nrFull, nrLead, $"case {i}: nonResident");
            if (full) blocked++;
            if (nrFull) nonResident++;
        }
        TestContext.WriteLine($"compared {compared} (blocked {blocked}, by a missing chunk {nonResident}); overlapping starts {overlappingStarts}, slab differs on {wrongFromOverlap}");
        Assert.Greater(compared, 8000);
        Assert.Greater(blocked, 500);
        Assert.Greater(nonResident, 50);
        Assert.Greater(wrongFromOverlap, 100, "why the motor must not use it for a body that starts inside something");
    }

    /// The motor with the slab tests against the same motor with every test full:
    /// bit-identical for legacy and ability steps, with step-ups, fast moves,
    /// missing chunks, bodies that start inside solid and blocks set into them.
    [Test]
    public void Motor_LeadingFaceMoves_AreBitIdenticalToFullTests()
    {
        var rng = new Unity.Mathematics.Random(27022);
        float moved = 0f;
        int frames = 0, stepUps = 0, blockedFrames = 0, insideFrames = 0, grounded = 0;
        for (int run = 0; run < 160; run++)
        {
            float3 origin = (run & 1) == 0 ? float3.zero : new float3(2500f, 30f, -1800f);
            int3 o = CoordMath.WorldToVoxel(origin);
            var w = new NoiseWorld
            {
                Seed = rng.NextUInt(), Percent = run % 4 == 0 ? rng.NextInt(1, 6) : rng.NextInt(0, 3), FloorY = o.y - 1, Pocket = run % 4 != 0, Ledges = run % 3 == 0 || run % 8 == 5,
                AirLo = o + new int3(-30, 0, -30), AirHi = o + new int3(29, 60, 29),
            };
            var r = new HoleyResidency { Seed = rng.NextUInt(), MissingPercent = run % 5 == 0 ? 10 : 0 };
            var a = new PlayerMotor(w, r, new PlayerConfig());
            var b = new PlayerMotor(w, r, new PlayerConfig()) { DebugFullMoveTests = true };
            float3 at = origin + new float3(0.03f, run % 4 != 0 ? 0.52f : 0.02f, -0.04f);       // Pocket off: usually inside solid
            a.Teleport(at); b.Teleport(at);
            bool abilities = run % 3 != 0;
            float yaw = 0f;
            for (int f = 0; f < 120; f++)
            {
                if (f % 20 == 0) yaw = rng.NextFloat(0f, 360f);
                if (f == 40 && run % 3 == 1)                              // a block set into the body
                {
                    int3 c = CoordMath.WorldToVoxel(a.PositionM) + new int3(rng.NextInt(-2, 3), rng.NextInt(0, 12), rng.NextInt(-2, 3));
                    w.BlockLo = c; w.BlockHi = c + rng.NextInt(0, 3);
                }
                if (f == 80) { w.BlockLo = int.MaxValue; w.BlockHi = int.MinValue; }
                if (f % 45 == 30)                                         // a shove: grapple / fall speeds
                {
                    float3 v = rng.NextFloat3Direction() * rng.NextFloat(5f, 60f);
                    a.VelocityMps = v; b.VelocityMps = v;
                }
                var input = MotorInput.FromLook(new float2(rng.NextInt(-1, 2), 1f), yaw, rng.NextFloat(-30f, 30f));
                input.JumpPressed = rng.NextInt(0, 12) == 0;
                input.UpHeld = rng.NextInt(0, 2) == 0;
                input.DashPressed = rng.NextInt(0, 40) == 0;
                float dt = rng.NextFloat(0.005f, 0.05f);
                if (a.OverlapsSolid(a.PositionM)) insideFrames++;
                float3 from = a.PositionM;
                if (abilities) { a.Step(dt, input); b.Step(dt, input); }
                else { a.Step(dt, input.WishXZ, input.JumpPressed); b.Step(dt, input.WishXZ, input.JumpPressed); }

                string where = $"run {run} frame {f}";
                Assert.IsTrue(math.all(math.asuint(a.PositionM) == math.asuint(b.PositionM)), $"{where}: position {a.PositionM} vs {b.PositionM}");
                Assert.IsTrue(math.all(math.asuint(a.VelocityMps) == math.asuint(b.VelocityMps)), $"{where}: velocity");
                Assert.AreEqual(b.Grounded, a.Grounded, where);
                Assert.AreEqual(b.LastStepUpApplied, a.LastStepUpApplied, where);
                Assert.AreEqual(b.LastBlockedHorizontally, a.LastBlockedHorizontally, where);
                Assert.AreEqual(b.LastBlockedByNonResident, a.LastBlockedByNonResident, where);
                frames++;
                moved += math.distance(from, a.PositionM);
                if (a.LastStepUpApplied) stepUps++;
                if (a.LastBlockedHorizontally) blockedFrames++;
                if (a.Grounded) grounded++;
            }
        }
        TestContext.WriteLine($"{frames} frames identical, {moved:F0} m moved: grounded {grounded}, step-ups {stepUps}, blocked {blockedFrames}, started inside solid {insideFrames}");
        Assert.Greater(moved, 500f, "the bodies must really move");
        Assert.Greater(stepUps, 50);
        Assert.Greater(blockedFrames, 500);
        Assert.Greater(insideFrames, 200);
    }

    /// The ground probe's slab against the old full-body probe, for free bodies.
    [Test]
    public void GroundProbeSlab_EqualsTheFullBodyProbe_OnRandomFreeBodies()
    {
        var rng = new Unity.Mathematics.Random(27023);
        int compared = 0, on = 0;
        for (int i = 0; i < 30000; i++)
        {
            var w = new NoiseWorld { Seed = rng.NextUInt(), Percent = rng.NextInt(0, 10) };
            var m = new PlayerMotor(w, new HoleyResidency(), new PlayerConfig());
            float3 p = ((i & 1) == 0 ? float3.zero : new float3(3000f, 40f, -2500f)) + rng.NextFloat3(-20f, 20f);
            p.y = math.round(p.y * 10f) * 0.1f + (i % 3 == 0 ? 0f : i % 3 == 1 ? VoxelCollision.SkinM : rng.NextFloat(0f, 0.03f));
            if (m.OverlapsSolid(p)) continue;
            bool full = m.OverlapsSolid(p - new float3(0f, 0.02f, 0f));
            Assert.AreEqual(full, m.IsGroundedAt(p), $"case {i}: {p}");
            compared++;
            if (full) on++;
        }
        TestContext.WriteLine($"compared {compared}, on ground {on}");
        Assert.Greater(compared, 3000);
        Assert.Greater(on, 300);
    }

    // =====================================================================
    // The config poll
    // =====================================================================

    [Test]
    public void ConfigPoll_LooksTwiceASecond_NotEveryFrame()
    {
        var p = new ConfigPoll();
        int looks = 0;
        for (int f = 0; f < 600; f++) if (p.Due(100f + f / 60f)) looks++;   // 10 s at 60 fps
        Assert.LessOrEqual(looks, 21);
        Assert.GreaterOrEqual(looks, 19);
        Assert.IsTrue(p.Due(3f), "a clock that jumped back is due, not silent for 100 s");
    }

    [Test]
    public void PlayerConfig_AQuietFrameAllocatesNothing_AndAnEditIsStillSeen()
    {
        FieldInfo path = typeof(PlayerConfig).GetField("_path", BindingFlags.NonPublic | BindingFlags.Static);
        object oldPath = path.GetValue(null);
        PlayerConfig oldActive = PlayerConfig.Active;
        string tmp = Path.Combine(Path.GetTempPath(), $"PlayerConfig_270b2_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tmp, oldActive.ToJson());
            path.SetValue(null, tmp);
            PlayerConfig.PollForChange(1e6f);                              // takes the file's stamp
            PlayerConfig.ReloadIfChanged();
            Assert.That(() => { PlayerConfig.PollForChange(1e6f + 0.125f); }, Is.Not.AllocatingGCMemory(), "a frame between two looks");
            Assert.That(() => { PlayerConfig.ReloadIfChanged(); }, Is.AllocatingGCMemory(), "what every frame did before");

            var edited = oldActive.Clone();
            edited.jumpImpulseMps = oldActive.jumpImpulseMps + 1f;
            File.WriteAllText(tmp, edited.ToJson() + " ");                 // length differs even within the timestamp's grain
            Assert.IsFalse(PlayerConfig.PollForChange(1e6f + 0.25f), "not due yet");
            Assert.IsTrue(PlayerConfig.PollForChange(1e6f + 0.625f), "seen at the next look");
            Assert.AreEqual(edited.jumpImpulseMps, PlayerConfig.Active.jumpImpulseMps, 1e-4f);
        }
        finally
        {
            path.SetValue(null, oldPath);
            PlayerConfig.DebugSetActive(oldActive);
            File.Delete(tmp);
        }
    }
}
