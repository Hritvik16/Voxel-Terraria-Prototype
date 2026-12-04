// ==========================================
// Assets/CoreEngine/Rendering/SunCache.cs
//
// TASK 256 (AMENDMENT_8_18_CACHED_SUN_SHADOW.md sec. 6, step 247c; owner Q-252b (b) 2026-11-21): the CPU half of the GPU
// cached sun shadow. `-suncache 1` (RaymarchFeature.SunCacheOn), OFF by default: with it off nothing here runs.
//
// What it owns (the GPU half is Raymarch.compute CSSunCacheBuild / CSSunCacheClear / SunCacheShadow):
//   - 5 maps (N0-N3 at 0.05 / 0.1 / 0.2 / 0.4 m, F at 1.6 m), 3 slots each (prev / cur / next) = 15 slices of ONE
//     512 x 512 R32_UInt Texture2DArray + 15 x 32 x 32 tile keys (8.18 sec. 1.2-1.3). A slot = one sun direction s (with
//     its U, V basis, SunCacheReference.NewSlot's), one integer anchor (the camera's chunk), the keys of the tiles it holds.
//   - Rotation (sec. 2.2): every map's period (16 / 32 / 64 / 64 / 64 frames) prev <- cur <- next while the clock runs; a new
//     slot is built with the sun TWO PERIODS AHEAD (task 249's fix); a sun jump (a clock set / scrub) or a teleport resets
//     every slot (sec. 2.5: until a map is built, faces fall back to a coarser one, then to the contact ray alone).
//   - Demand tiles (sec. 2.2): N0-N2 = the camera frustum cut at the map's outer distance, projected into the slot's sun
//     space; N3 and F = the whole window box (they are the fallback). Clamped to 32 x 32 tiles around the camera's tile:
//     the ring never holds two tiles in one storage tile in one frame.
//   - The line budget (sec. 2.2-2.4), in order: edit boxes (exact line rectangles, every live slot, <= DIRTY_LINE_CAP),
//     cur's missing demanded tiles (N3, F, N2, N1, N0; nearest first), stale tiles (chunks the mirror re-uploaded for
//     another reason: streaming, fluid; low priority), next's slice (missing / frames left in the period).
//   - Hooks: EditService -> NotifyEditedVoxel (a voxel box per chunk), FluidOpListReadback -> NotifyEditedBox (task 270b6:
//     the fluid writes of one apply, one box per chunk), TerrainClipmap -> NotifyChunkUploaded (the mirror now holds that
//     chunk: its edit boxes become ready, or the chunk's tiles go stale).
// The CPU keeps an exact copy of every key it asked the GPU to write, so it never reads anything back (counters only).
// Coordinates: integer voxels and texels, bitwise tile math (texel >> 4, storage & 31 / & 511), CLAUDE.md invariants.
// ==========================================
using System;
using System.Collections.Generic;
using Unity.Mathematics;
using SCR = VoxelEngine.Rendering.SunCacheReference;

namespace VoxelEngine.Rendering
{
    public sealed class SunCache
    {
        public const int MAPS = 5, MAP_F = 4, SLOTS = 3, SLICES = MAPS * SLOTS, TILES = 32, TILE_LINES = 256;
        public const float TEXEL_F_VOX = 16f;
        public const int PERIOD_F = 64;
        public const uint KEY_NONE = 0xFFFFFFFFu;
        public const int DEFAULT_LINE_BUDGET = 32768, DIRTY_LINE_CAP = 8192, MAX_JOBS = 4096;
        public const float SUN_JUMP_RAD = 0.05f;     // ~2.9 deg off the slot's sun: a clock jump, reset (normal staleness <= ~1.3 deg)
        public const float TELEPORT_VOX = 640f;      // 64 m in one frame
        public const float NEAR_FRESH_VOX = 256f;    // 8.18 sec. 1.3a: an edit within zone + leg cap (25.6 m) = every near leg runs
        public static readonly int[] BuildOrder = { 3, MAP_F, 2, 1, 0 };

