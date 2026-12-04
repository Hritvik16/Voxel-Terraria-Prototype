// ==========================================
// Assets/CoreEngine/Gameplay/AimRay.cs
//
// Task 270b2: what the crosshair points at (Playground's target voxel), on the
// one voxel DDA (VoxelRayWalker) instead of a 5 cm sampling march. The march
// had two faults: it stepped over any voxel whose edge or corner the ray cut
// for less than 5 cm, and it called the previous SAMPLE's cell "the cell in
// front", which after such a skip shares only an edge or a corner with the
// target -- so a block was placed diagonally off the aimed face.

using Unity.Mathematics;

public static class AimRay
{
    /// The first voxel within `reachM` along `dir` that is not Air, the cell the
    /// ray's origin is in excepted (an eye under water still aims). Fluid counts:
    /// dig, vent and brush aim at a liquid's surface.
    /// `adjacent` = the cell the ray left to enter it, always a face neighbour.
    public static bool FirstNonAir(IWorldQuery world, float3 originM, float3 dir, float reachM,
                                   out int3 voxel, out int3 adjacent, out byte material, out float distM)
    {
        dir = math.normalizesafe(dir, new float3(0f, 0f, 1f));
        var w = VoxelRayWalker.Create(originM, originM + dir * reachM);
        if (w.MoveNext())
        {
            int3 prev = w.Voxel;
            while (w.MoveNext())
            {
                byte m = world.GetVoxel(w.Voxel);
                if (m != Materials.Air)
                {
                    voxel = w.Voxel;
                    adjacent = prev;
                    material = m;
                    distM = w.TEnter;
                    return true;
                }
                prev = w.Voxel;
            }
        }
        voxel = adjacent = default;
        material = Materials.Air;
        distM = reachM;
        return false;
    }
}
