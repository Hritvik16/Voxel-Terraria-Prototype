// ==========================================
// Assets/CoreEngine/Rendering/RaymarchFeature.SunCache.cs
//
// TASK 256 (AMENDMENT_8_18 step 1 = 247c): the GPU cached sun shadow's switches, resources and dispatch. The CPU state
// machine is VoxelEngine.Rendering.SunCache; the kernels are Raymarch.compute CSSunCacheBuild / CSSunCacheClear and the
// lookup SunCacheShadow (far-shading primaries) / SunCacheBounce (the sky fill's bounce leg).
//
//   -suncache 0|1            the cache path (default 0 = OFF here; play turns it ON, task 269; uniform branch, the old path is
//                            the OFF twin). Needs a far-shading primary and the build kernel; forces the inline sun path
//                            (-sunres 1) and no sun defer while it draws.
//   -suncachenear 0|1        the near zone (8.18 sec. 1.3a; default 1 under -suncache 1)
//   -suncachenearreuse 1|4   4 (default) = the near legs' records on the keyed -tshadow history (1 in 4) + the near-edit
//                            invalidation; 1 = every leg every frame. The history buffers exist only when reuse is 4.
//   -suncachebudget N        lines per frame (default 32,768)
// Memory: one 512 x 512 x 15 R32_UInt array (15.0 MiB) + 32 x 32 x 15 keys (60 KiB) + 64 KiB of jobs + 80 B of counters;
// created on the first frame that draws the cache, never with it off.
// ==========================================
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using SunCacheState = VoxelEngine.Rendering.SunCache;

public partial class RaymarchFeature
{
    public static bool SunCacheOn = ReadIntArg("-suncache", 0) != 0;
    public static bool SunCacheNear = ReadIntArg("-suncachenear", 1) != 0;
    public static int SunCacheNearReuse = ReadIntArg("-suncachenearreuse", 4) == 1 ? 1 : 4;
    public static int SunCacheBudget = Mathf.Clamp(ReadIntArg("-suncachebudget", SunCacheState.DEFAULT_LINE_BUDGET), 256, 1 << 20);
    /// The near legs' history: only with the cache on, its near zone on and reuse 1 in 4.
    public static bool SunCacheHistoryNeeded => SunCacheOn && SunCacheNear && SunCacheNearReuse == 4;
    public static bool SunCacheDrawnLastFrame { get; private set; }
    public static SunCacheState SunCacheCpu => _sc;
    /// Task 269: the live switch (settings menu). Edits made while the cache is off never reach it, so turning it back on rebuilds every map.
    public static void SetSunCacheLive(bool on)
    {
        if (on && !SunCacheOn && _sc != null) _sc.forceReset = true;
        SunCacheOn = on;
    }
    public static long SunCacheGpuBytes => _scTexRT != null ? (512L * 512 * SunCacheState.SLICES + 32L * 32 * SunCacheState.SLICES) * 4
                                                             + (long)SunCacheState.MAX_JOBS * 16 + 20 * 4 : 0;

    private static SunCacheState _sc;
    /// Capture only (task 256's -suncachediag readback): the cache textures, null until the cache first draws.
    public static RenderTexture SunCacheTexRT => _scTexRT;
    public static RenderTexture SunCacheKeysRT => _scKeysRT;
    private static RenderTexture _scTexRT, _scKeysRT, _scDummyTexRT, _scDummyKeysRT;
    private static RTHandle _scTexH, _scKeysH, _scDummyTexH, _scDummyKeysH;
    private static GraphicsBuffer _scJobs, _scStats;
    private static int _scFrame = -1;
    private static readonly Unity.Mathematics.float4[] _scS = new Unity.Mathematics.float4[SunCacheState.SLICES], _scU = new Unity.Mathematics.float4[SunCacheState.SLICES],
        _scV = new Unity.Mathematics.float4[SunCacheState.SLICES], _scA = new Unity.Mathematics.float4[SunCacheState.SLICES], _scSel = new Unity.Mathematics.float4[SunCacheState.MAPS];
    private static readonly Vector4[] _scSV4 = new Vector4[SunCacheState.SLICES], _scUV4 = new Vector4[SunCacheState.SLICES],
        _scVV4 = new Vector4[SunCacheState.SLICES], _scAV4 = new Vector4[SunCacheState.SLICES], _scSelV4 = new Vector4[SunCacheState.MAPS];
    private static readonly System.Func<float, Unity.Mathematics.float3> _scDirAt = SunCycle.DirectionAt;
    private static ComputeShader _scKernelCs;
    private static int _scKernelClear = -1, _scKernelBuild = -1;