        public static float TexelVox(int k) => k == MAP_F ? TEXEL_F_VOX : SCR.TEXEL_VOX[k];
        public static int Period(int k) => k == MAP_F ? PERIOD_F : SCR.PERIOD[k];
        public static uint TileKey(int tu, int tv) => ((uint)(tu & 0x7FFF) << 16) | (uint)(tv & 0xFFFF);
        public static int StorageTile(int tu, int tv) => ((tv & 31) << 5) | (tu & 31);

        public struct Job { public uint x, y, z, w; }   // x = slice | full << 8, y = gu0, z = gv0 (int bits), w = width | height << 8

        public sealed class Slot
        {
            public float3 s, U, V;
            public int3 anchor;
            public float hours;
            public int created;
            public readonly uint[] key = new uint[TILES * TILES];
            public readonly int[] touched = new int[TILES * TILES];     // frame + 1 a job wrote lines of this storage tile
            public readonly bool[] stale = new bool[TILES * TILES];
            public void Init(float3 sunDir, int3 anchorVox, float h, int frame)
            {
                // SunCacheReference.NewSlot's basis, so the CPU twin's maps are this slot's maps.
                s = math.normalize(sunDir);
                float3 helper = math.abs(s.y) < 0.99f ? new float3(0, 1, 0) : new float3(1, 0, 0);
                U = math.normalize(math.cross(helper, s));
                V = math.cross(s, U);
                anchor = anchorVox; hours = h; created = frame;
                for (int i = 0; i < key.Length; i++) { key[i] = KEY_NONE; touched[i] = 0; stale[i] = false; }
            }
            public float2 UV(float3 p) { float3 r = p - (float3)anchor; return new float2(math.dot(r, U), math.dot(r, V)) - SCR.LINE_OFFSET_VOX; }
            public bool Holds(int tu, int tv) => key[StorageTile(tu, tv)] == TileKey(tu, tv);
        }

        public sealed class MapState
        {
            public readonly Slot[] ring = { new Slot(), new Slot(), new Slot() };
            public int cur = -1, prev = -1, next = -1, swapFrame;
            public int4 demand;    // this frame's demanded tile rect of cur (tu0, tv0, tu1, tv1 inclusive)
            public int4 demandNext;
        }

        public readonly MapState[] maps = { new MapState(), new MapState(), new MapState(), new MapState(), new MapState() };
        public readonly List<Job> Jobs = new List<Job>(MAX_JOBS);
        public readonly List<int> ClearSlices = new List<int>(SLICES);
        public int frame;
        public int lineBudget = DEFAULT_LINE_BUDGET;
        public bool sunUp, nearFresh;
        public float3 camVox;
        int3 _boxLo, _boxHi;
        float _hours, _hoursPerFrame;
        float3 _lastCam;
        bool _haveCam;
        int3 _lastWindowLo;

        // ---- counters (cumulative; the capture prints deltas) ----
        public long framesBuilt, linesTotal, linesDirty, linesCur, linesStale, linesNext, budgetHits, resets, rotations;
        public long dirtyBoxes, dirtyLinesQueued, staleChunks;
        public long fluidBoxes, fluidBoxesStale;   // task 270b6: fluid boxes taken as dirty lines / too big, marked stale instead
        public int lastLines, maxLines;
        public readonly long[] linesPerMap = new long[MAPS];

        // ---- edit / upload hooks ----
        public static SunCache Active;   // set by RaymarchFeature while -suncache 1 draws; null = every hook is a no-op
        /// A pending edit box [c0, c1) of one chunk. fresh = a player / tool edit (8.18 sec. 1.3a: within 25.6 m every near
        /// leg runs that frame). Fluid boxes are not fresh (task 270b6): flowing water near the camera would otherwise switch
        /// the near history off on every fluid tick; the near zone keeps its pre-270b6 behaviour there (the reuse-4 history
        /// refreshes each pixel within 4 frames, the fluid ticks at 6.5 Hz).
        struct EditBox { public int3x2 box; public bool fresh; }
        readonly Dictionary<int3, EditBox> _editPending = new Dictionary<int3, EditBox>();
        readonly List<EditBox> _editReady = new List<EditBox>();
        readonly List<int3> _staleChunks = new List<int3>();

