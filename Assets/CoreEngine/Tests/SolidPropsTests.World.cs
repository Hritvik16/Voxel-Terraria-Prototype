// Assets/CoreEngine/Tests/SolidPropsTests.World.cs
//
// Task 253 (WORLD_FILL_BUDGET sec. 5 E4): the solid props ON, at the 3 densities.
//   World_PropsOn_BodiesPerProp   seed 42, 3 x 3 chunk columns (3 chunks tall round the surface) at forest_eye and
//                                savanna_eye; levels 1 / 2 / 3 vs OFF. Every changed voxel was AIR and is a prop material;
//                                the props exist and nest (a level's props are a subset of the next's). Writes THE TABLE:
//                                per prop kind, bricks touched, new CPU bricks, new GPU bodies (dense and not sealed, 201a's
//                                rule), new uniform-solid bricks, sealed share, voxels; and the region totals vs OFF
//                                (Logs/TerrainGen/props253/bodies.txt).
//   World_PropsOn_PointAndShellsAgree   level 3 at forest_eye: FarQuery's point path = the chunk bytes on every prop voxel
//                                and random points; shells 1-3 show the props, voxel = the 0.1 m voxel at the sample point.
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using TerrainGen;
using Unity.Collections;
using Unity.Mathematics;
using VoxelEngine;
using VoxelEngine.Memory;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public partial class SolidPropsTests
{
    private static byte E(byte g) => VoxelEngine.Rendering.FarField.GenToEngine(g);

    private static readonly int2 FOREST = new int2(33664, 49500), SAVANNA = new int2(20608, 49500);

    /// Engine ids a prop can write: each biome's rock and wood.
    private static HashSet<byte> PropMats()
    {
        var s = new HashSet<byte>();
        for (byte b = 0; b < GenBiome.Count; b++) { s.Add(E(Props.Rock(b))); s.Add(E(Trees.Wood(b))); }
        return s;
    }

    /// The 3 x 3 chunk columns round p, each 3 chunks tall round its centre column's surface chunk.
    private static int3[] Region(TerrainGenChunkSource src, int2 p, out int2 lo, out int2 hi)
    {
        var spec = src.Spec; var view = src.Map.View; var o = src.O;
        var l = new List<int3>();
        int2 c0 = p >> 7;
        lo = (c0 - 1) << 7; hi = ((c0 + 2) << 7) - 1;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int2 c = c0 + new int2(dx, dz);
            int x = (c.x << 7) + 64, z = (c.y << 7) + 64;
            int y = ShapeField.Sample(in spec, in view, in o, x, z, 1).height >> 7;
            for (int dy = -1; dy <= 1; dy++) l.Add(new int3(c.x, y + dy, c.y));
        }
        return l.ToArray();
    }

    private struct PropInfo { public Tree t; public TreePrim p0, p1; }

    /// Every prop touching [lo, hi] (columns), exactly as the chunk pass gathers it.
    private static List<PropInfo> PropsIn(TerrainGenChunkSource src, int2 lo, int2 hi)
    {
        var res = new List<PropInfo>();
        var ts = src.PropsAround(lo.x, lo.y, hi.x, hi.y, out var prims);
        foreach (var t in ts)
            res.Add(new PropInfo { t = t, p0 = prims[t.prim0], p1 = t.primCount > 1 ? prims[t.prim0 + 1] : default });
        return res;
    }

    private static bool PropContains(in PropInfo p, int3 v)
    {
        if (math.any(v < p.t.lo) || math.any(v > p.t.hi)) return false;
        if (Trees.Contains(in p.p0, v)) return true;
        return p.t.primCount > 1 && Trees.Contains(in p.p1, v);
    }

    /// 201a's rule on a generated chunk: an inner brick (1..14 on every axis) whose 10^3 box is all seal-solid.
    private static bool[] Sealed(Gen g)
    {
        var s = new bool[4096];
        for (int bi = 0; bi < 4096; bi++)
        {
            if (!g.dense[bi]) continue;
            int bx = bi & 15, by = (bi >> 4) & 15, bz = bi >> 8;
            if (bx == 0 || by == 0 || bz == 0 || bx == 15 || by == 15 || bz == 15) continue;
            bool ok = true;
            for (int z = bz * 8 - 1; z <= bz * 8 + 8 && ok; z++)
            for (int y = by * 8 - 1; y <= by * 8 + 8 && ok; y++)
            for (int x = bx * 8 - 1; x <= bx * 8 + 8; x++)
                if (!TerrainClipmap.IsSealSolid(g.v[TerrainGenChunkSource.Index(x, y, z)])) { ok = false; break; }
            s[bi] = ok;
        }
        return s;
    }

    private sealed class Tally
    {
        public long props, prims, bricks, newCpu, newGpu, newUniform, sealedNew, wasDense, voxels;
    }

    [Test, Category("Slow")]
    public void World_PropsOn_BodiesPerProp()
    {
        using var src = Source();
        Assert.AreEqual(0, src.Spec.solidProps, "props must be OFF by default");
        var mats = PropMats();
        byte air = E(GenMat.Air);
        var sb = new StringBuilder();
        sb.AppendLine("Task 253: solid props, seed 42. Region = 3 x 3 chunk columns x 3 chunks round the surface (38.4 m square).");
        sb.AppendLine("Per prop (props whose AABB lies inside the region's columns): bricks = 8^3 bricks holding a voxel it wrote;");
        sb.AppendLine("newCPU = bricks it turned from uniform to dense (a new CPU pool brick AND, unless sealed, a new GPU body);");
        sb.AppendLine("newGPU = dense and NOT sealed (201a: inner brick, 10^3 box all seal-solid) where OFF was not a body;");
        sb.AppendLine("uniform = bricks it filled completely (uniform solid: no brick, no body); wasDense = bricks already dense (no new body).");
        sb.AppendLine("Region totals = every brick of the region ON - OFF (includes edge props and sealing a prop adds or removes).");
        sb.AppendLine();
        foreach (var (name, p) in new[] { ("forest_eye", FOREST), ("savanna_eye", SAVANNA) })
        {
            var cs = Region(src, p, out int2 lo, out int2 hi);
            src.SetSolidProps(0);
            var off = new Gen[cs.Length]; var offSealed = new bool[cs.Length][];
            for (int i = 0; i < cs.Length; i++) { off[i] = new Gen(src, cs[i]); offSealed[i] = Sealed(off[i]); }
            long offCpu = 0, offGpu = 0;
            for (int i = 0; i < cs.Length; i++) for (int bi = 0; bi < 4096; bi++) if (off[i].dense[bi]) { offCpu++; if (!offSealed[i][bi]) offGpu++; }
            sb.AppendLine($"== {name} ({p.x / 10f:F1}, {p.y / 10f:F1} m): OFF CPU bricks {offCpu:N0}, GPU bodies {offGpu:N0} (sealed {offCpu - offGpu:N0})");
            sb.AppendLine("  level kind      props prims  bricks/prop newCPU/prop newGPU/prop uniform/prop wasDense/prop sealed%  voxels/prop");
            List<PropInfo> prevProps = null;
            for (byte level = 1; level <= 3; level++)
            {
                src.SetSolidProps(level);
                var props = PropsIn(src, lo, hi);
                if (prevProps != null)
                    foreach (var q in prevProps)
                        Assert.IsTrue(props.Exists(r => r.t.cellX == q.t.cellX && r.t.cellZ == q.t.cellZ && r.t.lo.Equals(q.t.lo)),
                                      $"{name} level {level}: the prop of cell ({q.t.cellX}, {q.t.cellZ}) at level {level - 1} is gone");
                prevProps = props;
                var inside = new List<int>();
                for (int k = 0; k < props.Count; k++)
                {
                    var t = props[k].t;
                    if (t.lo.x >= lo.x && t.hi.x <= hi.x && t.lo.z >= lo.y && t.hi.z <= hi.y) inside.Add(k);
                }
                var tal = new[] { new Tally(), new Tally() };
                foreach (int k in inside) { var t = props[k].t; tal[t.shape & 1].props++; tal[t.shape & 1].prims += t.primCount; }
                long onCpu = 0, onGpu = 0, bad = 0, changed = 0, unattributed = 0;
                for (int i = 0; i < cs.Length; i++)
                {
                    var on = new Gen(src, cs[i]);
                    var onSealed = Sealed(on);
                    int3 org = cs[i] << 7;
                    for (int bi = 0; bi < 4096; bi++)
                    {
                        if (on.dense[bi]) { onCpu++; if (!onSealed[bi]) onGpu++; }
                        int bx = bi & 15, by = (bi >> 4) & 15, bz = bi >> 8;
                        int firstChanged = -1, nChanged = 0;
                        for (int z = 0; z < 8; z++) for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                        {
                            int idx = TerrainGenChunkSource.Index(bx * 8 + x, by * 8 + y, bz * 8 + z);
                            byte a = off[i].v[idx], b = on.v[idx];
                            if (a == b) continue;
                            if (a != air || !mats.Contains(b)) bad++;
                            if (firstChanged < 0) firstChanged = idx;
                            nChanged++;
                        }
                        if (firstChanged < 0) continue;
                        changed += nChanged;
                        int3 v = org + new int3(firstChanged & 127, firstChanged >> 14, (firstChanged >> 7) & 127);
                        int owner = -1;
                        foreach (int k in inside) if (PropContains(props[k], v)) { owner = k; break; }
                        if (owner < 0) { unattributed++; continue; }
                        var T = tal[props[owner].t.shape & 1];
                        T.bricks++; T.voxels += nChanged;
                        bool offBody = off[i].dense[bi] && !offSealed[i][bi];
                        bool onBody = on.dense[bi] && !onSealed[bi];
                        if (off[i].dense[bi]) T.wasDense++;
                        if (!off[i].dense[bi] && on.dense[bi]) T.newCpu++;
                        if (onBody && !offBody) T.newGpu++;
                        if (!on.dense[bi] && on.v[firstChanged] != air) T.newUniform++;
                        if (on.dense[bi] && onSealed[bi] && !off[i].dense[bi]) T.sealedNew++;
                    }
                }
                Assert.AreEqual(0, bad, $"{name} level {level}: a prop changed a non-air voxel or wrote a non-prop material");
                for (int kind = 0; kind < 2; kind++)
                {
                    var T = tal[kind];
                    double n = math.max(1, T.props);
                    double sealedPct = T.newCpu > 0 ? 100.0 * T.sealedNew / T.newCpu : 0;
                    sb.AppendLine($"  {level,5} {(kind == 0 ? "boulder" : "log"),-8}{T.props,6}{T.prims,6}{T.bricks / n,12:F1}{T.newCpu / n,12:F1}" +
                                  $"{T.newGpu / n,12:F1}{T.newUniform / n,13:F1}{T.wasDense / n,14:F1}{sealedPct,8:F1}{T.voxels / n,12:F0}");
                }
                long allProps = tal[0].props + tal[1].props;
                sb.AppendLine($"        region: props anchored or reaching in {props.Count}, inside {allProps}; CPU bricks {onCpu - offCpu:+#,0;-#,0;0} " +
                              $"({100.0 * (onCpu - offCpu) / offCpu:+0.0;-0.0}%), GPU bodies {onGpu - offGpu:+#,0;-#,0;0} ({100.0 * (onGpu - offGpu) / offGpu:+0.0;-0.0}%); " +
                              $"prop voxels {changed:N0}; bricks from edge props {unattributed}");
                if (level == 2) Assert.Greater(allProps, 0, $"{name}: no prop inside the region at level 2");
                if (level == 2)   // where they are (QA poses for the stills)
                    foreach (int k in inside)
                    {
                        var t = props[k].t;
                        sb.AppendLine($"          {((t.shape & 1) == 0 ? "boulder" : "log"),-7} root ({t.root.x / 10f:F1}, {t.root.y / 10f:F1}, {t.root.z / 10f:F1}) m, " +
                                      $"size {(t.hi.x - t.lo.x + 1) / 10f:F1} x {(t.hi.y - t.lo.y + 1) / 10f:F1} x {(t.hi.z - t.lo.z + 1) / 10f:F1} m, {t.primCount} prims");
                    }
                if (level == 3 && name == "forest_eye")
                {
                    Assert.Greater(tal[0].props, 0, "forest_eye level 3: no boulder");
                    Assert.Greater(tal[1].props, 0, "forest_eye level 3: no log");
                }
            }
            sb.AppendLine();
        }
        src.SetSolidProps(0);
        string dir = "Logs/TerrainGen/props253";
        Directory.CreateDirectory(dir);
        File.WriteAllText($"{dir}/bodies.txt", sb.ToString());
        UnityEngine.Debug.Log("[props] bodies per prop\n" + sb);
    }

    private sealed class Empty : System.IDisposable
    {
        private readonly BrickDataPool _pool = new BrickDataPool(16);
        public readonly ChunkStore store;
        public Empty() { store = new ChunkStore(_pool, new ChunkHandleAllocator(1)); }
        public void Dispose() => _pool.Dispose();
    }

    [Test, Category("Slow"), Category("Nightly")]   // task 263 (Q-259 (A)): >= 25 s in SUITE=all -> Nightly
    public void World_PropsOn_PointAndShellsAgree()
    {
        using var src = Source();
        src.SetSolidProps(3);
        try
        {
            var mats = PropMats();
            var cs = Region(src, FOREST, out int2 lo, out int2 hi);
            var props = PropsIn(src, lo, hi);
            Assert.Greater(props.Count, 0, "no props at forest_eye");
            var on = new Dictionary<int3, byte[]>();
            foreach (var c in cs) on[c] = new Gen(src, c).v;
            var rng = new Unity.Mathematics.Random(253u);
            var pts = new List<int3>(); var want = new List<byte>();
            int propVox = 0;
            foreach (var kv in on)
            {
                int3 o = kv.Key << 7; var a = kv.Value;
                for (int i = 0; i < a.Length; i++)
                {
                    if (!mats.Contains(a[i]) || (i & 3) != 0) continue;
                    int3 v = o + new int3(i & 127, i >> 14, (i >> 7) & 127);
                    bool isProp = false;
                    foreach (var p in props) if (PropContains(p, v)) { isProp = true; break; }
                    if (!isProp) continue;   // a tree trunk or ground rock of the same id
                    pts.Add(v); want.Add(a[i]); propVox++;
                }
                for (int k = 0; k < 2000; k++)
                {
                    int3 l = rng.NextInt3(new int3(0), new int3(128));
                    pts.Add(o + l); want.Add(a[TerrainGenChunkSource.Index(l.x, l.y, l.z)]);
                }
            }
            Assert.Greater(propVox, 0, "no prop voxel in the chunks");
            using (var empty = new Empty())
            using (var fq = new FarQuery(empty.store, empty.store, src, EditOpLog.InMemory(42u), null, 42u))
            {
                var p = new NativeArray<int3>(pts.ToArray(), Allocator.TempJob);
                var res = new NativeArray<byte>(pts.Count, Allocator.TempJob);
                try
                {
                    fq.GetVoxels(p, res);
                    int badN = 0; string first = null;
                    for (int i = 0; i < pts.Count; i++)
                        if (want[i] != res[i]) { badN++; first ??= $"point {pts[i]}: FarQuery {res[i]} != chunk {want[i]}"; }
                    Assert.AreEqual(0, badN, first);
                }
                finally { p.Dispose(); res.Dispose(); }
            }

            // shells 1-3: above the ground, a prop voxel at the sample point = the 0.1 m voxel there
            src.ShellFill = false;   // compare the generator's voxels (the fill may flatten a buried mixed brick)
            var log = new StringBuilder($"forest_eye level 3: {props.Count} props, point path {pts.Count} points equal ({propVox} prop voxels)\n");
            using var sc = new TerrainGenChunkSource.ShellChunk();
            int3 centre = new int3(FOREST.x, cs[13].y << 7, FOREST.y);
            for (int k = 1; k <= 4; k++)
            {
                int3 sc3 = centre >> (7 + k);
                src.GenerateShellChunk(k, sc3, sc);
                int3 origin = sc3 << (7 + k);
                int half = (1 << (k - 1)) - 1;
                int compared = 0, propIn = 0, bad = 0;
                for (int z = 0; z < 128; z++)
                for (int x = 0; x < 128; x++)
                {
                    int gx = origin.x + (x << k) + half, gz = origin.z + (z << k) + half;
                    int ground = sc.GroundY(x, z);
                    for (int y = 0; y < 128; y++)
                    {
                        int gy = origin.y + (y << k) + half;
                        if (gy <= ground) continue;
                        int3 f = new int3(gx, gy, gz);
                        if (!on.TryGetValue(f >> 7, out var fine)) continue;
                        int3 l = f & 127;
                        byte w1 = fine[TerrainGenChunkSource.Index(l.x, l.y, l.z)], got = sc.Get(x, y, z);
                        bool pw = false;
                        if (mats.Contains(w1) || mats.Contains(got)) foreach (var p in props) if (PropContains(p, f)) { pw = true; break; }
                        if (!pw) continue;
                        compared++;
                        if (mats.Contains(got)) propIn++;
                        if (w1 != got) bad++;
                    }
                }
                log.AppendLine($"  shell {k}: {compared} prop sample voxels compared, {propIn} prop voxels in the shell chunk, {bad} differ, PropCount {sc.PropCount}");
                if (k <= Props.MAX_SHELL)
                {
                    Assert.AreEqual(0, bad, $"shell {k}: a prop voxel differs from the 0.1 m voxel at its sample");
                    Assert.Greater(propIn, 0, $"shell {k} shows no prop");
                }
                else Assert.AreEqual(0, sc.PropCount, $"shell {k} > MAX_SHELL gathered props");
            }
            src.ShellFill = true;
            Directory.CreateDirectory("Logs/TerrainGen/props253");
            File.WriteAllText("Logs/TerrainGen/props253/agree.txt", log.ToString());
            UnityEngine.Debug.Log("[props] " + log);
        }
        finally { src.SetSolidProps(0); }
    }
}
