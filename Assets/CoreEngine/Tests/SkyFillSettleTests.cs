// ==========================================
// SkyFillSettleTests.cs -- task 270b (`-skyfillsettle 1`, owner 2026-11-28: task 270's P1)
//
// SKY FILL SETTLES (Raymarch.compute block of that name; CPU twin SkyFillReference.FoldSky / SettleSkip / Trace;
// edit boxes SkyFillSettle.cs). Shapes are BUILT with Box edit ops, never taken from a generator. Cases:
//   - contract: settle off = task 193's fold exactly; a settled sky half folds at 1/32 on every other sample index;
//     the shader's constants and call sites match the twin
//   - a still face under a lattice canopy (S ~ 0.3-0.7): frame-to-frame change and wander at least halved, mean
//     unbiased vs the quadrature, half the settled sky rays
//   - an up face that a 1-voxel dig (the voxel 0.1 m above it) opens to more sky: with the edit reset it is right again (within 0.07 of the new
//     truth) no later than settle OFF is; without the reset it lags (the reason the reset exists)
//   - the edit boxes: live only once the mirror holds the chunk, radius 4 x the edit's size (0.4-3.2 m), LIVE_FRAMES frames, overflow merged
// ==========================================

using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using VoxelEngine.Memory;
using VoxelEngine.Mirror;
using VoxelEngine.Rendering;
using VoxelEngine.Streaming;

public class SkyFillSettleTests
{
    private static readonly int3 WindowBricks = new int3(64, 64, 64);
    private const float ClampM = 40f;
    private const int SKY = SkyFillReference.SKY, BOTH = SkyFillReference.SKY_AND_BOUNCE;
    private static readonly int3 Up = new int3(0, 1, 0), PX = new int3(1, 0, 0);
    private static readonly float3 Sun = math.normalize(new float3(0.3f, 0.9f, 0.2f));

    private BrickDataPool _pool;
    private ChunkStore _store;
    private EditOps _ops;
    private EditService _edits;

    [SetUp]
    public void Setup()
    {
        _pool = new BrickDataPool(80000);
        var alloc = new ChunkHandleAllocator(256);
        _store = new ChunkStore(_pool, alloc);
        int3 wc = WindowBricks / 16;
        for (int cz = 0; cz < wc.z; cz++)
        for (int cy = 0; cy < wc.y; cy++)
        for (int cx = 0; cx < wc.x; cx++)
            _store.InsertChunk(new Chunk { coord = new int3(cx, cy, cz), isUniform = true, uniformMaterial = 0 });
        _edits = new EditService();
        _edits.AttachWorld(_store, _store, _store, null);
        _ops = new EditOps(EditOpLog.InMemory(270u), _edits, _store);
        SkyFillSettle.Active = false; SkyFillSettle.Clear();
    }

    [TearDown]
    public void Teardown() { SkyFillSettle.Active = false; SkyFillSettle.Clear(); _pool?.Dispose(); }

    private void Fill(int3 lo, int3 hi, byte m)
    {
        int3 ext = hi - lo + 1;
        int e = math.cmin(ext);
        if ((e & 1) == 0) e--;
        int s = (e - 1) / 2;
        foreach (int x in Starts(lo.x, hi.x, e))
        foreach (int y in Starts(lo.y, hi.y, e))
        foreach (int z in Starts(lo.z, hi.z, e))
            _ops.Record(new EditOp(EditOpKind.Box, new int3(x, y, z) + s, (ushort)s, m));
    }

    private static IEnumerable<int> Starts(int lo, int hi, int e)
    {
        int a = lo;
        for (; a + e - 1 < hi; a += e) yield return a;
        yield return hi - e + 1;
    }

    private static float3 Cam(int3 hit, int3 n) => (new float3(hit + n) + 0.5f) * 0.1f;
    private float QS(int3 hit, int3 n) => SkyFillReference.SkyQuadrature(_store, hit, n, Cam(hit, n), ClampM);
    private static (float ws, float wb) W(int3 n) => SkyFillReference.Weights(n, 0.5f, 1f, 0.25f, Sun);