        /// EditService: a voxel the CPU just wrote (beside its MarkDirty). Kept per chunk until the mirror holds it.
        public static void NotifyEditedVoxel(int3 v) => Active?.AddPending(v >> 7, v, v + 1, true);

        /// Task 270b6 (from agy/improvements wave 5): FluidOpListReadback's coalesced writes of one apply, the voxel box
        /// [lo, hiExcl) inside `chunk`. Before, a fluid write reached the cache only as its chunk's re-upload: every held
        /// tile the whole chunk crosses went stale (low priority, full 256-line tiles, every live slot). Now it is the
        /// edit path's exact line rectangles; a box too big for that falls back to stale tiles of the box (Build, step 1).
        public static void NotifyEditedBox(int3 chunk, int3 lo, int3 hiExcl) => Active?.AddPending(chunk, lo, hiExcl, false);

        void AddPending(int3 c, int3 lo, int3 hiExcl, bool fresh)
        {
            if (_editPending.TryGetValue(c, out var b))
                _editPending[c] = new EditBox { box = new int3x2(math.min(b.box.c0, lo), math.max(b.box.c1, hiExcl)), fresh = b.fresh | fresh };
            else _editPending[c] = new EditBox { box = new int3x2(lo, hiExcl), fresh = fresh };
        }

        /// TerrainClipmap: this chunk's GPU copy was just rewritten (2.4's "same place" hook).
        public static void NotifyChunkUploaded(int3 chunk)
        {
            var a = Active;
            if (a == null) return;
            if (a._editPending.TryGetValue(chunk, out var b)) { a._editPending.Remove(chunk); a._editReady.Add(b); }
            else a._staleChunks.Add(chunk);
        }

        // =====================================================================
        // Frame start: rotation, resets, demand
        // =====================================================================

