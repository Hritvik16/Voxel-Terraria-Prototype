// Assets/CoreEngine/Rendering/RayStatsReport.cs
//
// TASK 244 (capture only; PERF_SLICE_BUDGETS sec. 4 / P5, levers F4 and F6): turns the RayStats counters
// (Raymarch.compute, RaymarchFeature.CollectRayStats / -raystats 1) into the capture report's table. CPU only, no Unity
// objects: the layout and the histogram bins are the shader's (RS_HDR / RS_REC / RS_HIST, RayStatsBin), twinned here and
// pinned by RayStatsReportTests.
//   [0] frames, [1] in-bounds primary pixels, [2..7] the history counters (task 257, HistLine); then 12 records of 200 uints: kind (0 primary, 1 sun, 2 sky)
//   x 4 + band (0-10 m, 10-40 m, 40-82 m, 82 m+ / no hit): [0] rays, [1] steps, [2] tier-0 steps, [3] blocked, [4] blocked
//   by a tier-0 leaf voxel, [5] stopped by the foliage early-out (task 245), [6] primary hit is wood, [7] primary hit is
//   ground (task 248, the shader's RayStatsMatClass), [8..199] steps-per-ray histogram.

using System.Text;

namespace VoxelEngine.Rendering
{
    public static class RayStatsReport
    {
        public const int HDR = 8, REC = 200, HIST = 8, BINS = 192, KINDS = 3, BANDS = 4;
        /// Record slots of the primary-hit material split (task 248): leaf reuses [4]; other = hit - leaf - wood - ground.
        public const int LEAF = 4, WOOD = 6, GROUND = 7;
        /// Task 250: the PRIMARY record's [5] counts grass-fringe hits (137 / 146); a primary ray never takes the foliage
        /// early-out, so the slot was always 0 there (sun / sky records keep [5] = folstop). No record growth.
        public const int FRINGE = 5;
        /// Task 256: 8 words after the records, the sun cache path's counters (Raymarch.compute RS_SC = 2408).
        public const int SC = HDR + KINDS * BANDS * REC, SC_WORDS = 8;
        /// Task 262: 8 words after those, R3's (-reusesub 1) decisions (Raymarch.compute RS_R3 = 2416; R3Line).
        public const int R3 = SC + SC_WORDS, R3_WORDS = 8;
        public const int LEN = R3 + R3_WORDS;   // = RaymarchFeature.RAYSTATS_LEN
        public static readonly string[] KindNames = { "primary", "sun", "sky" };
        public static readonly string[] BandNames = { "0-10 m", "10-40 m", "40-82 m", "82 m+" };

        /// The shader's RayStatsBin: 0-63 exact, 64-1087 in 16s, 1088-5119 in 64s, 191 = 5120 and over.
        public static int Bin(uint s) => s < 64u ? (int)s : (s < 1088u ? 64 + (int)((s - 64u) >> 4) : (int)System.Math.Min(128u + ((s - 1088u) >> 6), 191u));
        /// Smallest step count that falls in bin b.
        public static uint BinLow(int b) => b < 64 ? (uint)b : (b < 128 ? 64u + (uint)(b - 64) * 16u : 1088u + (uint)(b - 128) * 64u);
        /// Largest step count in bin b (uint.MaxValue for the last, open bin).
        public static uint BinHigh(int b) => b >= BINS - 1 ? uint.MaxValue : BinLow(b + 1) - 1u;

        public static int Rec(int kind, int band) => HDR + (kind * BANDS + band) * REC;

        /// The q-quantile of a histogram (q in (0, 1]) as the bin holding it: [lo, hi]; false when empty.
        public static bool Quantile(ulong[] hist, double q, out uint lo, out uint hi)
        {
            lo = hi = 0u;
            ulong total = 0;
            foreach (ulong h in hist) total += h;
            if (total == 0) return false;
            double want = q * total;
            ulong cum = 0;
            for (int b = 0; b < hist.Length; b++)
            {
                cum += hist[b];
                if (cum >= want && hist[b] > 0) { lo = BinLow(b); hi = BinHigh(b); return true; }
            }
            lo = BinLow(hist.Length - 1); hi = BinHigh(hist.Length - 1);
            return true;
        }

