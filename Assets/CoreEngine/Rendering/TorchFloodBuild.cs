// ==========================================
// Assets/CoreEngine/Rendering/TorchFloodBuild.cs
//
// Task 165 (TORCH_LIGHT_PLAN.md step L3; owner doc Q101 1 (a) + 2 (a)): the
// INCREMENTAL torch flood. TorchFloodPool drives it; this file is the data and
// the Burst jobs.
//
// THE QUANTITY is task 157's (LightFloodReference header): per torch t the
// cheapest valid 4/6/7 chamfer path d_t(v) through air with no corner cutting;
// light_c(v) = max over torches of max(0, seed_c(t) - d_t(v)). The GPU form is
// task 158's (TorchFlood.hlsl): 0.2 m mixed cells (per-channel max of the cell's
// voxels; a SPLIT cell escapes to its 8 voxels) and 0.4 m air-brick cells.
//
// WHY PER-TORCH CACHES. Max over torches is not invertible, so removing torch A
// from the combined field needs the other torches' values. Each torch keeps its
// OWN flood, already in the GPU's compressed form, as a min path cost (one
// ushort per cell, not RGB light): a mixed cell = min d over its voxels, an
// escaped cell = its 8 voxels' d, an air cell = min d over its 2x2x2 centre.
// Because light = seed - d is monotone and the cells are MAXES (min of d), the
// combined cell = max over torches of (seed - cell d) EXACTLY. (Task 158 stored an
// air cell as the MEAN of its 8 centre voxels; a mean of a max does not
// decompose, so L3 stores the max: at most one corner move, 7 levels, brighter;
// TorchFloodPool.Encode uses the same rule, so the oracle path and this one agree
// byte for byte.) An edit re-floods only the torches whose box it touches; a
// changed torch re-merges only the bricks it lit before or lights now.
//
// "DIRECT" BRICKS (pure-air bricks flooded as a unit). d_t(v) >= C(v - t), the
// closed-form chamfer distance (4 |hi| + 2 |mid| + |lo|). If an all-air brick B
// has every voxel of bbox(t, v) open for every v in B (checked at brick level by
// a summed-area table of not-all-air bricks, plus 27 sign cases inside the
// torch's own brick), the monotone chamfer path is valid, so d = C exactly: no
// search and no storage, one bit. Only the rest is searched (Dial's buckets, as
// the oracle), seeded from the direct bricks' faces that touch it. Outdoors that
// is the slab between the ground and the torch's brick layer.
//
// SINGLE WRITER. Snapshot() runs on the MAIN thread: it reads ChunkStore into a
// scratch the job then owns (brick kinds + 1 bit per voxel of mixed bricks).
// FloodBrickJob (worker) reads only that scratch and writes only its own outputs.
// MergeJob (worker) reads immutable caches, writes its own output. ApplyJob runs
// on the main thread (Burst .Run) and is the only writer of the union.
// ==========================================

using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using VoxelEngine.Memory;

namespace VoxelEngine.Rendering
{
    /// One torch's flood in the compressed form, as min path cost per cell.
    public sealed unsafe class TorchFloodCache : IDisposable
    {
        public const ushort NONE = 0x7FFF, ESC = 0x8000;
        public int3 torch, lo, db;          // lo: box origin voxel (brick aligned); db: box dims in bricks
        public uint seed; public int top;
        public long serial;
        public NativeList<ulong> direct;    // bit per dense box brick: lit and d = C(v - t) exactly
        public NativeList<int> keys;        // sorted dense box brick indices of the stored lit bricks
        public NativeList<uint> entries;    // kind << 30 | offset into data
        public NativeList<ushort> data;     // air: 8 cells; mixed: 64 cells (ESC | k) + 8 per escape
        public int reached, directBricks, storedBricks, escapes, seeds;
        public double floodMs;

        public TorchFloodCache()
        {
            direct = new NativeList<ulong>(0, Allocator.Persistent);
            keys = new NativeList<int>(0, Allocator.Persistent);
            entries = new NativeList<uint>(0, Allocator.Persistent);
            data = new NativeList<ushort>(0, Allocator.Persistent);
        }

        public int LitBricks => directBricks + storedBricks;
        public int anchoredBricks;

        /// True if this flood lights world brick wb (a lit direct brick or a stored one: some voxel of it is lit).
        public bool LightsBrick(int3 wb)
        {
            int3 q = wb - (lo >> 3);
            if (math.any(q < 0) || math.any(q >= db)) return false;
            int di = q.x + db.x * (q.y + db.y * q.z);
            if ((direct[di >> 6] & (1UL << (di & 63))) != 0) return true;
            int a = 0, b = keys.Length - 1;
            while (a <= b)
            {
                int m = (a + b) >> 1, k = keys[m];
                if (k == di) return true;
                if (k < di) a = m + 1; else b = m - 1;
            }
            return false;
        }
        public long Bytes => direct.IsCreated ? 8L * direct.Capacity + 4L * keys.Capacity + 4L * entries.Capacity + 2L * data.Capacity : 0;

        public TorchFloodBuild.CacheDesc Desc() => new TorchFloodBuild.CacheDesc
        {
            torch = torch, lo = lo, db = db, seed = seed, top = top, serial = serial,
            direct = (ulong*)direct.GetUnsafeReadOnlyPtr(), keys = (int*)keys.GetUnsafeReadOnlyPtr(),
            entries = (uint*)entries.GetUnsafeReadOnlyPtr(), data = (ushort*)data.GetUnsafeReadOnlyPtr(), nKeys = keys.Length,
        };

        public void Dispose()
        {
            if (direct.IsCreated) direct.Dispose();
            if (keys.IsCreated) keys.Dispose();
            if (entries.IsCreated) entries.Dispose();
            if (data.IsCreated) data.Dispose();
        }
    }

    /// A flood job's scratch: built by Snapshot (main thread), then owned by ONE job.
    public sealed class TorchFloodScratch : IDisposable
    {
        public int P;
        public NativeArray<byte> kind;      // flat brick (lx + db.x * (ly + db.y * lz)): 0 closed, 1 all air, 2 mixed
        public NativeArray<int> maskOff;    // flat brick -> 8 ulongs in masks (mixed only)
        public NativeArray<int> slot;       // flat brick -> 512-block in dist (-1 none)
        public NativeArray<byte> dirB;      // flat brick: direct
        public NativeList<ulong> masks;
        public NativeList<ushort> dist;
        public NativeList<ulong> pad;       // 16 per dist block: the 10^3 open bits round that brick
        public NativeList<int> sat;
        public NativeList<int2> dense;      // (flat brick, brick pool index) of dense bricks to convert
        public NativeList<int> b0, b1, b2, b3, b4, b5, b6, b7;
        public NativeList<int2> seeds;

        public TorchFloodScratch()
        {
            masks = new NativeList<ulong>(1024, Allocator.Persistent);
            dist = new NativeList<ushort>(4096, Allocator.Persistent);
            pad = new NativeList<ulong>(128, Allocator.Persistent);
            sat = new NativeList<int>(1024, Allocator.Persistent);
            dense = new NativeList<int2>(1024, Allocator.Persistent);
            b0 = new NativeList<int>(1024, Allocator.Persistent); b1 = new NativeList<int>(1024, Allocator.Persistent);
            b2 = new NativeList<int>(1024, Allocator.Persistent); b3 = new NativeList<int>(1024, Allocator.Persistent);
            b4 = new NativeList<int>(1024, Allocator.Persistent); b5 = new NativeList<int>(1024, Allocator.Persistent);
            b6 = new NativeList<int>(1024, Allocator.Persistent); b7 = new NativeList<int>(1024, Allocator.Persistent);
            seeds = new NativeList<int2>(1024, Allocator.Persistent);
        }