        /// dirAt(hours) = the sun direction at those hours (SunCycle.DirectionAt). The frustum: camera at camVox (voxels), unit
        /// fwd / right / up, tan of the half fovs. Box = the tier-0 window [lo, hi) in voxels (y clipped to floor / ceiling).
        public void BeginFrame(int frameIndex, float hours, Func<float, float3> dirAt, float3 cam, float3 fwd, float3 right, float3 up,
                               float tanH, float tanV, int3 boxLo, int3 boxHi, int3 windowLo)
        {
            frame = frameIndex;
            camVox = cam;
            _boxLo = boxLo; _boxHi = boxHi;
            float dh = hours - _hours;
            if (dh < -12f) dh += 24f; else if (dh > 12f) dh -= 24f;
            _hoursPerFrame = (_haveCam && math.abs(dh) < 0.01f) ? math.lerp(_hoursPerFrame, dh, 0.1f) : 0f;
            _hours = hours;
            float3 sunNow = math.normalize(dirAt(hours));
            sunUp = sunNow.y > 0f;
            bool teleport = _haveCam && math.distance(cam, _lastCam) > TELEPORT_VOX;
            _lastCam = cam; _haveCam = true;
            if (!_lastWindowLo.Equals(windowLo))
            {
                // the window moved a chunk: F's lines start at the box's sun-side face, which moved (sec. 2.3)
                for (int i = 0; i < SLOTS; i++) MarkAllStale(maps[MAP_F].ring[i]);
                _lastWindowLo = windowLo;
            }
            int3 anchor = ((int3)math.floor(cam) >> 7) << 7;
            bool moving = math.abs(_hoursPerFrame) > 1e-9f;
            for (int k = 0; k < MAPS; k++)
            {
                var ms = maps[k];
                int P = Period(k);
                bool reset = forceReset || ms.cur < 0 || teleport || math.dot(sunNow, ms.ring[ms.cur].s) < math.cos(SUN_JUMP_RAD);
                if (reset)
                {
                    ms.cur = 0; ms.next = 1; ms.prev = -1;
                    NewSlot(k, 0, hours, dirAt, anchor);
                    NewSlot(k, 1, hours + _hoursPerFrame * 2f * P, dirAt, anchor);
                    ms.swapFrame = frame;
                    resets++;
                }
                else if (moving && frame - ms.swapFrame >= P)
                {
                    int recycled = ms.prev >= 0 ? ms.prev : 3 - ms.cur - ms.next;
                    ms.prev = ms.cur; ms.cur = ms.next; ms.next = recycled;
                    NewSlot(k, recycled, hours + _hoursPerFrame * 2f * P, dirAt, anchor);
                    ms.swapFrame = frame;
                    rotations++;
                }
                ms.demand = DemandRect(ms.ring[ms.cur], k, cam, fwd, right, up, tanH, tanV);
                if (moving) ms.demandNext = DemandRect(ms.ring[ms.next], k, cam, fwd, right, up, tanH, tanV);   // task 270b6: only steps 3-4 read it, both while moving
            }
            // F on its period with the clock STOPPED too (8.18 sec. 2.4: until step 2, F refreshes on its 64-frame period; while the
            // clock runs the rotation does it). F marches the shells, which stream in after an arrival: task 256's cliff1 F was
            // built while they loaded (4 % blocked vs 39 % rebuilt) and, with no rotation, never refreshed. Held tiles go stale and
            // rebuild at low priority inside the line budget (~25 k lines per 64 frames).
            var mf = maps[MAP_F];
            if (moving) _fRefreshFrame = frame;
            else if (mf.cur >= 0 && frame - _fRefreshFrame >= PERIOD_F) { MarkAllStale(mf.ring[mf.cur]); _fRefreshFrame = frame; }
            nearFresh = false;
            forceReset = false;
        }
        int _fRefreshFrame;

        void NewSlot(int k, int idx, float h, Func<float, float3> dirAt, int3 anchor)
        {
            maps[k].ring[idx].Init(dirAt(h), anchor, h, frame);
            ClearSlices.Add(k * SLOTS + idx);
        }

        static void MarkAllStale(Slot sl) { for (int i = 0; i < sl.key.Length; i++) if (sl.key[i] != KEY_NONE) sl.stale[i] = true; }

        public float Alpha(int k) => math.saturate((frame - maps[k].swapFrame) / (float)Period(k));

        /// The tile rect a slot of map k needs this frame, clamped to 32 x 32 around the camera's tile.
        /// Capture only (task 256's -suncachediag): every map resets at the next BeginFrame (a cold rebuild, as after a teleport).
        public bool forceReset;
        public bool demandAll;      // tests: every map demands a square round the camera (its whole 32 x 32 ring by default)
        public float demandAllVox;  // tests: > 0 = that square's radius in voxels (at most the ring)