    private static void ScCacheKernels(ComputeShader cs)
    {
        if (ReferenceEquals(_scKernelCs, cs)) return;
        _scKernelCs = cs;
        _scKernelClear = cs != null && cs.HasKernel("CSSunCacheClear") ? cs.FindKernel("CSSunCacheClear") : -1;
        _scKernelBuild = cs != null && cs.HasKernel("CSSunCacheBuild") ? cs.FindKernel("CSSunCacheBuild") : -1;
    }

    private static RenderTexture ScArray(int w, int h, int slices, string name)
    {
        var d = new RenderTextureDescriptor(w, h, GraphicsFormat.R32_UInt, 0)
        { dimension = TextureDimension.Tex2DArray, volumeDepth = slices, enableRandomWrite = true, msaaSamples = 1, useMipMap = false, autoGenerateMips = false };
        var rt = new RenderTexture(d) { name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        rt.Create();
        return rt;
    }

    private static void ScEnsureDummies()
    {
        if (_scDummyTexRT != null) return;
        _scDummyTexRT = ScArray(1, 1, 1, "SunCacheDummyTex"); _scDummyTexH = RTHandles.Alloc(_scDummyTexRT);
        _scDummyKeysRT = ScArray(1, 1, 1, "SunCacheDummyKeys"); _scDummyKeysH = RTHandles.Alloc(_scDummyKeysRT);
    }

    private static void ScEnsure()
    {
        if (_scTexRT != null) return;
        _scTexRT = ScArray(512, 512, SunCacheState.SLICES, "SunCacheTex"); _scTexH = RTHandles.Alloc(_scTexRT);
        _scKeysRT = ScArray(32, 32, SunCacheState.SLICES, "SunCacheKeys"); _scKeysH = RTHandles.Alloc(_scKeysRT);
        _scJobs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, SunCacheState.MAX_JOBS, 16);
        _scStats = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 20, sizeof(uint));
        _scStats.SetData(new uint[20]);
        _sc = new SunCacheState();
        Debug.Log($"[suncache] allocated: run maps 512x512x{SunCacheState.SLICES} R32 = {512 * 512 * SunCacheState.SLICES * 4 / 1048576.0:F1} MiB, " +
                  $"keys {32 * 32 * SunCacheState.SLICES * 4 / 1024.0:F0} KiB, jobs {SunCacheState.MAX_JOBS * 16 / 1024} KiB (total {SunCacheGpuBytes / 1048576.0:F2} MiB)");
    }

    /// Capture only: zero / read the build kernel's counters (per map k at k * 4: lines, steps, lines with a run or F blocked, buried).
    public static void SunCacheResetGpuStats() { _scStats?.SetData(new uint[20]); }
    public static uint[] SunCacheReadGpuStats()
    {
        var a = new uint[20];
        _scStats?.GetData(a);
        return a;
    }

    partial class RaymarchPass
    {
        /// Record time (after the kernel choice): import the cache textures for every far-shading primary / sky-trace dispatch
        /// (real while the cache draws, 1 x 1 dummies otherwise: those kernels name them), and run this frame's CPU half once.
        private static void SunCachePrepare(ComputePassData pd, IComputeRenderGraphBuilder builder, RenderGraph rg, Camera cam,
                                            ComputeShader cs, TerrainClipmap clip)
        {
            pd.scOn = false; pd.scJobCount = 0; pd.scClears = System.Array.Empty<int>();
            bool declares = pd.primaryFarShade || pd.kSkyTrace >= 0;
            ScCacheKernels(cs);
            bool want = SunCacheOn && pd.primaryFarShade && _scKernelBuild >= 0 && _scKernelClear >= 0 && clip != null;
            SunCacheState.Active = want ? _sc : null;
            if (!declares) { SunCacheDrawnLastFrame = false; return; }
            ScEnsureDummies();
            if (want) ScEnsure();
            SunCacheState.Active = want ? _sc : null;
            pd.scTex = rg.ImportTexture(want ? _scTexH : _scDummyTexH);
            pd.scKeys = rg.ImportTexture(want ? _scKeysH : _scDummyKeysH);
            builder.UseTexture(pd.scTex, AccessFlags.ReadWrite);
            builder.UseTexture(pd.scKeys, AccessFlags.ReadWrite);
            SunCacheDrawnLastFrame = want;
            if (!want) return;
            pd.scOn = true;
            if (Time.frameCount != _scFrame)
            {
                _scFrame = Time.frameCount;
                _sc.lineBudget = SunCacheBudget;
                var t = cam.transform;
                float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tanH = tanV * cam.aspect;
                Unity.Mathematics.int3 lo = clip.WindowOriginBricks * 8, hi = lo + clip.WindowDimsBricks * 8;
                Unity.Mathematics.int3 boxLo = new Unity.Mathematics.int3(lo.x, Mathf.Max(lo.y, ContentFloorVoxelY), lo.z);
                Unity.Mathematics.int3 boxHi = new Unity.Mathematics.int3(hi.x, Mathf.Min(hi.y, ContentCeilingVoxelY), hi.z);
                _sc.BeginFrame(Time.frameCount, SunCycle.Hours, _scDirAt, (Unity.Mathematics.float3)(t.position * 10f),
                               t.forward, t.right, t.up, tanH, tanV, boxLo, boxHi, lo);
                _sc.Build();
                if (_sc.Jobs.Count > 0) _scJobs.SetData(_sc.Jobs, 0, 0, _sc.Jobs.Count);
                pd.scJobCount = _sc.Jobs.Count;
                if (_sc.ClearSlices.Count > 0)
                {
                    pd.scClears = _sc.ClearSlices.ToArray();
                    _sc.ClearSlices.Clear();
                }
            }
            _sc.FillUniforms(_scS, _scU, _scV, _scA, _scSel);
            ScCopyV4(_scS, _scSV4); ScCopyV4(_scU, _scUV4); ScCopyV4(_scV, _scVV4); ScCopyV4(_scA, _scAV4); ScCopyV4(_scSel, _scSelV4);
            pd.scS = _scSV4; pd.scU = _scUV4; pd.scV = _scVV4; pd.scA = _scAV4; pd.scSel = _scSelV4;
            pd.scFresh = _sc.nearFresh ? 1 : 0;
        }

        private static void ScCopyV4(Unity.Mathematics.float4[] src, Vector4[] dst)
        {
            for (int i = 0; i < src.Length; i++) dst[i] = new Vector4(src[i].x, src[i].y, src[i].z, src[i].w);
        }

        /// Execute time, before the primary dispatch: the uniforms (every kernel), the key clears, the build.
        private static void SunCacheDispatch(ComputeCommandBuffer cmd, ComputePassData d)
        {
            cmd.SetComputeIntParam(d.compute, "_SunCache", d.scOn ? 1 : 0);
            if (!d.scOn) return;
            cmd.SetComputeIntParam(d.compute, "_SunCacheNear", SunCacheNear ? 1 : 0);
            cmd.SetComputeIntParam(d.compute, "_SunCacheNearFresh", d.scFresh);
            cmd.SetComputeVectorArrayParam(d.compute, "_SunCacheSlotS", d.scS);
            cmd.SetComputeVectorArrayParam(d.compute, "_SunCacheSlotU", d.scU);
            cmd.SetComputeVectorArrayParam(d.compute, "_SunCacheSlotV", d.scV);
            cmd.SetComputeVectorArrayParam(d.compute, "_SunCacheSlotA", d.scA);
            cmd.SetComputeVectorArrayParam(d.compute, "_SunCacheMapSel", d.scSel);
            ScCacheKernels(d.compute);
            int kC = _scKernelClear, kB = _scKernelBuild;
            cmd.BeginSample("VE.Raymarch.SunCacheBuild");
            foreach (int slice in d.scClears)
            {
                cmd.SetComputeIntParam(d.compute, "_SunCacheClearSlice", slice);
                cmd.SetComputeTextureParam(d.compute, kC, "_SunCacheKeysW", d.scKeys);
                cmd.DispatchCompute(d.compute, kC, 16, 1, 1);
            }
            if (d.scJobCount > 0)
            {
                cmd.SetComputeBufferParam(d.compute, kB, "ClipmapBuffer", d.clipmapBuffer);
                cmd.SetComputeBufferParam(d.compute, kB, "BrickDataBuffer", d.brickDataBuffer);
                cmd.SetComputeBufferParam(d.compute, kB, "AirMip1", d.airMip1);
                cmd.SetComputeBufferParam(d.compute, kB, "AirMip2", d.airMip2);
                cmd.SetComputeBufferParam(d.compute, kB, "AirMip3", d.airMip3);
                cmd.SetComputeBufferParam(d.compute, kB, "AirMip4", d.airMip4);
                if (d.airMipPacked != null) cmd.SetComputeBufferParam(d.compute, kB, "AirMipPacked", d.airMipPacked);
                cmd.SetComputeBufferParam(d.compute, kB, "ClipmapBufferTier1", d.clipmapTier1);
                cmd.SetComputeBufferParam(d.compute, kB, "BrickDataBufferTier1", d.brickDataTier1);
                cmd.SetComputeBufferParam(d.compute, kB, "ClipmapBufferTier2", d.clipmapTier2);
                cmd.SetComputeBufferParam(d.compute, kB, "BrickDataBufferTier2", d.brickDataTier2);
                if (d.heightMip != null) cmd.SetComputeBufferParam(d.compute, kB, "HeightMipRO", d.heightMip);
                if (d.debugBuffer != null) cmd.SetComputeBufferParam(d.compute, kB, "DebugOut", d.debugBuffer);
                cmd.SetComputeBufferParam(d.compute, kB, "ShellDir", d.shellDir);
                cmd.SetComputeBufferParam(d.compute, kB, "ShellPages", d.shellPages);
                cmd.SetComputeBufferParam(d.compute, kB, "ShellBricks", d.shellBricks);
                cmd.SetComputeBufferParam(d.compute, kB, "FoliageDens", d.foliage);
                cmd.SetComputeBufferParam(d.compute, kB, "FarResident", d.farResident);
                cmd.SetComputeBufferParam(d.compute, kB, "ShadowStats", d.shadowStats ?? _farDummy);
                cmd.SetComputeBufferParam(d.compute, kB, "_SunCacheJobs", _scJobs);
                cmd.SetComputeBufferParam(d.compute, kB, "_SunCacheStatsW", _scStats);
                cmd.SetComputeTextureParam(d.compute, kB, "_SunCacheTexW", d.scTex);
                cmd.SetComputeTextureParam(d.compute, kB, "_SunCacheKeysW", d.scKeys);
                cmd.DispatchCompute(d.compute, kB, d.scJobCount, 1, 1);
            }
            cmd.EndSample("VE.Raymarch.SunCacheBuild");
        }

        /// The read textures on a kernel that names them (far-shading primaries, CSSkyFillTrace).
        private static void SunCacheBindRead(ComputeCommandBuffer cmd, ComputePassData d, int kernel)
        {
            if (!d.scTex.IsValid()) return;
            cmd.SetComputeTextureParam(d.compute, kernel, "_SunCacheTex", d.scTex);
            cmd.SetComputeTextureParam(d.compute, kernel, "_SunCacheKeys", d.scKeys);
        }
    }

    private static void SunCacheRelease()
    {
        SunCacheState.Active = null;
        foreach (var h in new[] { _scTexH, _scKeysH, _scDummyTexH, _scDummyKeysH }) h?.Release();
        foreach (var rt in new[] { _scTexRT, _scKeysRT, _scDummyTexRT, _scDummyKeysRT }) if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
        _scTexH = _scKeysH = _scDummyTexH = _scDummyKeysH = null;
        _scTexRT = _scKeysRT = _scDummyTexRT = _scDummyKeysRT = null;
        _scJobs?.Release(); _scStats?.Release(); _scJobs = _scStats = null;
        _scKernelCs = null; _scKernelClear = _scKernelBuild = -1;
        _sc = null; _scFrame = -1;
    }
}
