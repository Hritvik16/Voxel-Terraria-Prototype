// ==========================================
// Assets/CoreEngine/Mirror/AirMip.PackRegion.cs
//
// Incremental counterpart to AirMip.Pack. NEW FILE -- adds to the existing
// AirMip partial class rather than editing AirMip.Packed.cs, so the packer that
// AirMipPackedTests already covers stays untouched.
//
// NAMESPACE NOTE: this is VoxelEngine.MEMORY, not VoxelEngine.Mirror, despite
// living in the Mirror/ folder. AirMip, AirMipData and AirMip.PackedMips are all
// declared in VoxelEngine.Memory (AirMip.cs:42, AirMip.Packed.cs:24,
// AirMip.FromStore.cs:27) — the folder name and the namespace disagree here, and
// getting it wrong silently creates a SECOND, unrelated AirMip class rather than
// extending this one.
//
// WHY THIS EXISTS
// TerrainClipmap.UploadDirty called AirMip.Pack() on every frame that uploaded
// anything, which under streaming is most frames. Pack is a FULL rebuild: it
// allocates a fresh uint[] and walks every cell of every level -- ~2.4M cells at
// the Phase 4 mirror size (256x32x256 at level 1, plus the smaller levels).
// A dominant share of the frame budget went to re-deriving bits that had not
// changed, plus a ~300 KB allocation per frame feeding the GC.
//
// RebuildRegion already updates AirMipData incrementally for one chunk's brick
// box. This does the same for the packed mirror, walking the same shrinking cell
// box across levels so the two stay in lockstep.
//
// POLARITY MUST MATCH Pack EXACTLY: "AirMip stores 0 = air, nonzero = occupied.
// Packed keeps the same polarity: bit set == occupied". Pack builds into a
// zeroed array and only ever ORs bits in, so it never needs to clear. An
// INCREMENTAL update does: a cell going occupied -> air must CLEAR its bit.
// That is the dangerous direction -- a stale SET bit means "solid" where there
// is air, which costs traversal steps but is safe, while a stale CLEAR bit lets
// the traversal leap through solid terrain, i.e. holes. Both directions are
// written explicitly below rather than relying on OR alone.
using Unity.Mathematics;

namespace VoxelEngine.Memory
{
    public static partial class AirMip
    {
        /// Allocate an all-air (zeroed) packed pyramid directly from L0 dims without
        /// allocating the unpacked AirMipData levels (~9.14-36.56 MiB) or scanning L0.
        public static PackedMips CreateEmptyPacked(int3 l0Dims, int requestedLevels = 4)
        {
            int3[] levelDims = BuildLevelDims(l0Dims, requestedLevels);
            int n = levelDims.Length;
            var offsets = new int[n];
            int totalWords = 0;
            for (int k = 0; k < n; k++)
            {
                offsets[k] = totalWords;
                int cells = levelDims[k].x * levelDims[k].y * levelDims[k].z;
                totalWords += (cells + 31) / 32;
            }
            return new PackedMips
            {
                Words = new uint[totalWords],
                WordOffsets = offsets,
                LevelDims = levelDims,
                NumLevels = n
            };
        }

        /// Re-packs only the cells covering `regionMinBrick`..`regionMaxBrick`
        /// (inclusive, in LEVEL-0 BRICK coordinates -- the same convention
        /// RebuildRegion takes). Call immediately after RebuildRegion for the
        /// same region so the packed mirror matches the pyramid it came from.
        ///
        /// `packed` is mutated in place; no allocation.
        public static void PackRegion(PackedMips packed, AirMipData mips,
                                      int3 regionMinBrick, int3 regionMaxBrick)
        {
            int dMin = int.MaxValue, dMax = -1;
            PackRegion(packed, mips, regionMinBrick, regionMaxBrick, null, null, ref dMin, ref dMax);
        }

        /// Overload that also expands [dirtyMinWord, dirtyMaxWord] (inclusive) for every
        /// word whose bit value actually changed, enabling partial GPU uploads.
        public static void PackRegion(PackedMips packed, AirMipData mips,
                                      int3 regionMinBrick, int3 regionMaxBrick,
                                      ref int dirtyMinWord, ref int dirtyMaxWord)
        {
            PackRegion(packed, mips, regionMinBrick, regionMaxBrick, null, null, ref dirtyMinWord, ref dirtyMaxWord);
        }

        /// Overload tracking both per-level [dirtyMinByLevel[k], dirtyMaxByLevel[k]] and
        /// overall [dirtyMinWord, dirtyMaxWord] (inclusive) for words whose value changed.
        public static void PackRegion(PackedMips packed, AirMipData mips,
                                      int3 regionMinBrick, int3 regionMaxBrick,
                                      int[] dirtyMinByLevel, int[] dirtyMaxByLevel,
                                      ref int dirtyMinWord, ref int dirtyMaxWord)
        {
            if (packed == null || packed.Words == null || mips == null) return;

            // Level 1 cells overlapping the region: divide brick bounds by 2 --
            // identical to RebuildRegion's opening step.
            int3 mn = regionMinBrick >> 1;
            int3 mx = regionMaxBrick >> 1;

            int levels = math.min(mips.NumLevels, packed.NumLevels);
            uint[] words = packed.Words;
            for (int k = 0; k < levels; k++)
            {
                int3 dims = mips.LevelDims[k];
                uint[] level = mips.Levels[k];
                int wordOffset = packed.WordOffsets[k];
                int lMin = dirtyMinByLevel != null ? dirtyMinByLevel[k] : int.MaxValue;
                int lMax = dirtyMaxByLevel != null ? dirtyMaxByLevel[k] : -1;

                for (int cz = mn.z; cz <= mx.z; cz++)
                for (int cy = mn.y; cy <= mx.y; cy++)
                for (int cx = mn.x; cx <= mx.x; cx++)
                {
                    // FlatIndex wraps toroidally, matching how the rest of the
                    // clipmap addresses the window, so out-of-range cell coords
                    // fold back rather than throwing.
                    int flat = FlatIndex(new int3(cx, cy, cz), dims);
                    int word = wordOffset + (flat >> 5);
                    uint bit = 1u << (flat & 31);

                    uint prev = words[word];
                    uint next = level[flat] != 0u ? (prev | bit) : (prev & ~bit); // air -- MUST clear
                    if (next != prev)
                    {
                        words[word] = next;
                        if (word < lMin) lMin = word;
                        if (word > lMax) lMax = word;
                    }
                }

                if (lMin <= lMax)
                {
                    if (dirtyMinByLevel != null) dirtyMinByLevel[k] = lMin;
                    if (dirtyMaxByLevel != null) dirtyMaxByLevel[k] = lMax;
                    if (lMin < dirtyMinWord) dirtyMinWord = lMin;
                    if (lMax > dirtyMaxWord) dirtyMaxWord = lMax;
                }

                // Each higher level halves the cell box, mirroring
                // RebuildRegion's own progression.
                mn >>= 1;
                mx >>= 1;
            }
        }