        public int4 DemandRect(Slot sl, int k, float3 cam, float3 fwd, float3 right, float3 up, float tanH, float tanV)
        {
            float tx = TexelVox(k);
            if (demandAll)
            {
                int2 c = (int2)math.floor(sl.UV(cam) / tx - 0.5f) >> 4;
                int rr = demandAllVox > 0f ? math.min(16, (int)math.ceil(demandAllVox / (tx * 16f)) + 1) : 16;
                return new int4(c - rr, c + rr - 1);
            }
            float2 mn = new float2(float.MaxValue), mx = new float2(float.MinValue);
            if (k >= 3)
            {
                for (int c = 0; c < 8; c++)
                {
                    float3 p = new float3((c & 1) != 0 ? _boxHi.x : _boxLo.x, (c & 2) != 0 ? _boxHi.y : _boxLo.y, (c & 4) != 0 ? _boxHi.z : _boxLo.z);
                    float2 uv = sl.UV(p); mn = math.min(mn, uv); mx = math.max(mx, uv);
                }
            }
            else
            {
                float R = SCR.MAP_OUTER_VOX[k];
                float2 c0 = sl.UV(cam); mn = math.min(mn, c0); mx = math.max(mx, c0);
                for (int c = 0; c < 4; c++)
                {
                    float3 p = cam + R * (fwd + ((c & 1) != 0 ? tanH : -tanH) * right + ((c & 2) != 0 ? tanV : -tanV) * up);
                    float2 uv = sl.UV(p); mn = math.min(mn, uv); mx = math.max(mx, uv);
                }
            }
            float pad = 2f + 2f / tx;   // bilinear taps + the face origin's half-voxel offset
            int2 a = (int2)math.floor(mn / tx - 0.5f - pad), b = (int2)math.floor(mx / tx - 0.5f + pad);
            int2 ta = a >> 4, tb = b >> 4;
            int2 ct = (int2)math.floor(sl.UV(cam) / tx - 0.5f) >> 4;
            ta = math.max(ta, ct - 16); tb = math.min(tb, ct + 15);
            return new int4(ta, tb);
        }

        // =====================================================================
        // The budgeted build
        // =====================================================================

        public void Build()
        {
            Jobs.Clear();
            if (!sunUp) { _editReady.Clear(); _staleChunks.Clear(); return; }   // night: the cache idles (sec. 2.6)
            int built = 0;
            int stamp = frame + 1;

            // stale chunks -> stale tiles (every live slot, every map whose tiles they cross)
            foreach (var c in _staleChunks) { MarkStaleBox(c << 7, (c << 7) + 128); staleChunks++; }
            _staleChunks.Clear();

            // 1. edit boxes (exact line rectangles, every live slot), first and same frame (sec. 2.4)
            int dirtyBuilt = 0;
            int done = 0;
            for (; done < _editReady.Count; done++)
            {
                if (dirtyBuilt >= DIRTY_LINE_CAP && done > 0) break;
                var e = _editReady[done];
                var box = e.box;
                if (!e.fresh)
                {
                    // a fluid box: N0's texel rect in cur bounds its lines per slot (N1-N3 hold 1/4, 1/16, 1/64 of it).
                    // Over the cap, the box's held tiles go stale instead (step 3, inside the line budget): one flood
                    // spreading over a chunk must not queue 100 k unbudgeted lines in one frame.
                    fluidBoxes++;
                    int4 r0 = BoxTexels(maps[0].ring[maps[0].cur], 0, box.c0, box.c1);
                    if ((long)(r0.z - r0.x + 1) * (r0.w - r0.y + 1) > DIRTY_LINE_CAP) { MarkStaleBox(box.c0, box.c1); fluidBoxesStale++; continue; }
                }
                else if (math.distance(math.clamp(camVox, (float3)box.c0, (float3)box.c1), camVox) < NEAR_FRESH_VOX) nearFresh = true;
                dirtyBoxes++;
                for (int k = 0; k < 4; k++)
                {
                    int nSlots = LiveSlots(k, out int s0, out int s1, out int s2);
                    for (int i = 0; i < nSlots; i++)
                    {
                        int si = i == 0 ? s0 : (i == 1 ? s1 : s2);
                        dirtyBuilt += DirtyRect(maps[k].ring[si], k * SLOTS + si, k, box.c0, box.c1, stamp);
                    }
                }
            }
            _editReady.RemoveRange(0, done);
            built += dirtyBuilt; linesDirty += dirtyBuilt; dirtyLinesQueued += dirtyBuilt;

            // 2. cur: every demanded tile it does not hold, coarse maps first (the fallbacks), nearest first
            bool hit = false;
            bool moving = math.abs(_hoursPerFrame) > 1e-9f;
            foreach (int k in BuildOrder)
            {
                var ms = maps[k];
                int n = FullTiles(ms.ring[ms.cur], k * SLOTS + ms.cur, k, ms.demand, stamp, ref built, int.MaxValue, false, ref hit);
                linesCur += n;
            }
            // 3. stale tiles (low priority): cur; next while the clock runs (task 270b6: a stopped clock never swaps it in,
            // and its stale marks stay set until the clock runs again, the same low priority cur's own stale tiles get);
            // prev while it still has crossfade weight (Alpha < 1; LiveSlots)
            foreach (int k in BuildOrder)
            {
                var ms = maps[k];
                linesStale += FullTiles(ms.ring[ms.cur], k * SLOTS + ms.cur, k, ms.demand, stamp, ref built, int.MaxValue, true, ref hit);
                if (moving)
                    linesStale += FullTiles(ms.ring[ms.next], k * SLOTS + ms.next, k, ms.demandNext, stamp, ref built, int.MaxValue, true, ref hit);
                if (ms.prev >= 0 && Alpha(k) < 1f)
                    linesStale += FullTiles(ms.ring[ms.prev], k * SLOTS + ms.prev, k, ms.demand, stamp, ref built, int.MaxValue, true, ref hit);
            }
            // 4. next: its slice of the period (only while the clock runs: a stopped clock never swaps it in)
            if (moving)
                foreach (int k in BuildOrder)
                {
                    var ms = maps[k];
                    int missing = CountMissing(ms.ring[ms.next], ms.demandNext);
                    int framesLeft = math.max(1, Period(k) - (frame - ms.swapFrame));
                    int quota = (missing + framesLeft - 1) / framesLeft;
                    linesNext += FullTiles(ms.ring[ms.next], k * SLOTS + ms.next, k, ms.demandNext, stamp, ref built, quota, false, ref hit);
                }
            if (hit) budgetHits++;
            lastLines = built; maxLines = math.max(maxLines, built); linesTotal += built; framesBuilt++;
        }