        /// Histogram of one kind over a set of bands (bandMask bit k = band k).
        public static ulong[] Hist(uint[] d, int kind, int bandMask)
        {
            var h = new ulong[BINS];
            for (int band = 0; band < BANDS; band++)
            {
                if ((bandMask & (1 << band)) == 0) continue;
                int r = Rec(kind, band);
                for (int b = 0; b < BINS; b++) h[b] += d[r + HIST + b];
            }
            return h;
        }

        static string Q(ulong[] h, double q)
        {
            if (!Quantile(h, q, out uint lo, out uint hi)) return "-";
            if (hi == uint.MaxValue) return $">={lo}";
            return lo == hi ? lo.ToString() : $"{lo}-{hi}";
        }

        static void Row(StringBuilder sb, uint[] d, int kind, int bandMask, string bandName, double frames, ulong pixels)
        {
            ulong rays = 0, steps = 0, t0 = 0, blk = 0, leaf = 0, fol = 0;
            for (int band = 0; band < BANDS; band++)
            {
                if ((bandMask & (1 << band)) == 0) continue;
                int r = Rec(kind, band);
                rays += d[r]; steps += d[r + 1]; t0 += d[r + 2]; blk += d[r + 3]; leaf += d[r + 4]; if (kind != 0) fol += d[r + 5];   // task 250: primary [5] = fringe hits, not folstop
            }
            ulong[] h = Hist(d, kind, bandMask);
            double avg = rays > 0 ? (double)steps / rays : 0.0;
            sb.Append($"    {KindNames[kind],-8}{bandName,-9}{rays / frames,11:N0}{(pixels > 0 ? 100.0 * rays / pixels : 0.0),7:F1}%" +
                      $"{steps / frames,13:N0}{avg,8:F1}{Q(h, 0.5),11}{Q(h, 0.95),11}" +
                      $"{(steps > 0 ? 100.0 * t0 / steps : 0.0),8:F0}%{(rays > 0 ? 100.0 * blk / rays : 0.0),8:F0}%{(rays > 0 ? 100.0 * leaf / rays : 0.0),7:F0}%{(rays > 0 ? 100.0 * fol / rays : 0.0),7:F1}%\n");
        }

        /// Task 248 (WORLD_FILL_BUDGET sec. 5 E1): the PRIMARY rays of a set of bands split by what they hit, in rays (summed
        /// over the window). other = voxel hits that are neither leaf, wood nor ground (water, fluids, placed, engine ids);
        /// none = no voxel hit (sky, or the far band's heightfield past the shells). leaf + wood + ground + other + none = rays.
        public struct MatSplit { public ulong rays, leaf, wood, ground, other, none, fringe; }

        /// The shader's RayStatsMatClass: 1 wood, 2 ground, 3 grass fringe (task 250, primary [5]), 0 = not counted in
        /// [5]/[6]/[7] (leaf, or other).
        public static int MatClass(uint mat)
        {
            if (mat == 137u || mat == 146u) return 3;
            if ((mat >= 204u && mat <= 207u) || mat == 147u || mat == 215u || mat == 221u) return 1;
            if ((mat >= 183u && mat <= 186u) || mat == 216u) return 0;
            return (mat >= 128u && mat <= 223u) ? 2 : 0;
        }

