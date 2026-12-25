// ==========================================
// Assets/CoreEngine/Rendering/SunCacheGpuTwin.cs
//
// TASK 256: the CPU twin of the GPU cached sun shadow (Raymarch.compute CSSunCacheBuild / CSSunCacheClear / ScSampleSlot /
// ScSampleMap / ScSampleCascade / SunCacheShadow), driven by the real SunCache state machine's jobs, so a test can hold the
// shader's answers against the oracle (SunCacheReference.Lookup) on the same scene. EditMode runs -nographics: no GPU here.
//
// Twinned: the storage (15 slices x 512 x 512 words, 15 x 32 x 32 keys, `& 511` / `& 31`), the job execution (full tiles
// write their key; dirty rectangles rewrite held lines), the tap order and span rule, the crossfade, the cascade fallback
// and blend band, the near zone (NotLit, cap 128, slack 2, blend 9.6-12.8 m) with the history record codes, and the ONE
// merged ray (contact + leg = TraceShadowRay from §6.5's origin with a distance cap). Line words come from
// SunCacheReference.BuildLine (the oracle's build): the shader's line loop differs only by exact air / solid-brick leaps.
// F is a stub here (never blocked), as in the oracle.
// ==========================================
using Unity.Mathematics;
using SCR = VoxelEngine.Rendering.SunCacheReference;

namespace VoxelEngine.Rendering
{
    public sealed class SunCacheGpuTwin
    {
        public readonly uint[][] tex = new uint[SunCache.SLICES][];
        public readonly uint[][] keys = new uint[SunCache.SLICES][];
        public readonly SCR.MirrorBox mirror;
        public long linesBuilt;
        public readonly float4[] S = new float4[SunCache.SLICES], U = new float4[SunCache.SLICES], V = new float4[SunCache.SLICES],
                                 A = new float4[SunCache.SLICES], Sel = new float4[SunCache.MAPS];
        public bool near = true;

        readonly SCR _ref;
        readonly SCR.Slot[] _rs = new SCR.Slot[SunCache.SLICES];

        public SunCacheGpuTwin(SCR.MirrorBox mirror)
        {
            this.mirror = mirror;
            _ref = new SCR(mirror);
            for (int g = 0; g < SunCache.SLICES; g++)
            {
                tex[g] = new uint[512 * 512];
                keys[g] = new uint[1024];
                for (int i = 0; i < 1024; i++) keys[g][i] = 0xDEADBEEFu;   // GPU garbage until the first clear
            }
        }

        /// The frame's GPU work, in the dispatch order: key clears, then the build jobs; then the uniforms.
        public void Execute(SunCache sc)
        {
            foreach (int g in sc.ClearSlices) for (int i = 0; i < 1024; i++) keys[g][i] = SunCache.KEY_NONE;
            sc.ClearSlices.Clear();
            foreach (var j in sc.Jobs)
            {
                int g = (int)(j.x & 0xFFu);
                bool full = ((j.x >> 8) & 1u) != 0u;
                int gu0 = (int)j.y, gv0 = (int)j.z, w = (int)(j.w & 0xFF), h = (int)((j.w >> 8) & 0xFF);
                int k = g / 3, idx = g % 3;
                var sl = sc.maps[k].ring[idx];
                var rs = _rs[g] ?? (_rs[g] = new SCR.Slot());
                rs.s = sl.s; rs.U = sl.U; rs.V = sl.V; rs.anchor = sl.anchor;
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int gu = gu0 + x, gv = gv0 + y;
                    uint word = k == SunCache.MAP_F ? 0u : _ref.BuildLine(rs, k, gu, gv, out _);
                    tex[g][((gv & 511) << 9) | (gu & 511)] = word;
                    linesBuilt++;
                }
                if (full) keys[g][(((gv0 >> 4) & 31) << 5) | ((gu0 >> 4) & 31)] = SunCache.TileKey(gu0 >> 4, gv0 >> 4);
            }
            sc.FillUniforms(S, U, V, A, Sel);
        }

        // ---------------- the lookup (Raymarch.compute, line for line) ----------------

        public struct Look { public float vis, span; public bool contactOnly; }

        bool SampleSlot(int g, float3 Q, bool isF, out float vis, ref float span)
        {
            float3 s = S[g].xyz, u = U[g].xyz, v = V[g].xyz, a = A[g].xyz;
            float tx = S[g].w;
            float3 r = Q - a;
            float2 uv = (new float2(math.dot(r, u), math.dot(r, v)) - SCR.LINE_OFFSET_VOX) / tx - 0.5f;
            int2 i0 = (int2)math.floor(uv);
            float2 w = uv - i0;
            float dq = math.dot(a - Q, s) + SCR.DEPTH_BASE_VOX;
            float acc = 0f;
            bool ok = true;
            for (int j = 0; j < 2; j++)
            for (int i = 0; i < 2; i++)
            {
                int gu = i0.x + i, gv = i0.y + j;
                int tu = gu >> 4, tv = gv >> 4;
                if (keys[g][((tv & 31) << 5) | (tu & 31)] != SunCache.TileKey(tu, tv)) ok = false;
                uint word = tex[g][((gv & 511) << 9) | (gu & 511)];
                float wt = (i == 0 ? 1f - w.x : w.x) * (j == 0 ? 1f - w.y : w.y);
                if (isF) acc += wt * (word & 1u);
                else
                {
                    bool lit = word == SCR.CLEAR || dq <= (word >> 16) * (1f / 16f) + SCR.EPS_VOX;
                    if (ok && !lit) span = math.max(span, dq - (word & 0xFFFFu) * (1f / 16f));
                    acc += lit ? wt : 0f;
                }
            }
            vis = acc;
            return ok;
        }