        /// The slots of map k an edit or a stale chunk must reach, in s0..s2 (returns how many; unused = -1). Zero-alloc
        /// (task 270b6, from agy/improvements wave 5; was an IEnumerable, one allocation per call).
        ///   prev: only while its crossfade weight is above 0 (Alpha(k) < 1; the shader samples prev only then,
        ///         _SunCacheMapSel.z). Alpha only falls back below 1 through a rotation or a reset, and both recycle prev
        ///         (NewSlot clears it), so a prev skipped here is never sampled again. That holds with the clock running
        ///         backwards too: the rotation does not depend on the clock's direction.
        ///   cur:  always.
        ///   next: ALWAYS, the clock paused included. Gemini's version skipped next while paused, but next becomes cur at the
        ///         first rotation after the clock resumes (at once, if the pause outlasted a period), so an edit made during
        ///         the pause never reached it and the rotation showed the pre-edit shadow (test
        ///         SunCacheGpuTests.Manager_PausedClock_EditStillReachesNext_RotatedInCurIsNotStale).
        public int LiveSlots(int k, out int s0, out int s1, out int s2)
        {
            var ms = maps[k];
            int n = 0;
            s0 = s1 = s2 = -1;
            if (ms.prev >= 0 && Alpha(k) < 1f) { s0 = ms.prev; n = 1; }
            if (ms.cur >= 0) { if (n == 0) s0 = ms.cur; else s1 = ms.cur; n++; }
            if (ms.next >= 0) { if (n == 0) s0 = ms.next; else if (n == 1) s1 = ms.next; else s2 = ms.next; n++; }
            return n;
        }

