// Assets/CoreEngine/Tests/SolidPropsTests.cs
//
// Task 253 (WORLD_FILL_BUDGET sec. 5 E4): solid voxel props (`-solidprops 0|1|2|3`, TerrainSpec.solidProps, DEFAULT 0).
//   World_PropsOff_ByteIdentical   seed 42, 3 x 3 surface chunks round forest_eye + the surface chunk and the one above at
//                                savanna_eye, default spec (props OFF): FNV-1a of every voxel == the hash pinned from the
//                                code BEFORE task 253 (Logs/TerrainGen/props253/hash_off.txt)
using System.IO;
using NUnit.Framework;
using TerrainGen;
using Unity.Mathematics;
using VoxelEngine;
using VoxelEngine.Memory;
using VoxelEngine.WorldGen;

public partial class SolidPropsTests
{
    // FNV-1a of the chunks below, props OFF, measured on the code BEFORE task 253 (0 = not pinned yet: the test
    // writes the hash and is Ignored).
    private const ulong PINNED_OFF_HASH = 0xE514954A82BAAD25UL;   // pinned 2026-11-21 from the SUITE=all "before" run

    private const ulong FNV_OFFSET = 14695981039346656037UL, FNV_PRIME = 1099511628211UL;

    private static TerrainGenChunkSource Source() => new TerrainGenChunkSource(42u);   // default spec: map v4, trees on

    /// forest_eye (3366.4, 4950.0 m): its surface chunk and the 8 round it; savanna_eye (2060.8, 4950.0 m): its surface
    /// chunk and the one above.
    private static int3[] Chunks(TerrainGenChunkSource src)
    {
        var list = new System.Collections.Generic.List<int3>();
        var spec = src.Spec; var view = src.Map.View; var o = src.O;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int x = 33664 + dx * 128, z = 49500 + dz * 128;
            var col = ShapeField.Sample(in spec, in view, in o, x, z, 1);
            list.Add(new int3(x >> 7, col.height >> 7, z >> 7));
        }
        {
            var col = ShapeField.Sample(in spec, in view, in o, 20608, 49500, 1);
            int3 c = new int3(20608 >> 7, col.height >> 7, 49500 >> 7);
            list.Add(c); list.Add(c + new int3(0, 1, 0));
        }
        return list.ToArray();
    }

    private sealed class Gen
    {
        public readonly byte[] v = new byte[128 * 128 * 128];
        public readonly bool[] dense = new bool[4096];
        public Gen(TerrainGenChunkSource src, int3 coord)
        {
            var pool = new BrickDataPool(EngineConfig.BRICKS_PER_CHUNK + 8);
            try
            {
                var chunk = new Chunk();
                src.Generate(coord, chunk, new ChunkHandleAllocator(4), pool, null);
                if (chunk.isUniform) { for (int i = 0; i < v.Length; i++) v[i] = chunk.uniformMaterial; return; }
                var raw = pool.RawData;
                for (int bi = 0; bi < 4096; bi++)
                {
                    uint d = chunk.bricks[bi].data;
                    int bx = bi & 15, by = (bi >> 4) & 15, bz = bi >> 8;
                    bool dn = (d & 0x80000000u) != 0; dense[bi] = dn;
                    int body = (int)(d & 0x3FFFFFFFu) * 512;
                    for (int z = 0; z < 8; z++) for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                        v[TerrainGenChunkSource.Index(bx * 8 + x, by * 8 + y, bz * 8 + z)] = dn ? raw[body + ((z << 6) | (y << 3) | x)] : (byte)d;
                }
            }
            finally { pool.Dispose(); }
        }
    }

    private static ulong Hash(ulong h, byte[] v)
    {
        for (int i = 0; i < v.Length; i++) h = (h ^ v[i]) * FNV_PRIME;
        return h;
    }

    [Test, Category("Slow")]
    public void World_PropsOff_ByteIdentical()
    {
        using var src = Source();
        ulong h = FNV_OFFSET;
        foreach (var c in Chunks(src)) h = Hash(h, new Gen(src, c).v);
        string dir = "Logs/TerrainGen/props253";
        Directory.CreateDirectory(dir);
        File.WriteAllText($"{dir}/hash_off.txt", $"seed 42, 3x3 surface chunks at forest_eye + savanna_eye surface and above, props OFF: 0x{h:X16}\n");
        UnityEngine.Debug.Log($"[props] off hash 0x{h:X16}");
        if (PINNED_OFF_HASH == 0UL) Assert.Ignore($"not pinned yet: 0x{h:X16}");
        Assert.AreEqual(PINNED_OFF_HASH, h, "-solidprops 0 is no longer byte-identical to the code before task 253");
    }
}