        /// Direct L0 -> PackedMips incremental region rebuild (no intermediate AirMipData).
        /// Reduces L0 into packed L1, then each higher level from the previous packed level,
        /// recording per-level and overall dirty word ranges for words that actually changed.
        public static void RebuildPackedRegion(uint[] l0Handles, int3 l0Dims, PackedMips packed,
                                               int3 regionMinBrick, int3 regionMaxBrick,
                                               int[] dirtyMinByLevel, int[] dirtyMaxByLevel,
                                               ref int dirtyMinWord, ref int dirtyMaxWord)
        {
            if (packed == null || packed.Words == null || packed.NumLevels == 0) return;

            int3 mn = regionMinBrick >> 1;
            int3 mx = regionMaxBrick >> 1;
            uint[] words = packed.Words;

            // --- Level 1 from L0 ---
            {
                int3 dims = packed.LevelDims[0];
                int wordOffset = packed.WordOffsets[0];
                int lMin = dirtyMinByLevel != null ? dirtyMinByLevel[0] : int.MaxValue;
                int lMax = dirtyMaxByLevel != null ? dirtyMaxByLevel[0] : -1;

                for (int cz = mn.z; cz <= mx.z; cz++)
                for (int cy = mn.y; cy <= mx.y; cy++)
                for (int cx = mn.x; cx <= mx.x; cx++)
                {
                    int3 cell = new int3(cx, cy, cz);
                    bool isAir = ReduceFromL0(l0Handles, l0Dims, cell);
                    int flat = FlatIndex(cell, dims);
                    int word = wordOffset + (flat >> 5);
                    uint bit = 1u << (flat & 31);

                    uint prev = words[word];
                    uint next = isAir ? (prev & ~bit) : (prev | bit);
                    if (next != prev)
                    {
                        words[word] = next;
                        if (word < lMin) lMin = word;
                        if (word > lMax) lMax = word;
                    }
                }

                if (lMin <= lMax)
                {
                    if (dirtyMinByLevel != null) dirtyMinByLevel[0] = lMin;
                    if (dirtyMaxByLevel != null) dirtyMaxByLevel[0] = lMax;
                    if (lMin < dirtyMinWord) dirtyMinWord = lMin;
                    if (lMax > dirtyMaxWord) dirtyMaxWord = lMax;
                }
            }

            // --- Level k from packed level (k - 1) ---
            for (int k = 1; k < packed.NumLevels; k++)
            {
                mn >>= 1;
                mx >>= 1;
                int3 childDims = packed.LevelDims[k - 1];
                int childOff = packed.WordOffsets[k - 1];
                int3 dims = packed.LevelDims[k];
                int wordOffset = packed.WordOffsets[k];
                int lMin = dirtyMinByLevel != null ? dirtyMinByLevel[k] : int.MaxValue;
                int lMax = dirtyMaxByLevel != null ? dirtyMaxByLevel[k] : -1;

                for (int cz = mn.z; cz <= mx.z; cz++)
                for (int cy = mn.y; cy <= mx.y; cy++)
                for (int cx = mn.x; cx <= mx.x; cx++)
                {
                    int3 cell = new int3(cx, cy, cz);
                    bool isAir = ReduceFromPackedChild(words, childOff, childDims, cell);
                    int flat = FlatIndex(cell, dims);
                    int word = wordOffset + (flat >> 5);
                    uint bit = 1u << (flat & 31);

                    uint prev = words[word];
                    uint next = isAir ? (prev & ~bit) : (prev | bit);
                    if (next != prev)
                    {
                        words[word] = next;
                        if (word < lMin) lMin = word;
                        if (word > lMax) lMax = word;
                    }
                }

                if (lMin <= lMax)
                {
                    if (dirtyMinByLevel != null) dirtyMinByLevel[k] = lMin;
                    if (dirtyMaxByLevel != null) dirtyMaxByLevel[k] = lMax;
                    if (lMin < dirtyMinWord) dirtyMinWord = lMin;
                    if (lMax > dirtyMaxWord) dirtyMaxWord = lMax;
                }
            }
        }

        private static bool ReduceFromPackedChild(uint[] words, int childWordOffset, int3 childDims, int3 cell)
        {
            int3 baseChild = cell * 2;
            for (int dz = 0; dz < 2; dz++)
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int flat = FlatIndex(baseChild + new int3(dx, dy, dz), childDims);
                if (((words[childWordOffset + (flat >> 5)] >> (flat & 31)) & 1u) != 0u)
                    return false;
            }
            return true;
        }
    }
}