        /// Full-tile jobs over rect r of one slot, nearest the camera's tile first (Chebyshev rings). staleOnly: rebuild held
        /// stale tiles; else claim tiles not held. Stops at the line budget (sets hit) or after `quota` tiles.
        int FullTiles(Slot sl, int slice, int k, int4 r, int stamp, ref int built, int quota, bool staleOnly, ref bool hit)
        {
            if (r.x > r.z || r.y > r.w || quota <= 0) return 0;
            float tx = TexelVox(k);
            int2 ct = (int2)math.floor(sl.UV(camVox) / tx - 0.5f) >> 4;
            int lines = 0;
            int rMax = math.max(math.max(math.abs(r.x - ct.x), math.abs(r.z - ct.x)), math.max(math.abs(r.y - ct.y), math.abs(r.w - ct.y)));
            for (int ring = 0; ring <= rMax; ring++)
            {
                int n = ring == 0 ? 1 : 8 * ring;
                for (int i = 0; i < n; i++)
                {
                    int2 t = RingTile(ct, ring, i);
                    if (t.x < r.x || t.x > r.z || t.y < r.y || t.y > r.w) continue;
                    int st = StorageTile(t.x, t.y);
                    bool holds = sl.key[st] == TileKey(t.x, t.y);
                    if (staleOnly ? !(holds && sl.stale[st]) : holds) continue;
                    if (sl.touched[st] == stamp) continue;              // a dirty rect wrote it this frame: claim next frame
                    if (built + TILE_LINES > lineBudget || Jobs.Count >= MAX_JOBS) { hit = true; return lines; }
                    Jobs.Add(new Job { x = (uint)slice | (1u << 8), y = (uint)(t.x << 4), z = (uint)(t.y << 4), w = 16u | (16u << 8) });
                    sl.key[st] = TileKey(t.x, t.y); sl.stale[st] = false; sl.touched[st] = stamp;
                    built += TILE_LINES; lines += TILE_LINES; linesPerMap[k] += TILE_LINES;
                    if (--quota <= 0) return lines;
                }
            }
            return lines;
        }

        /// The i-th tile of the Chebyshev ring `ring` around c (ring 0 = c).
        static int2 RingTile(int2 c, int ring, int i)
        {
            if (ring == 0) return c;
            int side = 2 * ring;
            if (i < side) return c + new int2(-ring + i, -ring);           // bottom, left to right (excl. right corner)
            i -= side; if (i < side) return c + new int2(ring, -ring + i);   // right, bottom to top
            i -= side; if (i < side) return c + new int2(ring - i, ring);    // top, right to left
            i -= side; return c + new int2(-ring, ring - i);                 // left, top to bottom
        }

        static int CountMissing(Slot sl, int4 r)
        {
            int n = 0;
            for (int tv = r.y; tv <= r.w; tv++) for (int tu = r.x; tu <= r.z; tu++) if (!sl.Holds(tu, tv)) n++;
            return n;
        }

        /// The texel rect of a voxel box [lo, hi) in a slot's map, padded one texel (SunCacheReference.MarkDirtyBox).
        public static int4 BoxTexels(Slot sl, int k, int3 lo, int3 hi)
        {
            float2 mn = new float2(float.MaxValue), mx = new float2(float.MinValue);
            for (int c = 0; c < 8; c++)
            {
                float3 p = new float3((c & 1) != 0 ? hi.x : lo.x, (c & 2) != 0 ? hi.y : lo.y, (c & 4) != 0 ? hi.z : lo.z);
                float2 uv = sl.UV(p); mn = math.min(mn, uv); mx = math.max(mx, uv);
            }
            float tx = TexelVox(k);
            int2 a = (int2)math.floor(mn / tx - 0.5f) - 1, b = (int2)math.ceil(mx / tx - 0.5f) + 1;
            return new int4(a, b);
        }

        /// Exact line jobs for an edit box in one slot: the box's texel rect cut per HELD tile (<= 16 x 16 each).
        int DirtyRect(Slot sl, int slice, int k, int3 lo, int3 hi, int stamp)
        {
            int4 r = BoxTexels(sl, k, lo, hi);
            int lines = 0;
            for (int tv = r.y >> 4; tv <= r.w >> 4; tv++)
            for (int tu = r.x >> 4; tu <= r.z >> 4; tu++)
            {
                if (!sl.Holds(tu, tv) || Jobs.Count >= MAX_JOBS) continue;
                int u0 = math.max(r.x, tu << 4), u1 = math.min(r.z, (tu << 4) + 15);
                int v0 = math.max(r.y, tv << 4), v1 = math.min(r.w, (tv << 4) + 15);
                if (u1 < u0 || v1 < v0) continue;
                uint w = (uint)(u1 - u0 + 1), h = (uint)(v1 - v0 + 1);
                Jobs.Add(new Job { x = (uint)slice, y = (uint)u0, z = (uint)v0, w = w | (h << 8) });
                sl.touched[StorageTile(tu, tv)] = stamp;
                lines += (int)(w * h); linesPerMap[k] += w * h;
            }
            return lines;
        }