        public static MatSplit Mat(uint[] d, int bandMask)
        {
            var m = new MatSplit();
            ulong hit = 0;
            for (int band = 0; band < BANDS; band++)
            {
                if ((bandMask & (1 << band)) == 0) continue;
                int r = Rec(0, band);
                m.rays += d[r]; hit += d[r + 3]; m.leaf += d[r + LEAF]; m.wood += d[r + WOOD]; m.ground += d[r + GROUND];
                m.fringe += d[r + FRINGE];
            }
            ulong cls = m.leaf + m.wood + m.ground + m.fringe;
            m.other = hit > cls ? hit - cls : 0;
            m.none = m.rays > hit ? m.rays - hit : 0;
            return m;
        }

        static void MatRow(StringBuilder sb, uint[] d, int bandMask, string bandName, ulong pixels)
        {
            MatSplit m = Mat(d, bandMask);
            double P(ulong v) => pixels > 0 ? 100.0 * v / pixels : 0.0;
            sb.Append($"    {bandName,-9}{P(m.rays),8:F1}%{P(m.leaf),8:F1}%{P(m.wood),8:F1}%{P(m.ground),8:F1}%{P(m.other),8:F1}%{P(m.none),8:F1}%" +
                      $"{P(m.leaf),10:F1}%{P(m.wood + m.ground + m.other),9:F1}%{P(m.wood + m.other),12:F1}%{P(m.fringe),8:F1}%\n");
        }

        /// Task 257: the per-pixel temporal history counters (header [2..7], the shader's RS_HIST_* bits): sun = task 56's
        /// keyed reuse (a pixel off its tile's turn looks up last frame's value; hit = key match, else it traces); sky = sky
        /// fill's running mean (key = this face's own record, prior = a compatible neighbour's, inline = traced here, an orphan).
        public static string HistLine(uint[] d, double frames)
        {
            double P(uint n, uint of) => of > 0 ? 100.0 * n / of : 0.0;
            return $"    [hist] sun reuse: {d[2] / frames:N0} lookups/frame, key hit {P(d[3], d[2]):F1}%  |  sky fill: {d[4] / frames:N0} lookups/frame, " +
                   $"key {P(d[5], d[4]):F1}%, prior {P(d[6], d[4]):F1}%, traced inline {P(d[7], d[4]):F1}% ({d[7] / frames:N0}/frame)\n";
        }

        /// Task 256: the cache path (-suncache 1): lookups, the near zone's legs (run / steps / capped / from the history), contact-only.
        public static string SunCacheLine(uint[] d, double frames)
        {
            double P(uint n, uint of) => of > 0 ? 100.0 * n / of : 0.0;
            uint look = d[SC], near = d[SC + 1], legs = d[SC + 2], legSteps = d[SC + 3], capped = d[SC + 4], hist = d[SC + 5], only = d[SC + 6], steps = d[SC + 7];
            return $"    [suncache] lookups {look / frames:N0}/frame (near zone {P(near, look):F1}%), contact-only {P(only, look):F2}%; near legs run {legs / frames:N0}/frame " +
                   $"({P(legs, near):F1}% of near faces), steps/leg {(legs > 0 ? (double)legSteps / legs : 0):F1} (contact incl.), capped {P(capped, legs):F1}%, " +
                   $"from history {hist / frames:N0}/frame; all cache-path ray steps {steps / frames:N0}/frame ({(look > 0 ? (double)steps / look : 0):F1}/lookup)\n";
        }

        /// Task 262: any R3 word set (the line is printed only with -reusesub 1).
        public static bool R3Any(uint[] d) { for (int k = 0; k < R3_WORDS; k++) if (d[R3 + k] > 0) return true; return false; }

