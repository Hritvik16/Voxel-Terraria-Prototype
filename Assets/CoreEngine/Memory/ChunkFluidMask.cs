// ==========================================
// Assets/CoreEngine/Memory/ChunkFluidMask.cs
//
// "WHICH TILES OF THIS CHUNK CONTAIN FLUID-CAPABLE MATERIAL", as one ulong.
//
// WHY THIS EXISTS. DESIGN_NOTE_7_2 §9: a sparse tile set does not know where
// DORMANT fluid is. The dense region never had to -- CSWakeScan sweeps every
// cell every tick, which is how §7.4's "on approach it wakes" is delivered
// today. Take the cells away and a settled pool whose tile was released becomes
// invisible to the GPU, and nothing ever asks for it back. That is the same
// failure shape as the §7.4 bug fixed on 2026-09-05, reintroduced by the
// structure meant to make the radius affordable.
//
// AirMip (8.7) and OccupancyMask (8.8) cannot answer it: both summarise AIR vs
// NOT-AIR, so stone and water read identically. Checked, not assumed.
//
// THE FIT IS EXACT, AND IT IS WHY T=32 WAS CHOSEN. A chunk is 128 voxels; at a
// 32-voxel tile that is 4x4x4 = 64 tiles = exactly one ulong, one bit each. At
// T=16 it would be 512 tiles and eight words.
//
// THE ERROR DIRECTION IS CHOSEN, NOT INCIDENTAL. A set bit means "there may be
// fluid here"; a clear bit means "there is definitely none". Over-reporting
// costs a tile that is acquired, found empty and freed next tick by §3.10's
// rule. Under-reporting means fluid that never wakes -- the exact defect class
// this whole design exists to avoid. So every uncertain path sets rather than
// clears, and clearing only ever happens after an exact re-scan.
//
// PURE AND ALLOCATION-FREE. Nothing here allocates, and every function takes
// its state as arguments, so all of it is provable against a synthetic chunk
// with no ChunkStore, no streaming and no GPU.