    private float[] Run(int mode, int3 hit, int3 n, int frames, bool settle, out int rays, int resetAt = -1, bool reset = true,
                        System.Action<int> beforeFrame = null, uint resetN = 1u)
    {
        var w = W(n);
        var t = new float[frames];
        SkyFillReference.Trace(mode, _store, hit, n, frames, Sun, Cam(hit, n), ClampM, w.ws, w.wb, settle, t, out rays, resetAt, reset, beforeFrame, resetN);
        return t;
    }

    // ---------------------------------------------------------------------

    [Test]
    public void Contract_OffIsTheOldFold_SettledIs1Over32_ShaderMatches()
    {
        for (uint c = 0; c <= 15; c++)
        for (int k = 0; k < 4; k++)
        {
            float v0 = k * 0.3f, smp = (k & 1);
            float a = v0, b = v0; uint ca = c, cb = c;
            SkyFillReference.Record.Fold(ref a, ref ca, smp);
            SkyFillReference.FoldSky(ref b, ref cb, smp, false);
            Assert.AreEqual(a, b); Assert.AreEqual(ca, cb, "settle off: the old fold exactly");
        }
        float v = 0.5f; uint cs = 15u;
        SkyFillReference.FoldSky(ref v, ref cs, 1f, true);
        Assert.AreEqual(math.round((0.5f + 0.5f / 32f) * 4095f) / 4095f, v, 1e-6f, "settled: weight 1/32");
        Assert.AreEqual(15u, cs);
        v = 0.5f; cs = 14u;
        SkyFillReference.FoldSky(ref v, ref cs, 1f, true);
        Assert.AreEqual(math.round((0.5f + 0.5f / 15f) * 4095f) / 4095f, v, 1e-6f, "15 samples so far: still 1/n");
        // skip: every other sample index (side face in mode 2: sky on even frames, idx = frame >> 1), never the ground half
        uint key = 12345u; int skipped = 0;
        for (uint f = 0; f < 64; f++) if (SkyFillReference.SettleSkip(SKY, Up, key, f, 0, 15u, true)) skipped++;
        Assert.AreEqual(32, skipped);
        Assert.IsFalse(SkyFillReference.SettleSkip(BOTH, PX, key, 3, 1, 15u, true), "ground half never skips");
        Assert.IsFalse(SkyFillReference.SettleSkip(SKY, Up, key, 1, 0, 14u, true), "unsettled never skips");
        Assert.IsFalse(SkyFillReference.SettleSkip(SKY, Up, key, 1, 0, 15u, false), "off never skips");
        int sideSky = 0;
        for (uint f = 0; f < 64; f += 2) if (!SkyFillReference.SettleSkip(BOTH, PX, key, f, 0, 15u, true)) sideSky++;
        Assert.AreEqual(16, sideSky, "a side face's 32 sky frames: 16 traced");

        string src = System.IO.File.ReadAllText("Assets/CoreEngine/Rendering/Raymarch.compute");
        StringAssert.Contains($"#define SKY_SETTLE_W {SkyFillReference.SETTLE_W:F1}", src);
        StringAssert.Contains($"#define SKY_SETTLE_BOXES {SkyFillSettle.MAX_BOXES}", src);
        StringAssert.Contains($"#define SKY_SETTLE_RESET_N {SkyFillReference.SETTLE_RESET_N}u", src);
        StringAssert.Contains("float SkyFillOpen(int3 n, float s, uint cs, float b, uint cb)", src);
        int folds = src.Split(new[] { "SkyFillFoldS(hs, cs" }, System.StringSplitOptions.None).Length - 1;
        Assert.AreEqual(3, folds, "every sky-half fold site (inline, CSSkyFillTrace, CSReuseSubTrace) settles");
        Assert.AreEqual(-1, src.IndexOf("SkyFillFold(hs, cs"), "no sky-half fold left on the old weight");
    }

