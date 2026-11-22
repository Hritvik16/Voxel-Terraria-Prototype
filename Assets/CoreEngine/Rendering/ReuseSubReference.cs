// ==========================================
// Assets/CoreEngine/Rendering/ReuseSubReference.cs
//
// TASK 262 (R3 of PLAN_JITTER_PROOF_REUSE.md; owner Q-260 (a) 2026-11-22): the CPU twin of Raymarch.compute's
// SUB-PIXEL MISSES OUT OF THE BIG KERNEL (`-reusesub 1`; R3SunFetch, R3SkyBlock, the primary kernel's R3 branches,
// CSReuseSubCompact, CSReuseSubTrace). Read that block's header first; this file restates only what the tests pin.
//
// SUN (task 56's keyed reuse, a pixel off its tile's turn), records in the face form (SunLowReference.Record):
//   1. own key in the 2x2 probes -> its value (exact);  2. >= PRIOR_MIN 2x2 probes on the same face plane (SunShareT)
//   agreeing within AGREE -> the first one's value, QUEUED;  3. those probes disagree -> EDGE: trace inline;
//   4. otherwise the 4x4 block (row order from floor(ppf - 1.5)): own key anywhere -> exact; else >= PRIOR_MIN records
//   with the same normal within shareB (NearBad) agreeing -> QUEUED, disagreeing -> EDGE; 5. nothing -> inline.
//   A queued record is written flagged (FLAG_PRIOR); the compact + trace passes overwrite it with its own exact ray, so
//   after the frame the history is what the inline path would have written for that pixel.
// SKY (task 227's low path): an orphan takes the first 4x4 block record with samples, the same normal and NearBad 0 at
//   SkyShareT(v, 4), for this frame's shade (counts capped at PRIOR_N); its record keeps its own empty values, flagged in
//   b's top bit; the trace pass folds its own sample in (before CSSkyFillTrace): the inline orphan's record exactly.
// ==========================================

using System;
using System.Collections.Generic;
using Unity.Mathematics;

public static class ReuseSubReference
{
    public const int CAP = 65536;                 // R3_CAP
    public const uint SKY_Q = 0x80000000u;        // R3_SKY_Q
    public const uint KIND_NONE = 0u, KIND_KEY = 1u, KIND_PRIOR = 2u, KIND_EDGE = 3u, KIND_BLOCK_KEY = 4u, KIND_BLOCK_PRIOR = 5u;

    /// R3NearBad: same normal and every axis within floor(t) voxels (the plane offset included). 0 = compatible.
    public static int NearBad(int3 v, int3 n, int3 rv, int3 rn, float t)
    {
        int3 dn = math.abs(rn - n), d = math.abs(rv - v);
        int over = math.max(0, math.cmax(d) - (int)math.floor(t));
        return dn.x + dn.y + dn.z + over;
    }

    /// The 4x4 block's first cell (row order, k = x + 4 y): floor(ppf - 1.5). It always holds SunHistFetch's 2x2 probes.
    public static int2 BlockOrigin(float2 ppf) => (int2)math.floor(ppf - 1.5f);

    /// The shader's shareB for the sun block: 2 px of footprint at the face's distance, plus one voxel.
    public static float SunShareB(int3 v, float3 camVox, float pixelAngle) =>
        1f + 4f * math.length(new float3(v) + 0.5f - camVox) * pixelAngle;

    /// R3SunFetch. `hist` = last frame's face-form records. Returns a KIND_*; vis is the value for KEY / PRIOR / BLOCK_*.
    public static uint SunFetch(SunLowReference.Record[] hist, int w, int h, float2 ppf, int3 fv, int3 fn, float shareT, float shareB,
                                out float vis)
    {
        vis = 1f;
        uint key = SkyVisReference.OriginKey(fv + fn);
        int2[] probes = SunLowReference.Probes(ppf);
        bool keyHit = false; float keyVis = 1f;
        uint nComp = 0u; float pFirst = 1f, pMin = 2f, pMax = -1f;
        for (int q = 0; q < 4; q++)
        {
            int2 pp = probes[q];
            if (pp.x < 0 || pp.y < 0 || pp.x >= w || pp.y >= h) continue;
            var hv = hist[pp.y * w + pp.x];
            if (!hv.Has) continue;
            hv.Face(out int3 hvV, out int3 hvN);
            if (SkyVisReference.OriginKey(hvV + hvN) == key) { if (!keyHit) { keyHit = true; keyVis = hv.Vis; } }
            else if (SkyFillReference.ShareBad(fv, fn, hvV, hvN, shareT) == 0)
            {
                if (nComp == 0u) pFirst = hv.Vis;
                pMin = math.min(pMin, hv.Vis); pMax = math.max(pMax, hv.Vis); nComp++;
            }
        }
        if (keyHit) { vis = keyVis; return KIND_KEY; }
        if (nComp >= SunLowReference.PRIOR_MIN) { if (pMax - pMin <= SunLowReference.AGREE) { vis = pFirst; return KIND_PRIOR; } return KIND_EDGE; }
        int2 b0 = BlockOrigin(ppf);
        uint bComp = 0u; float bFirst = 1f, bMin = 2f, bMax = -1f;
        for (int k = 0; k < 16; k++)
        {
            int2 pp = b0 + new int2(k & 3, k >> 2);
            if (pp.x < 0 || pp.y < 0 || pp.x >= w || pp.y >= h) continue;
            var hv = hist[pp.y * w + pp.x];
            if (!hv.Has) continue;
            hv.Face(out int3 hvV, out int3 hvN);
            if (SkyVisReference.OriginKey(hvV + hvN) == key) { vis = hv.Vis; return KIND_BLOCK_KEY; }   // the shader stops scanning here
            if (NearBad(fv, fn, hvV, hvN, shareB) == 0)
            {
                if (bComp == 0u) bFirst = hv.Vis;
                bMin = math.min(bMin, hv.Vis); bMax = math.max(bMax, hv.Vis); bComp++;
            }
        }
        if (bComp >= SunLowReference.PRIOR_MIN) { if (bMax - bMin <= SunLowReference.AGREE) { vis = bFirst; return KIND_BLOCK_PRIOR; } return KIND_EDGE; }
        return KIND_NONE;
    }