        /// Task 262 (R3): what the sun lookups that missed their 2x2 key and the sky orphans became. "served" = key hits + R3
        /// priors (no inline ray this frame: the queued ones are traced by CSReuseSubTrace, whose rays the table below does
        /// NOT count); inline = an edge (priors disagree) or nothing found.
        public static string R3Line(uint[] d, double frames)
        {
            double P(uint n, uint of) => of > 0 ? 100.0 * n / of : 0.0;
            uint look = d[2], key = d[3], ring = d[R3], p1 = d[R3 + 1], p2 = d[R3 + 2], edge = d[R3 + 3], none = d[R3 + 4];
            uint skyLook = d[4], skyQ = d[R3 + 5], skyInl = d[R3 + 6];
            return $"    [r3] sun: served {P(key + p1 + p2, look):F1}% (key {P(key, look):F1}% of which 4x4-only {P(ring, look):F1}%, prior 2x2 {P(p1, look):F1}%, " +
                   $"prior 4x4 {P(p2, look):F1}%), inline: edge {P(edge, look):F1}%, none {P(none, look):F1}%; queued {(p1 + p2) / frames:N0}/frame  |  " +
                   $"sky orphans: block value {skyQ / frames:N0}/frame (queued), still inline {skyInl / frames:N0}/frame; served {P(skyLook - d[7], skyLook):F1}% of lookups\n";
        }

        /// The table for one counter window. d.Length must be LEN; frames = d[0] (the GPU's own count).
        public static string Format(uint[] d, string title)
        {
            var sb = new StringBuilder();
            if (d == null || d.Length < LEN) { sb.Append($"  [raystats] {title}: no data\n"); return sb.ToString(); }
            double frames = System.Math.Max(1u, d[0]);
            ulong pixels = d[1];
            sb.Append($"  [raystats] {title}: {d[0]} frames (GPU-counted), {pixels / frames:N0} primary px/frame; per frame, " +
                      "band = camera distance of the ray's pixel / face (no hit or far band = 82 m+)\n");
            sb.Append(HistLine(d, frames));
            if (d[SC] > 0) sb.Append(SunCacheLine(d, frames));   // task 256
            if (R3Any(d)) sb.Append(R3Line(d, frames));         // task 262
            sb.Append("    kind    band      rays/frame  %px  steps/frame  avg/ray  p50 steps  p95 steps  tier-0  blocked   leaf  folstop\n");
            for (int kind = 0; kind < KINDS; kind++)
            {
                for (int band = 0; band < BANDS; band++) Row(sb, d, kind, 1 << band, BandNames[band], frames, pixels);
                Row(sb, d, kind, (1 << BANDS) - 1, "all", frames, pixels);
            }
            sb.Append("    primary hit material, % of the SCREEN (task 248; a band's row sums to its share of the screen):\n");
            sb.Append("    band       screen     leaf     wood   ground    other  no hit    porous     solid  solid-nogr  fringe\n");
            for (int band = 0; band < BANDS; band++) MatRow(sb, d, 1 << band, BandNames[band], pixels);
            MatRow(sb, d, (1 << BANDS) - 1, "all", pixels);
            sb.Append("    (wood = 147/204-207/215/221 (task 225 class 1); ground = other generator ids 128-223; other = water / fluids / placed /\n" +
                      "     engine ids; no hit = sky or the far band's heightfield; porous = leaf; solid = wood + ground + other;\n" +
                      "     solid-nogr = wood + other, the solid content standing ON the ground; fringe = task 250's grass fringe 137 / 146,\n" +
                      "     its own class, in none of the other columns: screen = leaf + wood + ground + other + no hit + fringe)\n");
            sb.Append("    (%px = rays per primary pixel; tier-0 = share of the steps taken in the tier-0 window (sun: TraceShadowRay; the rest is\n" +
                      "     task 133's shell continuation, task 80's shell-hit ray, the far band's ray); blocked = rays that ended on terrain\n" +
                      "     (primary: hit); leaf = rays stopped by a tier-0 LEAF voxel (primary: the hit is leaf); folstop = rays the foliage\n" +
                      "     early-out stopped (task 245, -foliageout); p50 / p95 = the histogram bin\n" +
                      "     holding it: exact below 64 steps, 16-step bins to 1087, 64-step bins to 5119)\n");
            return sb.ToString();
        }
    }
}