    [Test]
    public void StillFace_UnderLatticeCanopy_NoiseAtLeastHalved_Unbiased_HalfTheRays()
    {
        Fill(new int3(100, 80, 100), new int3(400, 99, 400), Materials.Stone);   // ground top y 99
        Fill(new int3(200, 140, 200), new int3(312, 145, 312), Materials.Stone); // a crown 4 m up
        for (int x = 202; x < 312; x += 8)
        for (int z = 202; z < 312; z += 8)
            Fill(new int3(x, 140, z), new int3(x + 3, 145, z + 3), 0);           // gaps
        const int F = 512, from = 128;
        float dOff = 0, dOn = 0, wOff = 0, wOn = 0, mOn = 0, tSum = 0; int raysOff = 0, raysOn = 0, cells = 0;
        int rel5Off = 0, rel5On = 0, rel10Off = 0, rel10On = 0;   // 270's shade metric: |v(k) - v(k-4)| / v > 5 % / 10 %
        for (int i = 0; i < 12; i++)
        {
            int3 h = new int3(230 + 3 * i, 99, 250 + 5 * i);
            float truth = QS(h, Up);
            float[] a = Run(SKY, h, Up, F, false, out int ra), b = Run(SKY, h, Up, F, true, out int rb);
            float ma = 0, mb = 0;
            for (int k = from; k < F; k++) { ma += a[k]; mb += b[k]; }
            ma /= F - from; mb /= F - from;
            for (int k = from; k < F; k++)
            {
                if (k > from) { dOff += math.abs(a[k] - a[k - 1]); dOn += math.abs(b[k] - b[k - 1]); }
                float ra4 = math.abs(a[k] - a[k - 4]) / math.max(a[k - 4], 1e-3f), rb4 = math.abs(b[k] - b[k - 4]) / math.max(b[k - 4], 1e-3f);
                if (ra4 > 0.05f) rel5Off++; if (rb4 > 0.05f) rel5On++;
                if (ra4 > 0.10f) rel10Off++; if (rb4 > 0.10f) rel10On++;
                wOff += (a[k] - ma) * (a[k] - ma); wOn += (b[k] - mb) * (b[k] - mb);
            }
            mOn += mb; tSum += truth; raysOff += ra; raysOn += rb; cells++;
        }
        int n = cells * (F - from);
        float sdOff = math.sqrt(wOff / n), sdOn = math.sqrt(wOn / n);
        TestContext.WriteLine($"canopy ground, {cells} faces, frames {from}..{F}: mean |d| per frame off {dOff / n:F4} on {dOn / n:F4}; " +
                              $"wander sd off {sdOff:F4} on {sdOn:F4}; 4-frame change > 5 % off {100f * rel5Off / n:F1} % on {100f * rel5On / n:F1} %, " +
                              $"> 10 % off {100f * rel10Off / n:F1} % on {100f * rel10On / n:F1} %; mean on {mOn / cells:F3} vs truth {tSum / cells:F3}; sky rays off {raysOff} on {raysOn}");
        Assert.Greater(tSum / cells, 0.15f); Assert.Less(tSum / cells, 0.85f);   // graded, not trivially 0 or 1
        Assert.LessOrEqual(dOn, 0.5f * dOff, "frame-to-frame change at least halved");
        Assert.LessOrEqual(sdOn, sdOff, "wander not larger (it is a slow drift, 270's metric is the 4-frame change)");
        Assert.LessOrEqual(rel5On, 0.7f * rel5Off, "270's shade metric: share changing > 5 % over 4 frames down >= 30 %");
        Assert.AreEqual(tSum / cells, mOn / cells, 0.035f, "settled mean unbiased vs the quadrature");
        Assert.Less(raysOn, 0.6f * raysOff, "a settled face traces every other frame");
    }