        /// A voxel box whose mirror copy changed for a reason other than an edit: the held tiles it crosses go stale.
        void MarkStaleBox(int3 lo, int3 hi)
        {
            for (int k = 0; k < MAPS; k++)
            {
                int nSlots = LiveSlots(k, out int s0, out int s1, out int s2);
                for (int i = 0; i < nSlots; i++)
                {
                    var sl = maps[k].ring[i == 0 ? s0 : (i == 1 ? s1 : s2)];
                    int4 r = BoxTexels(sl, k, lo, hi);
                    int tu0 = r.x >> 4, tu1 = math.min(r.z >> 4, tu0 + 31), tv0 = r.y >> 4, tv1 = math.min(r.w >> 4, tv0 + 31);
                    for (int tv = tv0; tv <= tv1; tv++)
                    for (int tu = tu0; tu <= tu1; tu++)
                        if (sl.Holds(tu, tv)) sl.stale[StorageTile(tu, tv)] = true;
                }
            }
        }

        // =====================================================================
        // The shader's uniforms (Raymarch.compute _SunCacheSlot* / _SunCacheMapSel)
        // =====================================================================

        public void FillUniforms(float4[] S, float4[] U, float4[] V, float4[] A, float4[] sel)
        {
            for (int k = 0; k < MAPS; k++)
            {
                var ms = maps[k];
                for (int i = 0; i < SLOTS; i++)
                {
                    var sl = ms.ring[i];
                    int g = k * SLOTS + i;
                    S[g] = new float4(sl.s, TexelVox(k)); U[g] = new float4(sl.U, 0f); V[g] = new float4(sl.V, 0f);
                    A[g] = new float4((float3)sl.anchor, 0f);
                }
                bool live = sunUp && ms.cur >= 0;
                sel[k] = new float4(k * SLOTS + math.max(0, ms.cur), ms.prev >= 0 ? k * SLOTS + ms.prev : -1f, Alpha(k), live ? 1f : 0f);
            }
        }

        public int HeldTiles(int k, int idx) { int n = 0; foreach (uint key in maps[k].ring[idx].key) if (key != KEY_NONE) n++; return n; }

        public string Summary()
        {
            double f = math.max(1, framesBuilt);
            return $"[suncache] frames {framesBuilt}: lines/frame mean {linesTotal / f:F0} max {maxLines} (last {lastLines}); dirty {linesDirty} " +
                   $"(boxes {dirtyBoxes}), cur {linesCur}, stale {linesStale} (chunks {staleChunks}), next {linesNext}; budget {lineBudget} hits {budgetHits}; " +
                   $"resets {resets} rotations {rotations}; per map N0 {linesPerMap[0]} N1 {linesPerMap[1]} N2 {linesPerMap[2]} N3 {linesPerMap[3]} F {linesPerMap[4]}; " +
                   $"fluid boxes {fluidBoxes} (too big, stale {fluidBoxesStale})";
        }

        public void ResetCounters()
        {
            framesBuilt = linesTotal = linesDirty = linesCur = linesStale = linesNext = budgetHits = resets = rotations = 0;
            dirtyBoxes = dirtyLinesQueued = staleChunks = fluidBoxes = fluidBoxesStale = 0; lastLines = maxLines = 0;
            Array.Clear(linesPerMap, 0, linesPerMap.Length);
        }
    }
}