        bool SampleMap(int k, float3 Q, out float vis, ref float span)
        {
            vis = 0f;
            float4 sel = Sel[k];
            if (sel.w == 0f) return false;
            if (!SampleSlot((int)sel.x, Q, k == 4, out float vc, ref span)) return false;
            vis = vc;
            if (sel.y >= 0f && sel.z < 1f && SampleSlot((int)sel.y, Q, k == 4, out float vp, ref span)) vis = math.lerp(vp, vc, sel.z);
            return true;
        }

        public Look SampleCascade(float3 Q, int k, float distVox)
        {
            var L = new Look { vis = 1f, span = 0f, contactOnly = true };
            int m = k; float v = 0f; bool found = false;
            for (; m < 4; m++) if (SampleMap(m, Q, out v, ref L.span)) { found = true; break; }
            if (!found) return L;
            L.contactOnly = false;
            if (m == k && m + 1 < 4)
            {
                float outer = 128f * (1 << m), start = outer * (1f - SCR.BLEND_BAND);
                if (distVox > start && SampleMap(m + 1, Q, out float v2, ref L.span)) v = math.lerp(v, v2, math.saturate((distVox - start) / (outer * SCR.BLEND_BAND)));
            }
            L.vis = v;
            return L;
        }

        public static int PickMap(float d) => d < 128f ? 0 : (d < 256f ? 1 : (d < 512f ? 2 : 3));

        public struct Out { public float vis, histOut; public bool leg, capped, fromHist, contactOnly; public int steps; }

        /// SunCacheShadow. histHit / histCode = the keyed history's record (only on a frame off the face's turn); fresh = an edit
        /// came near this frame. Hard shadows (kSoft 0), as the oracle.
        public Out Shadow(int3 voxel, int3 normal, float3 sunNow, float distVox, bool histHit = false, float histCode = 0f, bool fresh = false)
        {
            var o = new Out { histOut = -1f };
            float3 s = math.normalize(sunNow);
            float3 Q = (float3)(voxel + normal) + 0.5f + s * SCR.CONTACT_CELLS;
            var L = SampleCascade(Q, PickMap(distVox), distVox);
            bool zone = near && !L.contactOnly && distVox < SCR.NEAR_ZONE_VOX;
            bool wantLeg = zone && L.vis < 1f;
            bool fromHist = wantLeg && histHit && !fresh;
            float need = L.span + SCR.NEAR_LEG_SLACK_VOX;
            bool capped = need > SCR.NEAR_LEG_CAP;
            bool runLeg = wantLeg && !fromHist;
            float cap = SCR.CONTACT_CELLS + (runLeg ? math.min(need, SCR.NEAR_LEG_CAP) : 0f);
            float hitT = Ray(voxel + normal, s, cap, out o.steps);
            bool blocked = hitT >= 0f;
            o.contactOnly = L.contactOnly;
            if (blocked && hitT < SCR.CONTACT_CELLS) { o.vis = 0f; return o; }
            float vn = L.vis;
            if (wantLeg)
            {
                if (fromHist) { vn = histCode > 1.5f ? L.vis : histCode; o.histOut = histCode; o.fromHist = true; }
                else { vn = blocked ? 0f : (capped ? L.vis : 1f); o.histOut = blocked ? 0f : (capped ? 2f : 1f); o.leg = true; o.capped = capped; }
            }
            float vis = zone ? math.lerp(vn, L.vis, math.saturate((distVox - 96f) / (SCR.NEAR_ZONE_VOX - 96f))) : L.vis;
            o.vis = vis;   // x (1 - F): F never blocks in the twin
            return o;
        }

        /// TraceShadowRay's tier-0 DDA from the origin cell's centre, the origin cell included, while the cell's entry t is
        /// under maxDist. Returns the blocking cell's entry t, or -1.
        public float Ray(int3 originCell, float3 dir, float maxDist, out int steps)
        {
            steps = 0;
            float3 d = math.normalize(dir);
            d = new float3(math.abs(d.x) < 1e-6f ? (d.x >= 0 ? 1e-6f : -1e-6f) : d.x, math.abs(d.y) < 1e-6f ? (d.y >= 0 ? 1e-6f : -1e-6f) : d.y,
                           math.abs(d.z) < 1e-6f ? (d.z >= 0 ? 1e-6f : -1e-6f) : d.z);
            int3 c = originCell;
            float3 p = (float3)c + 0.5f;
            int3 st = (int3)math.sign(d);
            float3 tDelta = math.abs(1f / d);
            float3 tMax = new float3(st.x > 0 ? (c.x + 1f - p.x) : (p.x - c.x), st.y > 0 ? (c.y + 1f - p.y) : (p.y - c.y),
                                     st.z > 0 ? (c.z + 1f - p.z) : (p.z - c.z)) * tDelta;
            float t = 0f;
            int guard = 4 * (mirror.size.x + mirror.size.y + mirror.size.z) + 8;
            while (t < maxDist && guard-- > 0)
            {
                int3 l = c - mirror.lo;
                if ((uint)l.x >= (uint)mirror.size.x || (uint)l.y >= (uint)mirror.size.y || (uint)l.z >= (uint)mirror.size.z) return -1f;
                steps++;
                if (mirror.Solid(c)) return t;
                if (tMax.x < tMax.y) { if (tMax.x < tMax.z) { c.x += st.x; t = tMax.x; tMax.x += tDelta.x; } else { c.z += st.z; t = tMax.z; tMax.z += tDelta.z; } }
                else { if (tMax.y < tMax.z) { c.y += st.y; t = tMax.y; tMax.y += tDelta.y; } else { c.z += st.z; t = tMax.z; tMax.z += tDelta.z; } }
            }
            return -1f;
        }
    }
}