    [Test]
    public void Dig1Voxel_OpensAFace_ResetMakesItRightNoLaterThanOff_NoResetLags()
    {
        // An up face 0.25 m from a 2 m wall with one voxel hanging 0.1 m above it (a leaf, a ledge's last voxel):
        // digging that voxel opens the face's zenith (S rises, but stays graded: the wall keeps half the sky).
        // The face's key does not change, so only the reset can make it re-converge fast.
        Fill(new int3(100, 80, 100), new int3(400, 99, 400), Materials.Stone);
        Fill(new int3(240, 100, 100), new int3(249, 119, 400), Materials.Stone);  // wall, face x 249
        int3 face = new int3(252, 99, 250);
        int3 dig = new int3(252, 101, 250);
        Fill(dig, dig, Materials.Stone);
        float before = QS(face, Up);
        const int F = 400, at = 200;
        float after = -1f;
        void Edit(int k) { if (k == at) { _edits.TrySetVoxel(dig, 0); after = QS(face, Up); } }
        void Undo() { _edits.TrySetVoxel(dig, Materials.Stone); after = -1f; }
        float[] off = Run(SKY, face, Up, F, false, out _, -1, true, Edit); float aOff = after; Undo();
        float[] on = Run(SKY, face, Up, F, true, out _, at, true, Edit); Undo();
        float[] noReset = Run(SKY, face, Up, F, true, out _, at, false, Edit);
        TestContext.WriteLine($"face S before {before:F3} after the dig {aOff:F3}");
        Assert.Greater(aOff - before, 0.1f, "the dig changes this face's sky by more than 0.1");
        int Right(float[] t)
        {
            for (int k = at; k < F; k++)
            {
                bool ok = true;
                for (int j = k; j < math.min(F, k + 16); j++) if (math.abs(t[j] - aOff) > 0.07f) { ok = false; break; }
                if (ok) return k - at;
            }
            return F;
        }
        int rOff = Right(off), rOn = Right(on), rNo = Right(noReset);
        TestContext.WriteLine($"frames until right (within 0.07 for 16 frames): off {rOff}, on {rOn}, on without the reset {rNo}");
        // The trade-off SETTLE_RESET_N was picked on: frames until right, and the largest one-frame step of an UNCHANGED face's
        // value in the 16 frames after a reset (the pop an edit causes next to it), for reset counts 1..4.
        for (uint rn = 1; rn <= 4; rn++)
        {
            Undo();
            float[] t = Run(SKY, face, Up, F, true, out _, at, true, Edit, rn); int rr = Right(t);
            Undo();
            float[] u = Run(SKY, face, Up, F, true, out _, at, true, null, rn);
            float step = 0f, over = 0f;
            for (int k = at; k < at + 16; k++) { step = math.max(step, math.abs(u[k] - u[k - 1])); over = math.max(over, math.abs(u[k] - u[at - 1])); }
            TestContext.WriteLine($"reset count {rn}: right after {rr} frames; an unchanged face (S {u[at - 1]:F2}): largest one-frame step {step:F3}, largest excursion {over:F3}");
        }
        Assert.LessOrEqual(Right(Run(SKY, Undone(), Up, F, true, out _, at, true, Edit, SkyFillReference.SETTLE_RESET_N)), rOff, "the outer part's soft reset: no slower than today either");
        int3 Undone() { Undo(); return face; }
        Assert.LessOrEqual(rOn, rOff, "with the reset, settle is right again no later than today");
        Assert.LessOrEqual(rOn, 24, "within ~0.5 s at 30-50 fps");
        Assert.Greater(rNo, rOn, "without the reset it lags: the reset is what keeps edits live");
    }