    /// The GPU's SkyRec {v, a, b}: v = S 12b | B 12b << 12 | nS << 24 | nB << 28; (a, b) = the face; b == REQ_NONE = none.
    public struct SkyRec
    {
        public uint v, a, b;
        public bool Has => b != SkyFillReference.REQ_NONE;
        public static SkyRec None => new SkyRec { v = 0u, a = 0u, b = SkyFillReference.REQ_NONE };
        public static SkyRec Make(int3 vox, int3 n, float s, uint cs, float bv, uint cb)
        {
            uint2 ab = SkyFillReference.ReqPack(vox, n);
            return new SkyRec { v = (uint)math.round(s * 4095f) | ((uint)math.round(bv * 4095f) << 12) | (cs << 24) | (cb << 28), a = ab.x, b = ab.y };
        }
        public float S => (v & 0xFFFu) / 4095f;
        public float B => ((v >> 12) & 0xFFFu) / 4095f;
        public uint CS => (v >> 24) & 0xFu;
        public uint CB => (v >> 28) & 0xFu;
    }

    /// R3SkyBlock: the first block record (row order) with samples and NearBad 0 at shareB. -1 = none, else its index.
    public static int SkyBlock(SkyRec[] hist, int w, int h, float2 ppf, int3 fv, int3 fn, float shareB)
    {
        int2 b0 = BlockOrigin(ppf);
        for (int k = 0; k < 16; k++)
        {
            int2 pp = b0 + new int2(k & 3, k >> 2);
            if (pp.x < 0 || pp.y < 0 || pp.x >= w || pp.y >= h) continue;
            var hv = hist[pp.y * w + pp.x];
            if (!hv.Has || (hv.v >> 24) == 0u) continue;
            SkyFillReference.ReqUnpack(hv.a, hv.b, out int3 hvV, out int3 hvN);
            if (NearBad(fv, fn, hvV, hvN, shareB) == 0) return pp.y * w + pp.x;
        }
        return -1;
    }

    /// What one pixel of the sun's task-56 path did this frame.
    public struct SunPixel { public uint kind; public bool queued, inline; public float shade; }

    /// One frame of the sun half, every pixel off its tile's turn (the R3 case). `face` says what each pixel shows,
    /// `prevPixel` where its point was last frame, `trace` the exact ray of a face. r3 = false: today's path (2x2 key,
    /// else inline). r3 = true: the primary part, then CSReuseSubCompact (row order: the GPU's list order differs, which
    /// changes nothing: each entry writes only its own record) and CSReuseSubTrace. `queuedList` = the compact list.
    public static SunPixel[] SunFrame(SunLowReference.Record[] histR, SunLowReference.Record[] histW, int w, int h, bool r3,
                                      SunLowReference.FaceAt face, Func<int3, int3, float2> prevPixel, Func<int3, float> shareT,
                                      Func<int3, float> shareB, Func<int3, int3, float> trace, List<int> queuedList, int cap = CAP)
    {
        var px = new SunPixel[w * h];
        for (int py = 0; py < h; py++)
        for (int pxx = 0; pxx < w; pxx++)
        {
            int idx = py * w + pxx;
            if (!face(pxx, py, out int3 v, out int3 n)) { histW[idx] = SunLowReference.None; px[idx].shade = -1f; continue; }
            float vis; uint kind; uint flags = 0u;
            if (!r3)
            {
                kind = SunLowReference.Fetch(histR, w, h, prevPixel(v, n), v, n, 0f, out vis, out _) == 1u ? KIND_KEY : KIND_NONE;
                if (kind != KIND_KEY) { vis = trace(v, n); px[idx].inline = true; }
            }
            else
            {
                kind = SunFetch(histR, w, h, prevPixel(v, n), v, n, shareT(v), shareB(v), out vis);
                if (kind == KIND_PRIOR || kind == KIND_BLOCK_PRIOR) { px[idx].queued = true; flags = SunLowReference.FLAG_PRIOR; }
                else if (kind != KIND_KEY && kind != KIND_BLOCK_KEY) { vis = trace(v, n); px[idx].inline = true; }
            }
            px[idx].kind = kind; px[idx].shade = vis;
            histW[idx] = SunLowReference.Make(vis, v, n, flags);
        }
        if (!r3) return px;
        // CSReuseSubCompact
        queuedList?.Clear();
        int count = 0;
        var list = new List<int>();
        for (int idx = 0; idx < w * h; idx++)
        {
            var r = histW[idx];
            if (!r.Has || (r.v & SunLowReference.FLAG_PRIOR) == 0u) continue;
            int s = count++;
            if (s < cap) list.Add(idx); else histW[idx] = SunLowReference.None;
        }
        queuedList?.AddRange(list);
        // CSReuseSubTrace
        foreach (int idx in list)
        {
            histW[idx].Face(out int3 v, out int3 n);
            histW[idx] = SunLowReference.Make(trace(v, n), v, n, 0u);
        }
        return px;
    }
}
