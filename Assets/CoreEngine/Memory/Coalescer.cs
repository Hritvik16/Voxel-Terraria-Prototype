using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace VoxelEngine.Memory
{
    public static class Coalescer
    {
        [BurstCompile(CompileSynchronously = true)]
        private unsafe struct CoalesceScanJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public BrickHandle* bricks;
            [NativeDisableUnsafePtrRestriction] public byte* rawData;
            [NativeDisableUnsafePtrRestriction] public int* freedPoolIndices;
            [NativeDisableUnsafePtrRestriction] public int* outSummary; // [0]=freedCount, [1]=allUniform(0/1), [2]=firstMaterial

            public void Execute()
            {
                bool allBricksUniform = true;
                byte firstMaterial = 0;
                bool firstMaterialSet = false;
                int freedCount = 0;

                for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
                {
                    uint handleData = bricks[i].data;
                    bool isDense = (handleData & 0x80000000u) != 0u; // [31] dense flag

                    if (isDense)
                    {
                        int poolIndex = (int)(handleData & 0x3FFFFFFFu); // [29:0] index
                        byte* body = rawData + (long)poolIndex * EngineConfig.BRICK_BODY_BYTES;
                        byte firstByte = body[0];
                        ulong pattern = firstByte * 0x0101010101010101UL;
                        ulong* words = (ulong*)body;
                        bool isBrickUniform = true;

                        // Scan 512 bytes as 64 x 8-byte words (Burst vectorizes to SIMD).
                        const int WORD_COUNT = EngineConfig.BRICK_BODY_BYTES / sizeof(ulong);
                        for (int w = 0; w < WORD_COUNT; w++)
                        {
                            if (words[w] != pattern)
                            {
                                isBrickUniform = false;
                                break;
                            }
                        }

                        if (isBrickUniform)
                        {
                            freedPoolIndices[freedCount++] = poolIndex;
                            bricks[i].data = firstByte; // [31] = 0 (uniform), [7:0] = material
                            isDense = false;
                            handleData = firstByte;
                        }
                    }

                    if (!isDense)
                    {
                        byte mat = (byte)(handleData & 0xFFu); // [7:0] material
                        if (!firstMaterialSet)
                        {
                            firstMaterial = mat;
                            firstMaterialSet = true;
                        }
                        else if (mat != firstMaterial)
                        {
                            allBricksUniform = false;
                        }
                    }
                    else
                    {
                        allBricksUniform = false;
                    }
                }

                outSummary[0] = freedCount;
                outSummary[1] = allBricksUniform ? 1 : 0;
                outSummary[2] = firstMaterial;
            }
        }

        // Returns true if the chunk was fully coalesced into a uniform chunk
        public static bool TryCoalesce(Chunk chunk, BrickDataPool brickPool)
        {
            if (chunk.isUniform) return true;

            unsafe
            {
                int* freedPoolIndices = stackalloc int[EngineConfig.BRICKS_PER_CHUNK];
                int* summary = stackalloc int[3];
                byte* rawPtr = brickPool != null ? (byte*)brickPool.RawData.GetUnsafeReadOnlyPtr() : null;

                fixed (BrickHandle* bricksPtr = chunk.bricks)
                {
                    new CoalesceScanJob
                    {
                        bricks = bricksPtr,
                        rawData = rawPtr,
                        freedPoolIndices = freedPoolIndices,
                        outSummary = summary,
                    }.Run();
                }

                int freedCount = summary[0];
                for (int f = 0; f < freedCount; f++)
                    brickPool.Free(freedPoolIndices[f]);

                if (summary[1] != 0)
                {
                    // The whole chunk is uniform.
                    // We update the state here. The calling streaming/eviction system is responsible
                    // for returning chunk.bricks back to the ChunkHandleAllocator to avoid tight coupling.
                    chunk.isUniform = true;
                    chunk.uniformMaterial = (byte)summary[2];
                    return true;
                }
            }

            return false;
        }
    }
}