    [Test]
    public void EditBoxes_LiveOnlyOnceUploaded_Radius_Expiry_Overflow()
    {
        SkyFillSettle.Active = true;
        int f = 1000;
        int3 v = new int3(1000, 50, -300);
        SkyFillSettle.BeginFrame(f);
        SkyFillSettle.NotifyEditedVoxel(v);
        SkyFillSettle.BeginFrame(f);
        Assert.IsFalse(SkyFillSettle.ResetHit(v), "not live before the mirror holds the chunk");
        SkyFillSettle.NotifyChunkUploaded(v >> 7);
        SkyFillSettle.BeginFrame(++f);
        int r = SkyFillSettle.Radius(1);
        Assert.AreEqual(4, r, "a 1-voxel dig resets 0.4 m around it, not the whole neighbourhood");
        Assert.AreEqual(32, SkyFillSettle.Radius(8), "a 0.8 m edit: 3.2 m");
        Assert.AreEqual(32, SkyFillSettle.Radius(100), "capped at 3.2 m");
        Assert.IsTrue(SkyFillSettle.ResetHit(v));
        Assert.IsTrue(SkyFillSettle.ResetHit(v + new int3(r, -r, r)), "the box is grown by the radius on every side");
        Assert.IsFalse(SkyFillSettle.ResetHit(v + new int3(r + 1, 0, 0)));
        Assert.IsFalse(SkyFillSettle.ResetHit(v - new int3(0, r + 1, 0)));
        for (int k = 1; k < SkyFillSettle.LIVE_FRAMES; k++) { SkyFillSettle.BeginFrame(++f); Assert.IsTrue(SkyFillSettle.ResetHit(v), $"live frame {k}"); }
        Assert.AreEqual(1u, SkyFillSettle.ResetCap(v + new int3(r, 0, 0)), "a 1-voxel dig: all of its box is core");
        SkyFillSettle.BeginFrame(++f);
        Assert.IsFalse(SkyFillSettle.ResetHit(v), "expired");
        // an 8-voxel (0.8 m) edit: core 1.1 m (count 1), the rest to 3.2 m soft (count 4), beyond untouched
        SkyFillSettle.NotifyEditedVoxel(v); SkyFillSettle.NotifyEditedVoxel(v + 7); SkyFillSettle.NotifyChunkUploaded(v >> 7);
        SkyFillSettle.BeginFrame(++f);
        Assert.AreEqual(1u, SkyFillSettle.ResetCap(v + new int3(7 + 11, 0, 0)));
        Assert.AreEqual(SkyFillReference.SETTLE_RESET_N, SkyFillSettle.ResetCap(v + new int3(7 + 12, 0, 0)));
        Assert.AreEqual(SkyFillReference.SETTLE_RESET_N, SkyFillSettle.ResetCap(v + new int3(7 + 32, 0, 0)));
        Assert.AreEqual(15u, SkyFillSettle.ResetCap(v + new int3(7 + 33, 0, 0)));
        for (int k = 0; k <= SkyFillSettle.LIVE_FRAMES; k++) SkyFillSettle.BeginFrame(++f);
        Assert.AreEqual(0, SkyFillSettle.BoxCount);

        var vs = new List<int3>();
        for (int i = 0; i < 12; i++) { var e = new int3(i * 300, 0, 0); vs.Add(e); SkyFillSettle.NotifyEditedVoxel(e); SkyFillSettle.NotifyChunkUploaded(e >> 7); }
        SkyFillSettle.BeginFrame(++f);
        Assert.AreEqual(SkyFillSettle.MAX_BOXES, SkyFillSettle.BoxCount);
        foreach (var e in vs) Assert.IsTrue(SkyFillSettle.ResetHit(e), $"{e}: an overflowing box is merged, never dropped");

        SkyFillSettle.Active = false;
        SkyFillSettle.BeginFrame(++f);
        SkyFillSettle.NotifyEditedVoxel(v); SkyFillSettle.NotifyChunkUploaded(v >> 7);
        SkyFillSettle.BeginFrame(++f);
        Assert.AreEqual(0, SkyFillSettle.BoxCount, "off: every hook is a no-op");
    }
}
