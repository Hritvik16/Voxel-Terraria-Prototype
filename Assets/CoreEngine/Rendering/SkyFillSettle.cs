// Assets/CoreEngine/Rendering/SkyFillSettle.cs
//
// TASK 270b (look, owner 2026-11-28: task 270's P1): the CPU half of SKY FILL SETTLES (`-skyfillsettle 1`,
// RaymarchFeature.SkyFillSettle; Raymarch.compute block of that name). A settled sky half (16+ samples) moves slowly
// (1/32 on every other sample), so an edit must RESET the faces around it, or the shade light lags behind the dig.
// This class turns edits into reset boxes the shader tests each face's voxel against:
//   EditService -> NotifyEditedVoxel (a voxel box per chunk, kept until the mirror holds that chunk),
//   TerrainClipmap -> NotifyChunkUploaded (the chunk's box becomes live: the GPU now traces the new geometry),
//   RaymarchFeature -> BeginFrame once per frame, then FillUniforms.
// A live box is the edit box grown by Radius(its largest side) on every side (4 x the side: an s-sized edit changes a face's
// sky by at most ~s^2/(pi d^2), < 2 % at d = 4 s; a fixed 3.2 m made 19 % of the dark pixels around a 1-voxel dig jump by
// > 25 % on the dig frame) and stays live LIVE_FRAMES frames (covers an
// upload landing a frame before or after the dispatch). More than MAX_BOXES live: the rest are merged into the last
// slot's bounding box (resets more faces, never fewer). Pending boxes whose chunk never uploads (outside the mirror)
// are dropped after PENDING_FRAMES. Main thread only (edits and uploads are main-thread, CLAUDE.md single-writer).
// Memory: a few small lists; no GPU buffer (16 float4 uniforms).

using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace VoxelEngine.Rendering
{
    public static class SkyFillSettle
    {
        public const int RESET_RADIUS_MIN = 4, RESET_RADIUS_MAX = 32, RESET_RADIUS_PER_VOX = 4;   // 0.4 m .. 3.2 m
        /// Reset radius (voxels) of an edit box whose largest side is `ext` voxels.
        public static int Radius(int ext) => math.clamp(ext * RESET_RADIUS_PER_VOX, RESET_RADIUS_MIN, RESET_RADIUS_MAX);
        public const int LIVE_FRAMES = 2;
        public const int MAX_BOXES = 8;          // Raymarch.compute SKY_SETTLE_BOXES
        public const int PENDING_FRAMES = 600;

        /// Set by RaymarchFeature while sky fill draws with settle on; false = every hook is a no-op.
        public static bool Active;

        struct Pending { public int3 lo, hi; public int frame; }
        /// The core's radius: faces this near the edit reset fully (count 1), the rest of the box softly (count 4).
        public static int CoreRadius(int ext) => math.min(Radius(ext), ext + 3);

        struct Live { public int3 lo, hi; public int until, core; }

        static readonly Dictionary<int3, Pending> _pending = new Dictionary<int3, Pending>();
        static readonly List<int3x2> _ready = new List<int3x2>();
        static readonly List<Live> _live = new List<Live>();
        static readonly List<int3> _drop = new List<int3>();
        static int _frame;

        /// Boxes made live so far (capture lines / tests).
        public static int BoxesMadeLive;
        /// Live boxes this frame (after merging, <= MAX_BOXES).
        public static int BoxCount { get; private set; }
        static readonly Vector4[] _lo = new Vector4[MAX_BOXES], _hi = new Vector4[MAX_BOXES];

        public static void NotifyEditedVoxel(int3 v)
        {
            if (!Active) return;
            int3 c = v >> 7;   // CoordMath.VoxelToChunk (128-voxel chunks)
            if (_pending.TryGetValue(c, out var p)) { p.lo = math.min(p.lo, v); p.hi = math.max(p.hi, v + 1); _pending[c] = p; }
            else _pending[c] = new Pending { lo = v, hi = v + 1, frame = _frame };
        }

        public static void NotifyChunkUploaded(int3 chunk)
        {
            if (!Active) return;
            if (_pending.TryGetValue(chunk, out var p)) { _pending.Remove(chunk); _ready.Add(new int3x2(p.lo, p.hi)); }
        }

        /// Once per frame, before FillUniforms.
        public static void BeginFrame(int frame)
        {
            _frame = frame;
            if (!Active) { Clear(); return; }
            foreach (var b in _ready) { int r = Radius(math.cmax(b.c1 - b.c0)); _live.Add(new Live { lo = b.c0 - r, hi = b.c1 + r, until = frame + LIVE_FRAMES, core = r - CoreRadius(math.cmax(b.c1 - b.c0)) }); BoxesMadeLive++; }
            _ready.Clear();
            _live.RemoveAll(l => l.until <= frame);
            if (_pending.Count > 0)
            {
                _drop.Clear();
                foreach (var kv in _pending) if (frame - kv.Value.frame > PENDING_FRAMES) _drop.Add(kv.Key);
                foreach (var k in _drop) _pending.Remove(k);
            }
            int n = math.min(_live.Count, MAX_BOXES);
            for (int i = 0; i < n; i++) { _lo[i] = V(_live[i].lo, _live[i].core); _hi[i] = V(_live[i].hi); }
            if (_live.Count > MAX_BOXES)
            {
                int3 lo = _live[MAX_BOXES - 1].lo, hi = _live[MAX_BOXES - 1].hi;
                for (int i = MAX_BOXES; i < _live.Count; i++) { lo = math.min(lo, _live[i].lo); hi = math.max(hi, _live[i].hi); }
                _lo[MAX_BOXES - 1] = V(lo, 0); _hi[MAX_BOXES - 1] = V(hi);
            }
            BoxCount = n;
        }

        public static void Clear()
        {
            _pending.Clear(); _ready.Clear(); _live.Clear(); BoxCount = 0;
        }

        public static bool ResetHit(int3 v) => ResetCap(v) < 15u;

        /// The sky count cap for one voxel (the CPU twin of Raymarch.compute SkySettleReset), on this frame's boxes: 15 = no reset.
        public static uint ResetCap(int3 v)
        {
            uint r = 15u;
            for (int i = 0; i < BoxCount; i++)
            {
                int3 lo = new int3((int)_lo[i].x, (int)_lo[i].y, (int)_lo[i].z), hi = new int3((int)_hi[i].x, (int)_hi[i].y, (int)_hi[i].z);
                int m = math.min(math.cmin(v - lo), math.cmin(hi - 1 - v));
                r = math.min(r, m < 0 ? 15u : m >= (int)_lo[i].w ? 1u : SkyFillReference.SETTLE_RESET_N);
            }
            return r;
        }

        public static Vector4[] BoxLo => _lo;
        public static Vector4[] BoxHi => _hi;

        static Vector4 V(int3 v, int w = 0) => new Vector4(v.x, v.y, v.z, w);
    }
}