        public void Ensure(int nb)
        {
            nb = math.max(nb, 1);
            if (kind.IsCreated && nb <= P) return;
            if (kind.IsCreated) { kind.Dispose(); maskOff.Dispose(); slot.Dispose(); dirB.Dispose(); }
            P = nb;
            kind = new NativeArray<byte>(P, Allocator.Persistent);
            maskOff = new NativeArray<int>(P, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            slot = new NativeArray<int>(P, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            dirB = new NativeArray<byte>(P, Allocator.Persistent);
        }

        public long Bytes
        {
            get
            {
                long b = kind.IsCreated ? 10L * P : 0;
                b += 8L * masks.Capacity + 8L * pad.Capacity + 2L * dist.Capacity + 4L * sat.Capacity + 8L * dense.Capacity + 8L * seeds.Capacity;
                b += 4L * (b0.Capacity + b1.Capacity + b2.Capacity + b3.Capacity + b4.Capacity + b5.Capacity + b6.Capacity + b7.Capacity);
                return b;
            }
        }

        public void Dispose()
        {
            if (kind.IsCreated) { kind.Dispose(); maskOff.Dispose(); slot.Dispose(); dirB.Dispose(); }
            masks.Dispose(); dist.Dispose(); pad.Dispose(); sat.Dispose(); dense.Dispose(); seeds.Dispose();
            b0.Dispose(); b1.Dispose(); b2.Dispose(); b3.Dispose(); b4.Dispose(); b5.Dispose(); b6.Dispose(); b7.Dispose();
        }
    }

    public static unsafe class TorchFloodBuild
    {
        public const uint KIND_AIR = 1u, KIND_MIXED = 2u, ESCAPE_BIT = 0x40000000u, OFFSET_MASK = 0x3FFFFFFFu;

        public struct CacheDesc
        {
            public int3 torch, lo, db; public uint seed; public int top; public long serial;
            [NativeDisableUnsafePtrRestriction] public ulong* direct;
            [NativeDisableUnsafePtrRestriction] public int* keys;
            [NativeDisableUnsafePtrRestriction] public uint* entries;
            [NativeDisableUnsafePtrRestriction] public ushort* data;
            public int nKeys;
        }

        // ---- static tables (built once, Persistent; the jobs read them) ----
        private static NativeArray<int3> _delta;
        private static NativeArray<int> _w, _need, _loff;
        private static NativeArray<ulong> _layers;   // 26 x 8: the voxels of a brick facing neighbour brick o
        private static NativeArray<byte> _groups;

        public static void EnsureTables()
        {
            if (_delta.IsCreated) return;
            _delta = new NativeArray<int3>(26, Allocator.Persistent);
            _w = new NativeArray<int>(26, Allocator.Persistent);
            _need = new NativeArray<int>(26, Allocator.Persistent);
            _loff = new NativeArray<int>(26, Allocator.Persistent);
            for (int m = 0; m < 26; m++)
            {
                int3 d = LightFloodReference.MoveDelta[m];
                _delta[m] = d;
                _loff[m] = d.x + 8 * d.y + 64 * d.z;
                _w[m] = LightFloodReference.MoveWeight[m];
                int need = 1 << Bit27(d);
                foreach (int3 f in LightFloodReference.MoveFootprint[m]) need |= 1 << Bit27(f);
                _need[m] = need;
            }
            _layers = new NativeArray<ulong>(26 * 8, Allocator.Persistent);
            for (int m = 0; m < 26; m++)
            {
                int3 o = LightFloodReference.MoveDelta[m];
                for (int l = 0; l < 512; l++)
                {
                    int3 p = new int3(l & 7, (l >> 3) & 7, l >> 6);
                    bool on = true;
                    for (int a = 0; a < 3; a++) on &= o[a] == 0 || (o[a] > 0 ? p[a] == 7 : p[a] == 0);
                    if (on) _layers[m * 8 + (l >> 6)] |= 1UL << (l & 63);
                }
            }
            _groups = new NativeArray<byte>(256, Allocator.Persistent);
            for (int i = 0; i < 256; i++) _groups[i] = TorchFloodPool.GroupsOf(i);
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += DisposeTables;
#endif
        }

        public static void DisposeTables()
        {
            if (!_delta.IsCreated) return;
            _delta.Dispose(); _w.Dispose(); _need.Dispose(); _loff.Dispose(); _layers.Dispose(); _groups.Dispose();
        }

        public static int Bit27(int3 o) => (o.x + 1) + 3 * (o.y + 1) + 9 * (o.z + 1);

        /// The closed-form 4/6/7 chamfer distance (a lower bound of every valid path).
        public static int Chamfer(int3 d)
        {
            int3 a = math.abs(d);
            int hi = math.cmax(a), lo = math.cmin(a), mid = a.x + a.y + a.z - hi - lo;
            return 4 * hi + 2 * mid + lo;
        }

        public static uint Light(uint seed, int d) =>
            LightFloodReference.Pack(math.max(0, LightFloodReference.R(seed) - d), math.max(0, LightFloodReference.G(seed) - d),
                                     math.max(0, LightFloodReference.B(seed) - d));

        /// Task 170: the union lists (and the GPU buffers, TorchFloodPool.GrowGpu) grow to need + 1/4, rounded up
        /// to 64 Ki words, not by doubling: at most ~25 % slack instead of up to 100 %, and about 3x fewer growth
        /// steps than + 1/8 (each one copies the list once and re-uploads that GPU buffer whole).
        public const int GROW_GRANULE = 65536;
        public static int GrowCap(int need)
        {
            long c = (long)need + (need >> 2);
            c = (c + GROW_GRANULE - 1) & ~(long)(GROW_GRANULE - 1);
            return (int)math.min(c, int.MaxValue - GROW_GRANULE);
        }

        /// Makes room for `need` elements with GrowCap's exact capacity in ONE reallocation (NativeList's own
        /// growth rounds to a power of two, and Resize + TrimExcess would copy twice through a transient 2x block).
        public static void Reserve<T>(ref NativeList<T> l, int need) where T : unmanaged
        {
            if (need <= l.Capacity) return;
            UnsafeList<T>* u = l.GetUnsafeList();
            int cap = GrowCap(need);
            int size = UnsafeUtility.SizeOf<T>(), align = UnsafeUtility.AlignOf<T>();
            T* p = (T*)AllocatorManager.Allocate(u->Allocator, size, align, cap);
            if (u->Ptr != null)
            {
                if (u->m_length > 0) UnsafeUtility.MemCpy(p, u->Ptr, (long)u->m_length * size);
                AllocatorManager.Free(u->Allocator, u->Ptr, size, align, u->m_capacity);
            }
            u->Ptr = p;
            u->m_capacity = cap;
        }

        public static int ShiftFor(int3 db)
        {
            int m = math.cmax(db), s = 0;
            while ((1 << s) < m) s++;
            return s;
        }

        // =====================================================================
        // Snapshot (MAIN thread): the box's terrain into the scratch
        // =====================================================================

        public static void Snapshot(ChunkStore store, int3 lo, int3 db, TorchFloodScratch s)
        {
            SnapshotBegin(db, s);
            SnapshotPlanes(store, lo, db, s, 0, db.z);
        }

        /// Task 170: the snapshot in slices (TorchFloodPool runs a few brick planes per frame under its budget).
        /// Begin, then SnapshotPlanes over [0, db.z) in any number of calls, in order.
        public static void SnapshotBegin(int3 db, TorchFloodScratch s)
        {
            s.Ensure(db.x * db.y * db.z);
            s.dense.Clear(); s.masks.Clear();
        }

        /// Box brick planes [z0, z1): brick kinds, and the occupancy bits of the planes' dense bricks (read
        /// from the pool in this same call, so a slice is one consistent read of its planes; a change between
        /// slices is an edit / admit after the read, which re-floods the torch as it does during the job).
        public static void SnapshotPlanes(ChunkStore store, int3 lo, int3 db, TorchFloodScratch s, int z0, int z1)
        {
            int dbx = db.x, dby = db.y;
            int3 b0 = lo >> 3, b1 = b0 + db - 1;
            b1.z = b0.z + z1 - 1;
            int3 bs = new int3(b0.x, b0.y, b0.z + z0);
            int3 c0 = bs >> 4, c1 = b1 >> 4;
            int d0 = s.dense.Length;
            byte* kind = (byte*)s.kind.GetUnsafePtr();
            for (int cz = c0.z; cz <= c1.z; cz++)
            for (int cy = c0.y; cy <= c1.y; cy++)
            for (int cx = c0.x; cx <= c1.x; cx++)
            {
                var c = new int3(cx, cy, cz);
                Chunk ch = store.GetChunk(c);
                int3 q0 = math.max(bs, c << 4), q1 = math.min(b1, (c << 4) + 15);
                byte fill = 255;
                if (ch == null) fill = 0;
                else if (ch.isUniform) fill = ch.uniformMaterial == 0 ? (byte)1 : (byte)0;
                for (int bz = q0.z; bz <= q1.z; bz++)
                for (int by = q0.y; by <= q1.y; by++)
                {
                    int rowP = dbx * ((by - b0.y) + dby * (bz - b0.z));
                    if (fill != 255)
                    {
                        for (int bx = q0.x; bx <= q1.x; bx++) kind[rowP + (bx - b0.x)] = fill;
                        continue;
                    }
                    int rowL = ((bz & 15) << 8) | ((by & 15) << 4);
                    for (int bx = q0.x; bx <= q1.x; bx++)
                    {
                        uint h = ch.bricks[rowL | (bx & 15)].data;
                        int pb = rowP + (bx - b0.x);
                        if ((h & 0x80000000u) != 0) { kind[pb] = 2; s.dense.Add(new int2(pb, (int)(h & 0x3FFFFFFFu))); }
                        else kind[pb] = (h & 0xFFu) == 0 ? (byte)1 : (byte)0;
                    }
                }
            }
            if (s.dense.Length > d0)
                new MaskJob { dense = s.dense, start = d0, raw = store.BrickPool.RawData, kind = s.kind, maskOff = s.maskOff, masks = s.masks }.Run();
        }

        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private struct MaskJob : IJob
        {
            [ReadOnly] public NativeList<int2> dense;
            public int start;
            [ReadOnly] public NativeArray<byte> raw;
            public NativeArray<byte> kind;
            public NativeArray<int> maskOff;
            public NativeList<ulong> masks;

            public void Execute()
            {
                byte* r = (byte*)raw.GetUnsafeReadOnlyPtr();
                ulong* m = stackalloc ulong[8];
                for (int i = start; i < dense.Length; i++)
                {
                    int pb = dense[i].x;
                    byte* src = r + (long)dense[i].y * 512;
                    int open = 0;
                    for (int w = 0; w < 8; w++)
                    {
                        ulong bits = 0;
                        for (int b = 0; b < 64; b++) if (src[w * 64 + b] == 0) bits |= 1UL << b;
                        m[w] = bits;
                        open += math.countbits(bits);
                    }
                    if (open == 512) { kind[pb] = 1; continue; }
                    if (open == 0) { kind[pb] = 0; continue; }
                    kind[pb] = 2;
                    maskOff[pb] = masks.Length;
                    for (int w = 0; w < 8; w++) masks.Add(m[w]);
                }
            }
        }

        // =====================================================================
        // The flood (WORKER): one torch, sparse scratch, direct bricks skipped
        // =====================================================================

        /// Task 169 cut 1 (-tfanchor 0|1, default ON): anchored bricks. Exact either way; 0 = task 165's test (A/B only).
        public static bool AnchorsOn = true;

        public static FloodBrickJob MakeFloodJob(TorchFloodScratch s, TorchFloodCache outCache, int3 relTorch, int3 dims, int3 db, int top,
                                                 NativeArray<int> stats)
        {
            EnsureTables();
            return new FloodBrickJob
            {
                dims = dims, db = db, dbxy = db.x * db.y, t = relTorch, top = top,
                kind = s.kind, maskOff = s.maskOff, masks = s.masks, slot = s.slot, dirB = s.dirB, dist = s.dist, pad = s.pad, sat = s.sat,
                b0 = s.b0, b1 = s.b1, b2 = s.b2, b3 = s.b3, b4 = s.b4, b5 = s.b5, b6 = s.b6, b7 = s.b7, seeds = s.seeds,
                delta = _delta, w = _w, need = _need, loff = _loff, layers = _layers, groups = _groups,
                outDirect = outCache.direct, outKeys = outCache.keys, outEntries = outCache.entries, outData = outCache.data,
                stats = stats, Anchors = AnchorsOn,
            };
        }

        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        public struct FloodBrickJob : IJob
        {
            public int3 dims, db, t; public int dbxy, top;
            /// Report-only phase cut (0 = the whole job): 1 stops after the direct bricks, 2 after the seeds.
            public int phaseLimit;
            /// Task 169 cut 1: anchored bricks (exact; same output). False = task 165's direct test only (A/B, reports).
            public bool Anchors;
            [ReadOnly] public NativeArray<byte> kind;
            [ReadOnly] public NativeArray<int> maskOff;
            [ReadOnly] public NativeList<ulong> masks;
            public NativeArray<int> slot;
            public NativeArray<byte> dirB;
            public NativeList<ushort> dist;
            public NativeList<ulong> pad;
            public NativeList<int> sat;
            public NativeList<int> b0, b1, b2, b3, b4, b5, b6, b7;
            public NativeList<int2> seeds;
            [ReadOnly] public NativeArray<int3> delta;
            [ReadOnly] public NativeArray<int> w, need, loff;
            [ReadOnly] public NativeArray<ulong> layers;
            [ReadOnly] public NativeArray<byte> groups;
            public NativeList<ulong> outDirect;
            public NativeList<int> outKeys;
            public NativeList<uint> outEntries;
            public NativeList<ushort> outData;
            public NativeArray<int> stats;   // reached, direct lit bricks, stored bricks, escapes, seeds

            private int Pb(int bx, int by, int bz) => bx + db.x * (by + db.y * bz);

            private int3 UnpackPb(int pb)
            {
                int bz = pb / dbxy;
                int rem = pb - bz * dbxy;
                int by = rem / db.x;
                int bx = rem - by * db.x;
                return new int3(bx, by, bz);
            }

            private bool OpenAt(int x, int y, int z)
            {
                if ((uint)x >= (uint)dims.x || (uint)y >= (uint)dims.y || (uint)z >= (uint)dims.z) return false;
                int pb = Pb(x >> 3, y >> 3, z >> 3);
                byte k = kind[pb];
                if (k == 1) return true;
                if (k == 0) return false;
                int l = (x & 7) | ((y & 7) << 3) | ((z & 7) << 6);
                return ((masks[maskOff[pb] + (l >> 6)] >> (l & 63)) & 1UL) != 0;
            }

            private NativeList<int> Bucket(int i)
            {
                switch (i & 7)
                {
                    case 0: return b0; case 1: return b1; case 2: return b2; case 3: return b3;
                    case 4: return b4; case 5: return b5; case 6: return b6; default: return b7;
                }
            }

            private int3 rlo, rdim;      // the current case's table region (bricks)
            private int sx, sxy;

            private int SatAt(int x, int y, int z) => sat[x + sx * y + sxy * z];

            /// Blocking bricks in the inclusive brick range [a, b] (inside the current region).
            private int SatCount(int3 a, int3 b)
            {
                a -= rlo; b -= rlo;
                int3 h = b + 1;
                return SatAt(h.x, h.y, h.z) - SatAt(a.x, h.y, h.z) - SatAt(h.x, a.y, h.z) - SatAt(h.x, h.y, a.z)
                     + SatAt(a.x, a.y, h.z) + SatAt(a.x, h.y, a.z) + SatAt(h.x, a.y, a.z) - SatAt(a.x, a.y, a.z);
            }

            public void Execute()
            {
                int nb = db.x * db.y * db.z;
                outDirect.Clear(); outKeys.Clear(); outEntries.Clear(); outData.Clear();
                outDirect.Resize((nb + 63) >> 6, NativeArrayOptions.ClearMemory);
                dist.Clear(); pad.Clear(); seeds.Clear();
                b0.Clear(); b1.Clear(); b2.Clear(); b3.Clear(); b4.Clear(); b5.Clear(); b6.Clear(); b7.Clear();
                int reached = 0, directLit = 0, stored = 0, escapes = 0, anchored = 0;

                // ---- direct bricks: bbox(t, v) open for every v of B, at voxel precision ----
                int3 bt = t >> 3;
                sat.Resize((db.x + 1) * (db.y + 1) * (db.z + 1), NativeArrayOptions.ClearMemory);
                var flag = new NativeArray<byte>(nb, Allocator.Temp);
                var pass = new NativeArray<int>(nb, Allocator.Temp);
                var planeList = new NativeList<int4>(1024, Allocator.Temp);
                ulong* sub = stackalloc ulong[27 * 8];
                ulong* om = stackalloc ulong[8];
                // the base flags: "blocking" = not all air. SatPass sets the planes through its origin brick per sign
                // case and restores them, so every pass starts from these.
                for (int bz = 0; bz < db.z; bz++)
                for (int by = 0; by < db.y; by++)
                for (int bx = 0; bx < db.x; bx++)
                {
                    int pb = Pb(bx, by, bz);
                    slot[pb] = -1; dirB[pb] = 0;
                    flag[bx + db.x * (by + db.y * bz)] = (byte)(kind[pb] != 1 ? 1 : 0);
                }
                SatPass(t, true, 1, (1 << 27) - 1, flag, pass, planeList, sub, om);
                for (int di = 0; di < nb; di++)
                {
                    if (pass[di] == 0) continue;
                    if (MarkDirect(di)) directLit++;
                }

                // ---- task 169, cut 1: ANCHORED bricks (exact). d(v) >= C(v - t) always. If a valid first move
                // m (t -> a = t + m: destination and footprint open) has w(m) + C(v - a) == C(v - t) and bbox(a, v)
                // is open, the path t -> a -> (monotone chamfer path to v) costs exactly the lower bound, so
                // d(v) = C(v - t): the same value and the same 1 bit as a direct brick. A brick qualifies when
                // EVERY voxel has such an anchor; bbox(a, v) is checked for the whole brick by the same summed-area
                // pass with origin a (nothing excepted), the cost equality per voxel. Outdoors this is the air beside
                // and below a torch on a post: the post blocks every bbox(t, v) below the torch's voxel. ----
                if (Anchors)
                {
                    int nmT = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (OpenAt(t.x + dx, t.y + dy, t.z + dz)) nmT |= 1 << ((dx + 1) + 3 * (dy + 1) + 9 * (dz + 1));
                    for (int i = 0; i < nb; i++) pass[i] = 0;
                    // candidates: all-air bricks, not direct, whose nearest voxel is inside the reach (the rest are
                    // never searched anyway). w(m) + C(v - t - m) == C(v - t) needs sign(v_i - t_i) == m_i on every
                    // axis where m_i != 0 (otherwise |v_i - a_i| grows and C(v - a) > C(v - t) - w(m)), so an anchor
                    // serves only the candidates on its side, and only its side's sign cases are tabled.
                    var cand = new NativeList<int3>(256, Allocator.Temp);
                    for (int bz = 0; bz < db.z; bz++)
                    for (int by = 0; by < db.y; by++)
                    for (int bx = 0; bx < db.x; bx++)
                    {
                        int pb = Pb(bx, by, bz);
                        if (kind[pb] != 1 || dirB[pb] != 0) continue;
                        int3 bl = new int3(bx, by, bz) << 3;
                        int3 dd = math.select(math.select(int3.zero, bl - t, bl > t), t - (bl + 7), bl + 7 < t);
                        if (Chamfer(dd) < top) cand.Add(bl);
                    }
                    int anchorsUsed = 0;
                    for (int m = 0; m < 26 && cand.Length > 0; m++)
                    {
                        if ((nmT & need[m]) != need[m] || w[m] >= top) continue;
                        int3 md = delta[m];
                        bool any = false;
                        for (int k = 0; k < cand.Length && !any; k++)
                        {
                            int3 bl = cand[k];
                            any = math.all((md <= 0 | bl + 7 > t) & (md >= 0 | bl < t));
                        }
                        if (!any) continue;
                        // sign cases relative to a's brick: s_i in {0, m_i} where m_i != 0
                        int cases = 0;
                        for (int c = 0; c < 27; c++)
                        {
                            int3 sc = new int3(c % 3, (c / 3) % 3, c / 9) - 1;
                            if (math.all(md == 0 | sc == 0 | sc == md)) cases |= 1 << c;
                        }
                        SatPass(t + md, false, 1 << m, cases, flag, pass, planeList, sub, om);
                        anchorsUsed |= 1 << m;
                    }
                    for (int bz = 0; bz < db.z; bz++)
                    for (int by = 0; by < db.y; by++)
                    for (int bx = 0; bx < db.x; bx++)
                    {
                        int di = bx + db.x * (by + db.y * bz);
                        int am = pass[di] & anchorsUsed;
                        if (am == 0 || dirB[Pb(bx, by, bz)] != 0) continue;
                        int3 bl = new int3(bx, by, bz) << 3;
                        bool all = true;
                        for (int l = 0; l < 512 && all; l++)
                        {
                            int3 dv = bl + new int3(l & 7, (l >> 3) & 7, l >> 6) - t;
                            int c = Chamfer(dv);
                            bool ok = false;
                            int bits = am;
                            while (bits != 0 && !ok)
                            {
                                int m = math.tzcnt(bits); bits &= bits - 1;
                                ok = w[m] + Chamfer(dv - delta[m]) == c;
                            }
                            all = ok;
                        }
                        if (!all) continue;
                        if (MarkDirect(di)) { directLit++; anchored++; }
                    }
                }

                if (phaseLimit == 1) { stats[1] = directLit; stats[7] = anchored; return; }
                // ---- seeds: direct voxels facing a searched (not direct, not closed) brick ----
                ulong* sm = stackalloc ulong[8];
                for (int bz = 0; bz < db.z; bz++)
                for (int by = 0; by < db.y; by++)
                for (int bx = 0; bx < db.x; bx++)
                {
                    int pb = Pb(bx, by, bz);
                    if (dirB[pb] == 0) continue;
                    int di = bx + db.x * (by + db.y * bz);
                    if ((outDirect[di >> 6] & (1UL << (di & 63))) == 0) continue;   // beyond the reach
                    for (int i = 0; i < 8; i++) sm[i] = 0;
                    bool any = false;
                    for (int m = 0; m < 26; m++)
                    {
                        int3 N = new int3(bx, by, bz) + delta[m];
                        if (math.any(N < 0) || math.any(N >= db)) continue;
                        int pn = Pb(N.x, N.y, N.z);
                        if (kind[pn] == 0 || dirB[pn] != 0) continue;
                        for (int i = 0; i < 8; i++) sm[i] |= layers[m * 8 + i];
                        any = true;
                    }
                    if (!any) continue;
                    int3 bl = new int3(bx, by, bz) << 3;
                    for (int i = 0; i < 8; i++)
                    {
                        ulong bits = sm[i];
                        while (bits != 0)
                        {
                            int b = math.tzcnt(bits); bits &= bits - 1;
                            int l = i * 64 + b;
                            int3 v = bl + new int3(l & 7, (l >> 3) & 7, l >> 6);
                            int c = Chamfer(v - t);
                            if (c < top) seeds.Add(new int2((pb << 9) | l, c));
                        }
                    }
                }
                // counting sort of the seeds by cost
                var head = new NativeArray<int>(top + 1, Allocator.Temp);
                for (int i = 0; i < seeds.Length; i++) head[seeds[i].y + 1]++;
                for (int i = 1; i <= top; i++) head[i] += head[i - 1];
                var sorted = new NativeArray<int>(math.max(1, seeds.Length), Allocator.Temp);
                var fill = new NativeArray<int>(top + 1, Allocator.Temp);
                for (int i = 0; i < seeds.Length; i++) { int c = seeds[i].y; sorted[head[c] + fill[c]++] = seeds[i].x; }

                if (phaseLimit == 2) { stats[4] = seeds.Length; return; }
                // ---- Dial's algorithm over the searched voxels ----
                int tPb = Pb(bt.x, bt.y, bt.z), tL = (t.x & 7) | ((t.y & 7) << 3) | ((t.z & 7) << 6);
                long pops = 0;
                Relax((tPb << 9) | tL, 0);
                for (int d = 1; d < top; d++)
                {
                    NativeList<int> cur = Bucket(d);
                    for (int k = head[d]; k < head[d + 1]; k++) cur.Add(sorted[k]);
                    pops += cur.Length;
                    for (int k = 0; k < cur.Length; k++)
                    {
                        int id = cur[k];
                        int pb = id >> 9, l = id & 511;
                        if (dirB[pb] == 0)
                        {
                            if (dist[(slot[pb] << 9) | l] != d) continue;
                            reached++;
                        }
                        Relax(id, d);
                    }
                    cur.Clear();
                }

                // ---- encode (dense brick order = sorted keys) ----
                ushort* v8 = stackalloc ushort[8];
                for (int bz = 0; bz < db.z; bz++)
                for (int by = 0; by < db.y; by++)
                for (int bx = 0; bx < db.x; bx++)
                {
                    int pb = Pb(bx, by, bz);
                    if (dirB[pb] != 0) continue;
                    int s = slot[pb];
                    if (s < 0) continue;
                    int di = bx + db.x * (by + db.y * bz);
                    int off = outData.Length, sb = s << 9;
                    if (kind[pb] == 1)
                    {
                        for (int ci = 0; ci < 8; ci++)
                        {
                            int3 c0 = new int3(ci & 1, (ci >> 1) & 1, ci >> 2) * 4 + 1;
                            int mn = 0xFFFF;
                            for (int q = 0; q < 8; q++)
                            {
                                int3 lv = c0 + new int3(q & 1, (q >> 1) & 1, q >> 2);
                                mn = math.min(mn, dist[sb | (lv.z << 6) | (lv.y << 3) | lv.x]);
                            }
                            outData.Add(mn == 0xFFFF ? TorchFloodCache.NONE : (ushort)mn);
                        }
                        outEntries.Add((KIND_AIR << 30) | (uint)off);
                    }
                    else
                    {
                        outData.Resize(off + 64, NativeArrayOptions.UninitializedMemory);
                        int esc = 0, mo = maskOff[pb];
                        for (int ci = 0; ci < 64; ci++)
                        {
                            int3 c0 = new int3(ci & 3, (ci >> 2) & 3, ci >> 4) * 2;
                            int mn = 0xFFFF, open = 0;
                            for (int q = 0; q < 8; q++)
                            {
                                int3 lv = c0 + new int3(q & 1, (q >> 1) & 1, q >> 2);
                                int l = (lv.z << 6) | (lv.y << 3) | lv.x;
                                ushort dv = dist[sb | l];
                                v8[q] = dv;
                                mn = math.min(mn, dv);
                                if (((masks[mo + (l >> 6)] >> (l & 63)) & 1UL) != 0) open |= 1 << q;
                            }
                            if (mn == 0xFFFF) { outData[off + ci] = TorchFloodCache.NONE; continue; }
                            if (groups[open] >= 2)
                            {
                                outData[off + ci] = (ushort)(TorchFloodCache.ESC | esc);
                                for (int q = 0; q < 8; q++) outData.Add(v8[q] == 0xFFFF ? TorchFloodCache.NONE : v8[q]);
                                esc++;
                            }
                            else outData[off + ci] = (ushort)mn;
                        }
                        escapes += esc;
                        outEntries.Add((KIND_MIXED << 30) | (uint)off);
                    }
                    outKeys.Add(di);
                    stored++;
                }
                stats[0] = reached; stats[1] = directLit; stats[2] = stored; stats[3] = escapes; stats[4] = seeds.Length;
                stats[5] = (int)math.min(pops, int.MaxValue); stats[6] = dist.Length >> 9; stats[7] = anchored;
                // task 170: the cache is kept per torch; drop the lists' doubling slack (here, on the worker)
                outDirect.TrimExcess(); outKeys.TrimExcess(); outEntries.TrimExcess(); outData.TrimExcess();
            }

            /// Marks a (dense index) brick direct; sets its lit bit when its nearest voxel is inside the reach.
            private bool MarkDirect(int di)
            {
                int3 B = UnpackPb(di);
                dirB[di] = 1;
                int3 bl = B << 3;
                int3 dd = math.select(math.select(int3.zero, bl - t, bl > t), t - (bl + 7), bl + 7 < t);
                if (Chamfer(dd) >= top) return false;
                outDirect[di >> 6] |= 1UL << (di & 63);
                return true;
            }

            /// pass[di] |= bit for every ALL-AIR brick B with bbox(o, v) open at voxel precision for every v of B
            /// (the origin voxel itself excepted when `exceptO`: the torch). B == o's own brick counts when it is
            /// all air (o is then open and every bbox stays inside it); the plain pass never has that (the torch
            /// brick holds the torch).
            /// The region the boxes bbox(o, v), v in B, cover = per axis [o, B's far side]. A brick X of the
            /// brick range [bo, B] lies whole in it on every axis where X differs from bo; on an axis where X
            /// shares bo's coordinate only o's side of the brick counts (B above: [o, 7], below: [0, o], same
            /// row: all of it). So per sign case s = sign(B - bo) a brick is "blocking" iff that sub-box of it
            /// holds a closed voxel, and B passes iff the summed-area table of blocking bricks is 0 over
            /// [min(bo, B), max(bo, B)].
            private void SatPass(int3 o, bool exceptO, int bit, int caseMask, NativeArray<byte> flag, NativeArray<int> pass,
                                 NativeList<int4> plane, ulong* sub, ulong* om)
            {
                if ((uint)o.x >= (uint)dims.x || (uint)o.y >= (uint)dims.y || (uint)o.z >= (uint)dims.z) return;
                int3 bt = o >> 3, tl = o & 7;
                if (!exceptO && kind[Pb(bt.x, bt.y, bt.z)] == 1) pass[bt.x + db.x * (bt.y + db.y * bt.z)] |= bit;
                // the 27 local sub-boxes (per axis 0: [0, o], 1: [0, 7], 2: [o, 7]) as 512-bit masks
                for (int r = 0; r < 27; r++)
                {
                    int3 rr = new int3(r % 3, (r / 3) % 3, r / 9);
                    int3 lo8 = math.select(int3.zero, tl, rr == 2), hi8 = math.select(new int3(7), tl, rr == 0);
                    ulong rowX = 0;
                    for (int x = lo8.x; x <= hi8.x; x++) rowX |= 1UL << x;
                    ulong word = 0;
                    for (int y = lo8.y; y <= hi8.y; y++) word |= rowX << (8 * y);
                    for (int z = 0; z < 8; z++) sub[r * 8 + z] = z >= lo8.z && z <= hi8.z ? word : 0UL;
                }
                // the bricks sharing a coordinate with bo: (dense index, shared-axis bits, blocking bit per sub-box,
                // base flag). A brick sharing the axes in `sh` only ever needs the sub-boxes with rr = 1 elsewhere.
                plane.Clear();
                int tBit = tl.x | (tl.y << 3) | (tl.z << 6);
                for (int bz = 0; bz < db.z; bz++)
                for (int by = 0; by < db.y; by++)
                for (int bx = 0; bx < db.x; bx++)
                {
                    int sh = (bx == bt.x ? 1 : 0) | (by == bt.y ? 2 : 0) | (bz == bt.z ? 4 : 0);
                    if (sh == 0) { bx = bx < bt.x ? bt.x - 1 : db.x; continue; }   // a row off two planes meets the third only at bt.x
                    int pb = Pb(bx, by, bz);
                    byte kd = kind[pb];
                    bool isT = exceptO && sh == 7;
                    int blk;
                    if (kd == 1) blk = 0;
                    else if (kd == 0 && !isT) blk = (1 << 27) - 1;
                    else
                    {
                        for (int i = 0; i < 8; i++) om[i] = kd == 2 ? masks[maskOff[pb] + i] : 0UL;
                        if (isT) om[tBit >> 6] |= 1UL << (tBit & 63);
                        blk = 0;
                        for (int r = 0; r < 27; r++)
                        {
                            int3 rr = new int3(r % 3, (r / 3) % 3, r / 9);
                            if ((rr.x != 1 && (sh & 1) == 0) || (rr.y != 1 && (sh & 2) == 0) || (rr.z != 1 && (sh & 4) == 0)) continue;
                            for (int i = 0; i < 8; i++) if ((om[i] & sub[r * 8 + i]) != sub[r * 8 + i]) { blk |= 1 << r; break; }
                        }
                    }
                    plane.Add(new int4(bx + db.x * (by + db.y * bz), sh, blk, kd != 1 ? 1 : 0));
                }
                for (int c = 0; c < 27; c++)
                {
                    int3 s = new int3(c % 3, (c / 3) % 3, c / 9) - 1;
                    if (math.all(s == 0) || ((caseMask >> c) & 1) == 0) continue;
                    // this case's flags on the three planes through bo
                    for (int k = 0; k < plane.Length; k++)
                    {
                        int4 e = plane[k];
                        int r = ((e.y & 1) != 0 ? s.x + 1 : 1) + 3 * ((e.y & 2) != 0 ? s.y + 1 : 1) + 9 * ((e.y & 4) != 0 ? s.z + 1 : 1);
                        flag[e.x] = (byte)((e.z >> r) & 1);
                    }
                    // the bricks B of this case, and the octant region the table needs: [bo, B's side]
                    int3 lo3 = math.select(math.select(int3.zero, bt + 1, s > 0), bt, s == 0);
                    int3 hi3 = math.select(math.select(db - 1, bt - 1, s < 0), bt, s == 0);
                    if (math.any(lo3 > hi3)) goto restore;
                    rlo = math.min(lo3, bt); rdim = math.max(hi3, bt) - rlo + 1;
                    sx = rdim.x + 1; sxy = sx * (rdim.y + 1);
                    for (int i = 0; i < sx; i++) sat[i] = 0;
                    for (int z = 0; z <= rdim.z; z++)
                    for (int y = 0; y <= rdim.y; y++)
                    {
                        int i0 = sx * y + sxy * z;
                        sat[i0] = 0;
                        if (y == 0 || z == 0) { for (int x = 1; x <= rdim.x; x++) sat[i0 + x] = 0; continue; }
                        int rowF = rlo.x + db.x * ((rlo.y + y - 1) + db.y * (rlo.z + z - 1));
                        for (int x = 1; x <= rdim.x; x++)
                        {
                            int i = i0 + x;
                            sat[i] = flag[rowF + x - 1] + sat[i - 1] + sat[i - sx] + sat[i - sxy]
                                   - sat[i - 1 - sx] - sat[i - 1 - sxy] - sat[i - sx - sxy] + sat[i - 1 - sx - sxy];
                        }
                    }
                    for (int bz = lo3.z; bz <= hi3.z; bz++)
                    for (int by = lo3.y; by <= hi3.y; by++)
                    for (int bx = lo3.x; bx <= hi3.x; bx++)
                    {
                        int pb = Pb(bx, by, bz);
                        if (kind[pb] != 1 || (!exceptO && dirB[pb] != 0)) continue;
                        int3 B = new int3(bx, by, bz);
                        if (SatCount(math.min(B, bt), math.max(B, bt)) != 0) continue;
                        pass[bx + db.x * (by + db.y * bz)] |= bit;
                    }
                restore:
                    // restore the plane flags to the base ("not all air") for the next case / pass
                    for (int k = 0; k < plane.Length; k++) flag[plane[k].x] = (byte)plane[k].w;
                }
            }

            /// The 10^3 open bits round a searched brick (the brick plus a 1-voxel apron), built once when the
            /// brick gets its first tentative cost; a voxel's 27-neighbourhood is then 9 row reads.
            private void BuildPad(int pb, int3 bc, int s)
            {
                int3 o = bc << 3;
                ulong* pw = (ulong*)pad.GetUnsafePtr() + s * 16;
                for (int i = 0; i < 16; i++) pw[i] = 0;
                byte k = kind[pb];
                for (int z = -1; z <= 8; z++)
                for (int y = -1; y <= 8; y++)
                {
                    bool rowInside = y >= 0 && y <= 7 && z >= 0 && z <= 7;
                    for (int x = -1; x <= 8; x++)
                    {
                        bool open;
                        if (rowInside && x >= 0 && x <= 7)
                        {
                            if (k == 1) open = true;
                            else if (k == 0) open = false;
                            else { int l = x | (y << 3) | (z << 6); open = ((masks[maskOff[pb] + (l >> 6)] >> (l & 63)) & 1UL) != 0; }
                        }
                        else open = OpenAt(o.x + x, o.y + y, o.z + z);
                        if (open) { int r = (x + 1) + 10 * (y + 1) + 100 * (z + 1); pw[r >> 6] |= 1UL << (r & 63); }
                    }
                }
            }

            private int Slot(int npb, int3 nbc)
            {
                int s = slot[npb];
                if (s >= 0) return s;
                s = dist.Length >> 9;
                dist.Resize(dist.Length + 512, NativeArrayOptions.UninitializedMemory);
                ushort* dp = (ushort*)dist.GetUnsafePtr() + (s << 9);
                for (int i = 0; i < 512; i++) dp[i] = 0xFFFF;
                pad.Resize((s + 1) * 16, NativeArrayOptions.UninitializedMemory);
                BuildPad(npb, nbc, s);
                slot[npb] = s;
                return s;
            }

            private void Relax(int id, int d)
            {
                int pb = id >> 9, l = id & 511;
                int3 lc = new int3(l & 7, (l >> 3) & 7, l >> 6);
                int sOwn = slot[pb];
                int nm;
                bool interior = math.all(lc >= 1) && math.all(lc <= 6);
                int3 pbc = default, p = default;
                bool haveP = false;
                if (interior && kind[pb] == 1) nm = (1 << 27) - 1;
                else if (sOwn >= 0)
                {
                    ulong* pw = (ulong*)pad.GetUnsafeReadOnlyPtr() + sOwn * 16;
                    nm = 0;
                    for (int dz = 0; dz < 3; dz++)
                    for (int dy = 0; dy < 3; dy++)
                    {
                        int r = lc.x + 10 * (lc.y + dy) + 100 * (lc.z + dz);
                        int wi = r >> 6, o = r & 63;
                        ulong bits = pw[wi] >> o;
                        if (o > 61) bits |= pw[wi + 1] << (64 - o);
                        nm |= (int)(bits & 7UL) << (3 * (dy + 3 * dz));
                    }
                }
                else
                {
                    pbc = UnpackPb(pb);
                    p = (pbc << 3) | lc;
                    haveP = true;
                    nm = 0;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (OpenAt(p.x + dx, p.y + dy, p.z + dz)) nm |= 1 << ((dx + 1) + 3 * (dy + 1) + 9 * (dz + 1));
                }
                if (interior && sOwn >= 0)
                {
                    // every neighbour is in this brick: no brick lookups
                    ushort* dp = (ushort*)dist.GetUnsafePtr() + (sOwn << 9);
                    for (int m = 0; m < 26; m++)
                    {
                        int nd = need[m];
                        if ((nm & nd) != nd) continue;
                        int c = d + w[m];
                        if (c >= top) continue;
                        int nl = l + loff[m];
                        if (c < dp[nl]) { dp[nl] = (ushort)c; Bucket(c).Add((pb << 9) | nl); }
                    }
                    return;
                }
                if (!haveP)
                {
                    pbc = UnpackPb(pb);
                    p = (pbc << 3) | lc;
                }
                // the (at most 8) neighbour bricks this voxel's moves reach, looked up once each
                int* nbS = stackalloc int[27];
                for (int i = 0; i < 27; i++) nbS[i] = -2;
                for (int m = 0; m < 26; m++)
                {
                    int nd = need[m];
                    if ((nm & nd) != nd) continue;
                    int c = d + w[m];
                    if (c >= top) continue;
                    int3 n = p + delta[m];
                    int3 nbc = n >> 3;
                    int3 bo = nbc - pbc + 1;
                    int bi = bo.x + 3 * bo.y + 9 * bo.z;
                    int npb = Pb(nbc.x, nbc.y, nbc.z);
                    int s = nbS[bi];
                    if (s == -2) { s = dirB[npb] != 0 ? -1 : Slot(npb, nbc); nbS[bi] = s; }
                    if (s < 0) continue;
                    int nl = (n.x & 7) | ((n.y & 7) << 3) | ((n.z & 7) << 6);
                    ushort* dp = (ushort*)dist.GetUnsafePtr() + ((s << 9) | nl);
                    if (c < *dp)
                    {
                        *dp = (ushort)c;
                        Bucket(c).Add((npb << 9) | nl);
                    }
                }
            }
        }

        // =====================================================================
        // Merge (WORKER): union cells of a batch of bricks from the caches
        // =====================================================================

        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        public struct MergeJob : IJob
        {
            [ReadOnly] public NativeArray<int3> bricks;
            [ReadOnly] public NativeArray<CacheDesc> torches;
            public NativeList<uint> outData;
            public NativeArray<int2> outRec;    // (kind, offset into outData)

            private static int Find(int* keys, int n, int key)
            {
                int a = 0, b = n - 1;
                while (a <= b)
                {
                    int m = (a + b) >> 1, k = keys[m];
                    if (k == key) return m;
                    if (k < key) a = m + 1; else b = m - 1;
                }
                return -1;
            }

            public void Execute()
            {
                outData.Clear();
                uint* cell = stackalloc uint[64];
                uint* ev = stackalloc uint[512];
                byte* ef = stackalloc byte[64];
                for (int i = 0; i < bricks.Length; i++)
                {
                    int3 wb = bricks[i];
                    // the kind: from the newest cache that lights this brick (they agree once every flood is current)
                    uint kindSel = 0; long best = long.MinValue;
                    for (int j = 0; j < torches.Length; j++)
                    {
                        CacheDesc T = torches[j];
                        int3 r = wb - (T.lo >> 3);
                        if (math.any(r < 0) || math.any(r >= T.db)) continue;
                        int di = r.x + T.db.x * (r.y + T.db.y * r.z);
                        uint k = 0;
                        if ((T.direct[di >> 6] & (1UL << (di & 63))) != 0) k = KIND_AIR;
                        else { int f = Find(T.keys, T.nKeys, di); if (f >= 0) k = T.entries[f] >> 30; }
                        if (k != 0 && T.serial > best) { best = T.serial; kindSel = k; }
                    }
                    if (kindSel == 0) { outRec[i] = new int2(0, -1); continue; }
                    int n = kindSel == KIND_AIR ? 8 : 64;
                    for (int c = 0; c < n; c++) { cell[c] = 0; ef[c] = 0; }
                    for (int j = 0; j < torches.Length; j++)
                    {
                        CacheDesc T = torches[j];
                        int3 r = wb - (T.lo >> 3);
                        if (math.any(r < 0) || math.any(r >= T.db)) continue;
                        int di = r.x + T.db.x * (r.y + T.db.y * r.z);
                        if ((T.direct[di >> 6] & (1UL << (di & 63))) != 0)
                        {
                            if (kindSel != KIND_AIR) continue;
                            int3 wv = wb << 3;
                            for (int ci = 0; ci < 8; ci++)
                            {
                                int3 a = wv + new int3(ci & 1, (ci >> 1) & 1, ci >> 2) * 4 + 1;
                                int3 dd = math.select(math.select(int3.zero, a - T.torch, a > T.torch), T.torch - (a + 1), a + 1 < T.torch);
                                int dc = Chamfer(dd);
                                if (dc < T.top) cell[ci] = LightFloodReference.Max(cell[ci], Light(T.seed, dc));
                            }
                            continue;
                        }
                        int fi = Find(T.keys, T.nKeys, di);
                        if (fi < 0) continue;
                        uint en = T.entries[fi];
                        if ((en >> 30) != kindSel) continue;
                        ushort* src = T.data + (en & OFFSET_MASK);
                        if (kindSel == KIND_AIR)
                        {
                            for (int ci = 0; ci < 8; ci++)
                                if (src[ci] != TorchFloodCache.NONE) cell[ci] = LightFloodReference.Max(cell[ci], Light(T.seed, src[ci]));
                            continue;
                        }
                        for (int ci = 0; ci < 64; ci++)
                        {
                            ushort v = src[ci];
                            if ((v & TorchFloodCache.ESC) != 0)
                            {
                                ushort* e = src + 64 + 8 * (v & 0x7FFF);
                                if (ef[ci] == 0) { ef[ci] = 1; for (int q = 0; q < 8; q++) ev[ci * 8 + q] = 0; }
                                for (int q = 0; q < 8; q++)
                                    if (e[q] != TorchFloodCache.NONE) ev[ci * 8 + q] = LightFloodReference.Max(ev[ci * 8 + q], Light(T.seed, e[q]));
                            }
                            else if (v != TorchFloodCache.NONE) cell[ci] = LightFloodReference.Max(cell[ci], Light(T.seed, v));
                        }
                    }
                    int off = outData.Length;
                    outRec[i] = new int2((int)kindSel, off);
                    if (kindSel == KIND_AIR) { for (int ci = 0; ci < 8; ci++) outData.Add(cell[ci]); continue; }
                    outData.Resize(off + 64, NativeArrayOptions.UninitializedMemory);
                    int esc = 0;
                    for (int ci = 0; ci < 64; ci++)
                    {
                        if (ef[ci] == 0) { outData[off + ci] = cell[ci]; continue; }
                        outData[off + ci] = ESCAPE_BIT | (uint)esc++;
                        // a plain value for a split cell only happens while another torch's flood is stale: fold it in
                        for (int q = 0; q < 8; q++) outData.Add(LightFloodReference.Max(ev[ci * 8 + q], cell[ci]));
                    }
                }
            }
        }

        // =====================================================================
        // Apply (MAIN thread, Burst .Run): the merged bricks into the union
        // =====================================================================

        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        public struct ApplyJob : IJob
        {
            [ReadOnly] public NativeArray<int3> bricks;
            [ReadOnly] public NativeArray<int2> rec;
            [ReadOnly] public NativeList<uint> src;
            public NativeList<uint> tables, data;
            public NativeHashMap<int3, int> chunkTable;
            public NativeList<int> chunkUsed, freeTables, free8, free64;
            public NativeList<ulong> dirtyData;      // bit per 8-uint unit of data
            public NativeList<ulong> dirtyTable;    // task 242: bit per 8-uint unit of tables (8 words = 512 units per table)
            public NativeList<int3> chunksAdded, chunksRemoved;
            public NativeArray<int> counts;         // air bricks, mixed bricks, escapes, chunks

            private void Dirty(int off, int n)
            {
                int u0 = off >> 3, u1 = (off + n - 1) >> 3;
                if (dirtyData.Length <= (u1 >> 6)) dirtyData.Resize((u1 >> 6) + 1, NativeArrayOptions.ClearMemory);
                for (int u = u0; u <= u1; u++) dirtyData[u >> 6] |= 1UL << (u & 63);
            }

            /// Task 242: the table word ti * 4096 + bi changed (its 8-word unit is re-sent by the scatter upload).
            private void DirtyT(int ti, int bi)
            {
                int u = (ti << 9) | (bi >> 3);
                dirtyTable[u >> 6] |= 1UL << (u & 63);
            }

            private int Alloc(int n)
            {
                NativeList<int> fl = n == 8 ? free8 : free64;
                if (fl.Length > 0) { int o = fl[fl.Length - 1]; fl.RemoveAt(fl.Length - 1); return o; }
                int off = data.Length;
                Reserve(ref data, off + n);
                data.Resize(off + n, NativeArrayOptions.ClearMemory);
                return off;
            }

            private void FreeBrick(uint en)
            {
                uint kind = en >> 30, off = en & OFFSET_MASK;
                if (kind == KIND_AIR) { free8.Add((int)off); counts[0]--; return; }
                for (int c = 0; c < 64; c++)
                {
                    uint v = data[(int)off + c];
                    if ((v & ESCAPE_BIT) != 0) { free8.Add((int)(v & OFFSET_MASK)); counts[2]--; }
                }
                free64.Add((int)off);
                counts[1]--;
            }

            public void Execute()
            {
                for (int i = 0; i < bricks.Length; i++)
                {
                    int3 wb = bricks[i];
                    int3 c = wb >> 4;
                    int3 lb = wb & 15;
                    int bi = (lb.z << 8) | (lb.y << 4) | lb.x;
                    uint kind = (uint)rec[i].x;
                    bool has = chunkTable.TryGetValue(c, out int ti);
                    uint old = has ? tables[ti * 4096 + bi] : 0u;
                    if (kind == 0)
                    {
                        if (old == 0) continue;
                        FreeBrick(old);
                        tables[ti * 4096 + bi] = 0;
                        DirtyT(ti, bi);
                        if (--chunkUsed[ti] == 0)
                        {
                            chunkTable.Remove(c); freeTables.Add(ti); chunksRemoved.Add(c); counts[3]--;
                        }
                        continue;
                    }
                    if (!has)
                    {
                        if (freeTables.Length > 0) { ti = freeTables[freeTables.Length - 1]; freeTables.RemoveAt(freeTables.Length - 1); }
                        else
                        {
                            ti = chunkUsed.Length;
                            chunkUsed.Add(0);
                            Reserve(ref tables, (ti + 1) * 4096);
                            tables.Resize((ti + 1) * 4096, NativeArrayOptions.ClearMemory);
                            // task 242: a NEW table is sent whole (its zeros too: the GPU buffer's slack is undefined)
                            if (dirtyTable.Length < (ti + 1) * 8) dirtyTable.Resize((ti + 1) * 8, NativeArrayOptions.ClearMemory);
                            for (int q = 0; q < 8; q++) dirtyTable[ti * 8 + q] = ~0UL;
                        }
                        chunkUsed[ti] = 0;
                        chunkTable.Add(c, ti); chunksAdded.Add(c); counts[3]++;
                    }
                    if (old == 0) chunkUsed[ti]++;
                    int s = rec[i].y;
                    int off;
                    if (kind == KIND_AIR)
                    {
                        if ((old >> 30) == KIND_AIR) off = (int)(old & OFFSET_MASK);
                        else { if (old != 0) FreeBrick(old); off = Alloc(8); counts[0]++; }
                        for (int q = 0; q < 8; q++) data[off + q] = src[s + q];
                        Dirty(off, 8);
                    }
                    else
                    {
                        if ((old >> 30) == KIND_MIXED)
                        {
                            off = (int)(old & OFFSET_MASK);
                            for (int q = 0; q < 64; q++)
                            {
                                uint v = data[off + q];
                                if ((v & ESCAPE_BIT) != 0) { free8.Add((int)(v & OFFSET_MASK)); counts[2]--; }
                            }
                        }
                        else { if (old != 0) FreeBrick(old); off = Alloc(64); counts[1]++; }
                        for (int q = 0; q < 64; q++)
                        {
                            uint v = src[s + q];
                            if ((v & ESCAPE_BIT) != 0)
                            {
                                int eo = Alloc(8);
                                int from = s + 64 + 8 * (int)(v & OFFSET_MASK);
                                for (int k = 0; k < 8; k++) data[eo + k] = src[from + k];
                                Dirty(eo, 8);
                                v = ESCAPE_BIT | (uint)eo;
                                counts[2]++;
                            }
                            data[off + q] = v;
                        }
                        Dirty(off, 64);
                    }
                    uint en = (kind << 30) | (uint)off;
                    if (en != old) { tables[ti * 4096 + bi] = en; DirtyT(ti, bi); }
                }
            }
        }

        /// Adds every world brick a cache lights to `set` (MAIN thread, Burst .Run).
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        public struct CollectJob : IJob
        {
            public CacheDesc c;
            public NativeHashSet<int3> set;

            public void Execute()
            {
                int3 b0 = c.lo >> 3;
                int nb = c.db.x * c.db.y * c.db.z;
                for (int w = 0; w < ((nb + 63) >> 6); w++)
                {
                    ulong bits = c.direct[w];
                    while (bits != 0)
                    {
                        int di = w * 64 + math.tzcnt(bits); bits &= bits - 1;
                        set.Add(b0 + new int3(di % c.db.x, (di / c.db.x) % c.db.y, di / (c.db.x * c.db.y)));
                    }
                }
                for (int k = 0; k < c.nKeys; k++)
                {
                    int di = c.keys[k];
                    set.Add(b0 + new int3(di % c.db.x, (di / c.db.x) % c.db.y, di / (c.db.x * c.db.y)));
                }
            }
        }

        /// Moves up to `max` bricks from `set` into `outList` (MAIN thread, Burst .Run).
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        public struct TakeJob : IJob
        {
            public NativeHashSet<int3> set;
            public NativeList<int3> outList;
            public int max;

            public void Execute()
            {
                outList.Clear();
                foreach (int3 b in set) { if (outList.Length >= max) break; outList.Add(b); }
                for (int i = 0; i < outList.Length; i++) set.Remove(outList[i]);
            }
        }
    }
}