using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace VoxelEngine.Memory
{
    public static class ChunkFluidMask
    {
        // Task 270b5 (from agy/improvements): the rebuilds run as Burst jobs over raw
        // pointers. 256-byte MaterialRules.IsMobile table, built once: MaterialRules'
        // flags are fixed by its static constructor (no public setter).
        private static readonly byte[] s_isMobile = BuildMobileLut();

        private static byte[] BuildMobileLut()
        {
            var lut = new byte[256];
            for (int m = 0; m < 256; m++)
                lut[m] = MaterialRules.IsMobile((byte)m) ? (byte)1 : (byte)0;
            return lut;
        }

        [BurstCompile(CompileSynchronously = true)]
        private unsafe struct RebuildMaskJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public BrickHandle* bricks;
            [NativeDisableUnsafePtrRestriction] public byte* rawData;
            [NativeDisableUnsafePtrRestriction] public byte* isMobile;
            [NativeDisableUnsafePtrRestriction] public ulong* outMask;

            public void Execute()
            {
                ulong mask = 0UL;
                for (int bz = 0; bz < EngineConfig.CHUNK_EDGE_BRICKS; bz++)
                {
                    int tz = (bz >> 2) << 4;
                    int bzOff = bz << 8;
                    for (int by = 0; by < EngineConfig.CHUNK_EDGE_BRICKS; by++)
                    {
                        int tzy = tz + ((by >> 2) << 2);
                        int bzyOff = bzOff | (by << 4);
                        for (int bx = 0; bx < EngineConfig.CHUNK_EDGE_BRICKS; bx++)
                        {
                            ulong bitMask = 1UL << (tzy + (bx >> 2));
                            if ((mask & bitMask) != 0UL) continue;

                            uint h = bricks[bzyOff | bx].data;
                            if ((h & 0x80000000u) == 0u)
                            {
                                if (isMobile[h & 0xFFu] != 0) mask |= bitMask;
                                continue;
                            }

                            if (rawData == null)
                            {
                                mask |= bitMask; // cannot tell -> assume fluid (safe direction)
                                continue;
                            }

                            byte* body = rawData + (long)(h & 0x3FFFFFFFu) * EngineConfig.BRICK_BODY_BYTES;
                            for (int i = 0; i < EngineConfig.BRICK_BODY_BYTES; i++)
                            {
                                if (isMobile[body[i]] != 0)   // a bit, not a count
                                {
                                    mask |= bitMask;
                                    break;
                                }
                            }
                        }
                    }
                }
                *outMask = mask;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        private unsafe struct RebuildTileJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public BrickHandle* bricks;
            [NativeDisableUnsafePtrRestriction] public byte* rawData;
            [NativeDisableUnsafePtrRestriction] public byte* isMobile;
            public int3 brickOrigin;
            [NativeDisableUnsafePtrRestriction] public byte* outHasMobile;

            public void Execute()
            {
                for (int dz = 0; dz < BRICKS_PER_TILE_EDGE; dz++)
                {
                    int bzOff = (brickOrigin.z + dz) << 8;
                    for (int dy = 0; dy < BRICKS_PER_TILE_EDGE; dy++)
                    {
                        int bzyOff = bzOff | ((brickOrigin.y + dy) << 4);
                        for (int dx = 0; dx < BRICKS_PER_TILE_EDGE; dx++)
                        {
                            uint h = bricks[bzyOff | (brickOrigin.x + dx)].data;
                            if ((h & 0x80000000u) == 0u)
                            {
                                if (isMobile[h & 0xFFu] != 0) { *outHasMobile = 1; return; }
                                continue;
                            }

                            if (rawData == null) { *outHasMobile = 1; return; }

                            byte* body = rawData + (long)(h & 0x3FFFFFFFu) * EngineConfig.BRICK_BODY_BYTES;
                            for (int i = 0; i < EngineConfig.BRICK_BODY_BYTES; i++)
                            {
                                if (isMobile[body[i]] != 0) { *outHasMobile = 1; return; }
                            }
                        }
                    }
                }
                *outHasMobile = 0;
            }
        }
        /// Tile edge in voxels. MUST divide CHUNK_EDGE_VOXELS, and the quotient
        /// cubed must be <= 64 so the mask fits one ulong.
        public const int TILE_EDGE = 32;
        public const int TILES_PER_EDGE = EngineConfig.CHUNK_EDGE_VOXELS / TILE_EDGE;  // 4
        public const int TILES_PER_CHUNK = TILES_PER_EDGE * TILES_PER_EDGE * TILES_PER_EDGE; // 64
        public const int TILE_SHIFT = 5;    // log2(32)
        public const int BRICKS_PER_TILE_EDGE = TILE_EDGE / EngineConfig.BRICK_EDGE;  // 4

        /// Bit index for a tile within a chunk: x + y*4 + z*16.
        ///
        /// ONE CONVENTION, DEFINED HERE, NEVER REINVENTED -- the same discipline
        /// OccupancyMask's octant ordering documents. Every producer and
        /// consumer must agree or the mask silently describes other tiles.
        public static int TileBit(int3 tileInChunk)
            => tileInChunk.x + tileInChunk.y * TILES_PER_EDGE
                            + tileInChunk.z * (TILES_PER_EDGE * TILES_PER_EDGE);

        /// Which tile of its chunk a world voxel falls in.
        ///
        /// NOT CoordMath.LocalVoxelIndex3D -- that is the voxel's index inside
        /// its BRICK (& 7), not inside its chunk. Using it here silently mapped
        /// every voxel into tile (0,0,0) of an 8-voxel space, so the whole mask
        /// described the wrong tiles. Caught by
        /// AVoxelMapsToTheTileThatGeometricallyContainsIt before this was wired
        /// to anything, which is the entire argument for building it in
        /// isolation first.
        public static int3 TileInChunkOf(int3 worldVoxel)
        {
            int3 local = worldVoxel & (EngineConfig.CHUNK_EDGE_VOXELS - 1);
            return local >> TILE_SHIFT;
        }

        public static ulong BitFor(int3 worldVoxel) => 1UL << TileBit(TileInChunkOf(worldVoxel));

        public static bool IsSet(ulong mask, int3 tileInChunk)
            => (mask & (1UL << TileBit(tileInChunk))) != 0UL;

        public static bool HasFluidAt(ulong mask, int3 worldVoxel)
            => (mask & BitFor(worldVoxel)) != 0UL;

        public static ulong WithVoxel(ulong mask, int3 worldVoxel) => mask | BitFor(worldVoxel);

        // =====================================================================
        // Exact rebuild
        // =====================================================================

        /// Recomputes the whole mask from the chunk's actual contents.
        ///
        /// BRICK-LEVEL, NOT VOXEL-LEVEL, wherever it can be: a uniform brick is
        /// one material test for 512 voxels, and most of a chunk is uniform air
        /// or uniform stone. Only dense bricks are walked byte by byte, and only
        /// until the first mobile voxel -- the answer is a bit, not a count.
        public static ulong Rebuild(Chunk chunk, BrickDataPool pool)
        {
            if (chunk == null) return 0UL;

            if (chunk.isUniform)
                return MaterialRules.IsMobile(chunk.uniformMaterial) ? ulong.MaxValue : 0UL;

            if (chunk.bricks == null) return 0UL;

            ulong mask = 0UL;
            unsafe
            {
                byte* rawPtr = pool != null ? (byte*)pool.RawData.GetUnsafeReadOnlyPtr() : null;
                fixed (BrickHandle* bricksPtr = chunk.bricks)
                fixed (byte* lutPtr = s_isMobile)
                {
                    new RebuildMaskJob
                    {
                        bricks = bricksPtr,
                        rawData = rawPtr,
                        isMobile = lutPtr,
                        outMask = &mask,
                    }.Run();
                }
            }
            return mask;
        }

        /// Recomputes ONE tile's bit. Used when a write clears the last fluid in
        /// a tile: setting is exact and free, clearing is not, so a clear costs
        /// this scan rather than being guessed at.
        public static ulong RebuildTile(Chunk chunk, BrickDataPool pool, int3 tileInChunk, ulong mask)
        {
            ulong bitMask = 1UL << TileBit(tileInChunk);
            if (chunk == null) return mask & ~bitMask;

            if (chunk.isUniform)
                return MaterialRules.IsMobile(chunk.uniformMaterial) ? (mask | bitMask) : (mask & ~bitMask);

            if (chunk.bricks == null) return mask & ~bitMask;

            byte hasMobile = 0;
            unsafe
            {
                byte* rawPtr = pool != null ? (byte*)pool.RawData.GetUnsafeReadOnlyPtr() : null;
                fixed (BrickHandle* bricksPtr = chunk.bricks)
                fixed (byte* lutPtr = s_isMobile)
                {
                    new RebuildTileJob
                    {
                        bricks = bricksPtr,
                        rawData = rawPtr,
                        isMobile = lutPtr,
                        brickOrigin = tileInChunk * BRICKS_PER_TILE_EDGE,
                        outHasMobile = &hasMobile,
                    }.Run();
                }
            }

            return hasMobile != 0 ? (mask | bitMask) : (mask & ~bitMask);
        }

        // =====================================================================
        // Query
        // =====================================================================

        /// World-voxel bounds of one tile of a chunk, inclusive.
        public static void TileBounds(int3 chunkCoord, int3 tileInChunk, out int3 lo, out int3 hi)
        {
            lo = (chunkCoord * EngineConfig.CHUNK_EDGE_VOXELS) + (tileInChunk << TILE_SHIFT);
            hi = lo + new int3(TILE_EDGE - 1, TILE_EDGE - 1, TILE_EDGE - 1);
        }

        /// The tile's centre voxel -- what a radius test wants.
        public static int3 TileCentre(int3 chunkCoord, int3 tileInChunk)
        {
            TileBounds(chunkCoord, tileInChunk, out int3 lo, out _);
            return lo + new int3(TILE_EDGE >> 1, TILE_EDGE >> 1, TILE_EDGE >> 1);
        }

        /// Absolute tile coordinate, in the same space FluidTileMap indexes by.
        public static int3 AbsoluteTile(int3 chunkCoord, int3 tileInChunk)
            => chunkCoord * TILES_PER_EDGE + tileInChunk;

        public static int PopCount(ulong mask)
        {
            int n = 0;
            while (mask != 0UL) { mask &= mask - 1UL; n++; }
            return n;
        }
    }
}
