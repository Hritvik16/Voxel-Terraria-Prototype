// ==========================================
// Assets/Game/Phase4Bootstrapper.cs
//
// §13 Phase 4 scene wiring: "Phase4_Stream -- island, fly capped at 60 m/s,
// HUD showing pool occupancies + upload ms + memory."
//
// Sibling of Phase3Bootstrapper. Differences, all consequences of streaming:
//   1. NO eager world generation. Phase 3 generated all 484 chunks inside
//      Start(); StreamManager now admits chunks around the camera and the
//      world is unbounded in XZ, which is what resolves PHASE_3_COMPLETION.md
//      §7 issues 1, 2 and 7.
//   2. StreamManager.Update() is driven every frame from LateUpdate, after the
//      camera has moved, so admission sees this frame's position rather than
//      last frame's.
//   3. The initial window is filled synchronously via WaitForIdle so the
//      acceptance rig starts from a known-populated state instead of racing
//      the prefetcher.
using System.Diagnostics;
using System;
using System.IO;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.Mirror;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public class Phase4Bootstrapper : MonoBehaviour
{
    public static TerrainClipmap Clipmap { get; private set; }
    public static ChunkStore Store { get; private set; }
    public static BrickDataPool Pool { get; private set; }
    /// Null when the shells draw (task 93d, 8.15 row D1 / owner Q49): tiers 1-2
    /// are not allocated then. Every reader checks for null.
    public static LODCascadeManager Cascades { get; private set; }
    public static WorldMetaData Meta { get; private set; }
    public static StreamManager Streamer { get; private set; }
    /// Amendment 8.14 step 11a (task 77): the coarse shells' storage; step 11b
    /// (task 80) draws them (RaymarchFeature.DrawShells; cascade tiers 1-2 stop
    /// drawing while they do, and since task 93d are not allocated at all --
    /// `-keeptiers 1` allocates them anyway, for the diagnostic arms that turn
    /// DrawShells off and want tiers 1-2 behind it). Off unless `-shells 1` (tg2
    /// only): shells + cascades together are over the 3 GB cap, and switching
    /// the default waits for the owner (77's Q1). `-quality low|medium|high|ultra`
    /// (default high: rigs pin High, row 16), `-shellworkers N` (default 1),
    /// `-shelliters N` (march cap, default 384), `-shellsdebug S` writes the
    /// occupancy picture + report S seconds after start-up and at quit, and
    /// tints each pixel by the shell that drew it.
    public static ShellStreamer Shells { get; private set; }
    /// Task 93e (8.15 row D2): with `-shells 1` (default since owner Q55 (b);
    /// `-smallmirror 0` = off) the tier-0 GPU mirror box is the preset's
    /// ShellLayout.MirrorBox (16^3 on Low-High), not 32 x 8 x 32, plus the fluid
    /// terrain directory. False when off or when the preset keeps today's box (Ultra).
    public static bool SmallMirror { get; private set; }

    /// `-farop` (task 81's demo): the centre of the 20 m crater recorded as an
    /// edit op ~300 m from the spawn before anything streams, or null.
    public static int3? FarOpCentre { get; private set; }
    /// `-farop -faroplate` (task 82's demo): the op is NOT recorded at start-up;
    /// the demo records this one after the shells have filled (13b's redraw).
    /// `-faropr N` sets its radius in voxels (default 200 = 20 m).
    public static VoxelEngine.Streaming.EditOp? FarOpLate { get; private set; }

    /// Engine step 13a's demo: one sphere-carve op (r = 200 voxels = 20 m) on land
    /// ~300 m from `camPos`, through IEditOps, BEFORE the first chunk or shell
    /// chunk generates -- 13b (redraw when an op lands) does not exist yet, so an
    /// op recorded later shows only in chunks generated after it.
    private static void RecordFarOp(Vector3 camPos)
    {
        var src = Streamer.TerrainGenSource;
        var spec = src.Spec; var view = src.Map.View; var o = src.O;
        for (int i = 0; i < 16; i++)
        {
            float a = i * (Mathf.PI / 8f);
            float x = camPos.x * 10f + Mathf.Sin(a) * 3000f, z = camPos.z * 10f + Mathf.Cos(a) * 3000f;
            var col = TerrainGen.ShapeField.Sample(in spec, in view, in o, x, z, 1);
            if (col.height < spec.seaLevelY + 50 || col.water > col.height) continue;   // land, not under water
            var centre = new int3((int)x, col.height, (int)z);
            var op = new VoxelEngine.Streaming.EditOp(VoxelEngine.Streaming.EditOpKind.Sphere, centre,
                (ushort)math.clamp(ArgInt("-faropr", 200), 8, 4096), Materials.Air);
            FarOpCentre = centre;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-faroplate") >= 0)
            {
                FarOpLate = op;
                UnityEngine.Debug.Log($"[FarOp] site picked, op deferred to the demo (-faroplate): sphere carve r {op.size * 0.1f:F0} m at voxel {centre}");
                return;
            }
            uint seq = new EditOps(Streamer.Ops, null, null).Record(op);
            UnityEngine.Debug.Log($"[FarOp] op #{seq}: sphere carve r 20 m at voxel {centre} ({(centre.x - camPos.x * 10f) * 0.1f:F0}, {(centre.z - camPos.z * 10f) * 0.1f:F0}) m from the camera, heading {i * 22.5f:F1} deg");
            return;
        }
        UnityEngine.Debug.Log("[FarOp] no land 300 m from the spawn in 16 headings -- no op recorded");
    }
    public static CoalesceScheduler Coalescer { get; private set; }
    public static string DeltaDirectory { get; private set; }
    public static string MetaRoundtripStatus { get; private set; }
    public static double StartupMs { get; private set; }

    public const uint WORLD_SEED = 42;
    public const byte SIZE_CLASS = 1;   // §2.4 "Small": 2560m, 200x200 chunks

    /// V2 (design doc §15): `-world tg2` boots the TerrainGen island
    /// (sizeClass 2) instead: vertically streamed, far band always on, its own
    /// save folder. Without the flag nothing below changes.
    public static bool Tg2WorldRequested()
    {
        string v = null;
        string[] a = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < a.Length; i++) if (a[i] == "-world") v = a[i + 1];
        return v == "tg2";
    }
    public static bool IsTg2World { get; private set; }
    /// Task 93c: this run draws the LOD shells (tg2 only; PlaySettings.ResolveShells).
    public static bool ShellsOn { get; private set; }
    /// Task 93c: the shell worker count (`-shellworkers`; play's default PlaySettings.PlayShellWorkers).
    public static int ShellWorkers { get; private set; } = 1;

    /// Task 93c1 (gameplay step 4, P21): true when this session started at
    /// TerrainGen.PlayStart's pick; PlayStartM is that point (metres, eye 2 m
    /// above the map's ground). Playground's start pose and R return there.
    public static bool PlayStartActive { get; private set; }
    public static Vector3 PlayStartM { get; private set; }
    /// KEEP=1: the saved pose this session resumes at (null = start fresh).
    public static PlayerPose PlayResume { get; private set; }
    public static void ClearPlayResume() => PlayResume = null;

    /// MEASUREMENT SEAM (task 51), not a configuration: while set, streaming
    /// and the far band centre on this point instead of the camera, so a timed
    /// camera path that fits inside the window streams nothing. Off by default.
    internal static Vector3? DebugStreamCentre;

    /// CAPTURE SEAM (task 129, -lodref), not a configuration: while set, ONLY the
    /// 0.1 m window (StreamManager: CPU store + GPU mirror) centres here; the shells
    /// and the far band keep following the camera. Builds the 0.1 m reference patch
    /// round a distant point. Off by default.
    internal static Vector3? RefTier0Centre;
    private readonly Plane[] _valvePlanes = new Plane[6];   // task 208: the camera frustum for the CPU valve

    /// Spawn point for this world's size class, in METRES, derived from the same
    /// island geometry generation uses -- so it cannot drift out of sync with
    /// the world the way a hardcoded literal did.
    ///
    /// Height is a fixed altitude above MAX_TERRAIN_HEIGHT rather than a terrain
    /// probe: nothing is generated yet when this is called.
    public static Vector3 DeriveIslandSpawn(byte sizeClass)
    {
        WorldGenConstants.DeriveIslandGeometry(sizeClass, out float cx, out float cz, out _, out _);
        // Voxels are 0.1 m (§2.3). Sit slightly south of centre so the island
        // fills the view rather than surrounding the camera.
        return new Vector3(cx * 0.1f,
                           (WorldGenConstants.MAX_TERRAIN_HEIGHT + 20) * 0.1f,
                           cz * 0.1f - 12f);
    }

    /// The serialized spawn, or the derived one when it is left at zero.
    private Vector3 ResolveSpawn() =>
        _cameraSpawnPosition == Vector3.zero ? DeriveIslandSpawn(SIZE_CLASS) : _cameraSpawnPosition;

    [Header("Streaming")]
    [Tooltip("Chunks loaded around the camera. 0 = derive the maximum the window allows (recommended). " +
             "Any value above the maximum is clamped with a warning rather than silently accepted.")]
    [SerializeField] private int _loadRadiusChunks = 0;
    [Tooltip("Block on Start until the initial window is fully resident. Off = watch it stream in.")]
    [SerializeField] private bool _fillWindowOnStart = true;
    [Tooltip("Wipe the delta directory on boot. ON for repeatable acceptance runs; OFF to test persistence across launches.")]
    /// §10.1 specifies the auto-cleaner as an EDITOR tool ("[InitializeOnLoad]
    /// on exiting play mode"), toggled off for persistence testing -- not a
    /// shipped player default. It shipped as a player default of TRUE, which
    /// meant every standalone launch deleted the previous session's saves
    /// before the pools initialised. For a game that is data loss on startup.
    ///
    /// Default is now FALSE (saves persist, which is the shippable behaviour).
    /// Rig runs that need a pristine world pass -cleardeltas;
    /// run-acceptance-rig.sh does exactly that, so gate results are unchanged.
    /// -keepdeltas still force-disables cleaning even if this is set true.
    [SerializeField] private bool _clearDeltasOnStart = false;

    [Header("Camera spawn")]
    [SerializeField] private bool _overrideCameraOnStart = true;
    /// LEAVE AT ZERO TO DERIVE FROM THE ISLAND. Zero means "put me on the
    /// island", resolved at Start via DeriveIslandSpawn.
    ///
    /// This used to default to a hardcoded (140.8, 12, 140.8), which was correct
    /// for sizeClass 0 and became DEEP OCEAN when Content.cs added sizeClass 1
    /// and moved the island centre to ~1280 m (§D.2, additive). Any new scene
    /// that added this component silently spawned 1.1 km out to sea looking at
    /// featureless water -- which is exactly what the Playground scene did, and
    /// why its basin scan reported "no basin found near spawn".
    ///
    /// The existing "Phase 4 Streaming" scene serialises {1280, 12, 1280}
    /// explicitly, so the acceptance rig's flight path is UNCHANGED by this.
    [SerializeField] private Vector3 _cameraSpawnPosition = Vector3.zero;
    [SerializeField] private Vector3 _cameraSpawnEuler = new Vector3(10f, 0f, 0f);

    private BrickDataPool _pool;
    private VoxelEngine.Rendering.FarField _far;
    private float _shellsDebugAt = -1f;
    private ChunkHandleAllocator _allocator;
    private ChunkStore _store;

    void Start()
    {
        var total = Stopwatch.StartNew();
        var sw = Stopwatch.StartNew();

        // ---- Stage 1 (§5.2): plan, persist, read back, verify. Unchanged
        // from Phase 3 -- generation still consumes the FILE, not the plan.
        IsTg2World = Tg2WorldRequested();
        // Task 93c (owner Q49 / Q63 (a)): interactive play on tg2 starts with the LOD
        // shells ON (PlaySettings.shells, F6 "LOD shells"; `-shells 0|1` overrides for
        // the run) and PlaySettings.PlayShellWorkers workers. Rigs, capture runs and
        // -fluidprobe never read the file: shells only with `-shells 1`, as before.
        {
            bool playRun = IsTg2World && Playground.IsPlaySettingsRun() && FindAnyObjectByType<Playground>() != null;
            string psPath = Path.Combine(Application.persistentDataPath, PlaySettings.FileName);
            bool on = PlaySettings.ResolveShells(Environment.GetCommandLineArgs(), playRun,
                                                 () => PlaySettings.Load(psPath, out _), out int sw0);
            ShellsOn = IsTg2World && on;
            ShellWorkers = sw0;
            if (playRun)
                UnityEngine.Debug.Log($"[Phase4Bootstrapper] play run: LOD shells {(ShellsOn ? $"ON, {ShellWorkers} workers" : "OFF")} " +
                                      "(PlaySettings.shells / -shells; task 93c)");
            else if (IsTg2World)
                UnityEngine.Debug.Log($"[Phase4Bootstrapper] rig run: LOD shells {(ShellsOn ? $"ON, {ShellWorkers} workers" : "OFF")} (-shells / -shellworkers)");
            // Task 145b: the flag echo, so a rig's Player.log shows what it was launched with.
            string[] argv = Environment.GetCommandLineArgs();
            UnityEngine.Debug.Log("[Phase4Bootstrapper] args: " + string.Join(" ", argv, 1, Math.Max(0, argv.Length - 1)));
        }
        // The TerrainGen world has no legacy anchors (its landmarks are the
        // map's own); a SEPARATE folder keeps its deltas from ever being
        // replayed onto the other world's chunks (deltas are keyed by coord).
        // -worldseed N (task 93c1): another tg2 island, for looking at the play
        // start on more than one seed. Absent = WORLD_SEED (42), the world every
        // rig and report uses; another seed keeps its own folder (deltas, player).
        uint tgSeed = IsTg2World ? (uint)ArgInt("-worldseed", (int)WORLD_SEED) : WORLD_SEED;
        WorldMetaData planned = IsTg2World
            ? new WorldMetaData
              {
                  seed = tgSeed, sizeClass = TerrainGenChunkSource.SIZE_CLASS,
                  formatVersion = WorldMeta.FORMAT_VERSION,
                  contentVersionHash = WorldGenConstants.ContentVersionHash(),
              }
            : AnchorPlanner.Plan(WORLD_SEED, SIZE_CLASS);
        string worldDir = Path.Combine(Application.persistentDataPath,
            !IsTg2World ? "Phase4World" : tgSeed == WORLD_SEED ? "Phase4World_tg2" : $"Phase4World_tg2_s{tgSeed}");
        string metaPath = Path.Combine(worldDir, "world.meta");
        WorldMeta.WriteAtomic(metaPath, planned);

        if (!WorldMeta.TryRead(metaPath, out WorldMetaData readBack))
        {
            MetaRoundtripStatus = $"FAIL: world.meta at {metaPath} could not be read back (CRC/format).";
            UnityEngine.Debug.LogError("[Phase4Bootstrapper] " + MetaRoundtripStatus);
            return;
        }

        byte[] a = WorldMeta.Serialize(planned);
        byte[] b = WorldMeta.Serialize(readBack);
        bool identical = a.Length == b.Length;
        if (identical)
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) { identical = false; break; }

        if (!identical)
        {
            MetaRoundtripStatus = "FAIL: read-back world.meta serializes differently from the in-memory plan.";
            UnityEngine.Debug.LogError("[Phase4Bootstrapper] " + MetaRoundtripStatus);
            return;
        }

        MetaRoundtripStatus = $"PASS: world.meta written+read-back byte-identical ({a.Length} bytes, " +
                              $"{readBack.anchors.Length} anchors, {readBack.biomeSeeds.Length} biome seeds)";
        Meta = readBack;
        UnityEngine.Debug.Log($"[Phase4Bootstrapper] Stage 1: {sw.ElapsedMilliseconds}ms. {MetaRoundtripStatus}");

        // ---- Delta directory ----
        DeltaDirectory = Path.Combine(worldDir, "deltas");
        Directory.CreateDirectory(DeltaDirectory);
        // §10.1: "Toggle off for persistence testing (Phase 4)." The scene ships
        // this ON, which is right for repeatable rig runs (every run starts from
        // a pristine world) and fatal for the force-quit acceptance test, which
        // must survive a process restart WITH its deltas intact.
        // -keepdeltas is that toggle, as a launch flag so the same build serves
        // both without a scene edit.
        bool keepDeltas = false, forceClear = false;
        foreach (string arg in Environment.GetCommandLineArgs())
        {
            if (arg == "-keepdeltas") keepDeltas = true;
            if (arg == "-cleardeltas") forceClear = true;
        }
        if (keepDeltas)
            UnityEngine.Debug.Log("[Phase4Bootstrapper] -keepdeltas: §10.1 auto-clean DISABLED, " +
                                  "existing deltas retained.");

        if ((_clearDeltasOnStart || forceClear) && !keepDeltas)
        {
            // The edit-op log (8.14 D.4) belongs to the same save: clearing the
            // deltas without it would replay old far edits onto a fresh world.
            // So does the world state (8.15 C1: clock, stage, chunk last-seen),
            // and the edit summaries (8.15 E2, D.5 summary/).
            VoxelEngine.Streaming.StreamManager.ClearSaveFiles(DeltaDirectory);
        }

        // ---- Pools / store / mirrors ----
        _pool = new BrickDataPool(CpuBrickCap(IsTg2World), rangeAware: true);
        _allocator = new ChunkHandleAllocator(1024);
        _store = new ChunkStore(_pool, _allocator);
        if (IsTg2World)
            _store.HighWaterBricksOverride = EngineConfig.HighWaterBricksFor(_pool.Capacity);
        Store = _store; Pool = _pool;
        VoxelEngine.Rendering.TorchFloodPool.Store = _store;   // task 158

        // The STORE's ring and the GPU MIRROR's window are deliberately
        // different heights. WINDOW_CHUNKS_Y=16 exists for the raymarch oracle
        // tests, which build 16-chunk-tall synthetic worlds in their own
        // ChunkStore. The mirror only ever has to cover chunk layers generation
        // can produce, so it uses MIRROR_CHUNKS_Y=4 and saves 200 MB plus a 4x
        // reduction in the per-frame AirMip.Pack scan (see EngineConfig).
        //
        // Both are powers of two and both mask cy=0 to slot 0, so the two rings
        // agree for every chunk that actually exists. If generation ever grows
        // vertically, MIRROR_CHUNKS_Y must grow with MAX_GENERATED_CHUNK_Y --
        // StreamManager asserts that the streamed range fits its window.
        int3 storeWindowChunks = _store.WindowDims;
        int3 mirrorChunks = new int3(EngineConfig.WINDOW_CHUNKS_XZ,
                                     IsTg2World ? EngineConfig.TG2_MIRROR_CHUNKS_Y : EngineConfig.MIRROR_CHUNKS_Y,
                                     EngineConfig.WINDOW_CHUNKS_XZ);
        // Task 93e (8.15 row D2, §2 items 1-2): with the shells drawing beyond it,
        // the tier-0 GPU mirror box shrinks to the preset's ShellLayout.MirrorBox
        // (16^3 on Low/Medium/High, Ultra keeps 32 x 8 x 32). The CPU ring and the
        // load radius (TG2_LOAD_RADIUS_CHUNKS, 128 m) do NOT change. DEFAULT with
        // `-shells 1` since owner Q55 (b) (`-smallmirror 0` = today's box): the GPU
        // fluid CA reads its terrain from this box (FluidCA.compute SampleVoxel), so
        // chunks outside it that fluid touches go to the clipmap's fluid terrain
        // directory (TerrainClipmap.FluidDir.cs) and fluid stays live to 128 m on
        // every preset (8.15). `-fluiddir 0` = without it (diagnostic: fluid past
        // ~90 m freezes). Needs no cascade tiers (`-keeptiers 1` keeps today's box:
        // their slots follow tier 0's). Shells off: unchanged.
        SmallMirror = false;
        if (IsTg2World && ShellsOn && ArgInt("-smallmirror", 1) == 1
            && !LODCascadeManager.TiersWanted(IsTg2World, 1, ArgInt("-keeptiers", 0)))
        {
            int3 box = ShellLayout.From(ShellPresetFromArgs()).MirrorBox;
            if (!ShellLayout.IsPow2(box.x) || !ShellLayout.IsPow2(box.y) || !ShellLayout.IsPow2(box.z))
                throw new InvalidOperationException($"[Phase4Bootstrapper] GPU mirror box {box} is not a power of two (§6.2)");
            SmallMirror = !box.Equals(mirrorChunks);
            mirrorChunks = box;
        }
        // Task 93f (8.15 row D3, owner Q2 (a)): with the shells drawing, the GPU body
        // buffer is its own pool (EngineConfig.GpuBrickCapFor the box; `-gpubrickcap N`
        // overrides, `-gpupool 0` = the old CPU-pool-sized layout). Shells off: unchanged.
        int gpuBrickCap = 0;
        if (IsTg2World && ShellsOn && ArgInt("-gpupool", 1) == 1)
        {
            gpuBrickCap = ArgInt("-gpubrickcap", 0);
            if (gpuBrickCap <= 0) gpuBrickCap = EngineConfig.GpuBrickCapFor(mirrorChunks.x, mirrorChunks.y, mirrorChunks.z);
            gpuBrickCap = Math.Min(gpuBrickCap, _pool.Capacity);
        }
        TerrainClipmap.SealHiddenBricks = ArgInt("-gpuseal", 1) == 1;   // task 201a: sealed bricks take no GPU body (pool on only)
        TerrainClipmap.RetryOnlyWhatFits = ArgInt("-retryfit", 1) == 1;   // task 207: 0 = the old retry (whole refused set per freed slot)
        StreamManager.ValveViewOrder = ArgInt("-valveview", 1) == 1;   // task 208: 0 = the old valve order (pure LRU, in-view chunks too)
        // Task 216: 1 = the GPU body pool drops out-of-view chunks for in-view ones. Default ON since task 218b
        // (its launch pair: refusals 81 -> 70 at walk1/walk2); 0 = 207's path.
        TerrainClipmap.ViewEvict = ArgInt("-gpuviewevict", 1) == 1;
        Clipmap = new TerrainClipmap(mirrorChunks, _pool.Capacity, gpuBrickCap) { RecentreDirtiesStaleSlots = SmallMirror };
        if (gpuBrickCap > 0)
            UnityEngine.Debug.Log($"[Phase4Bootstrapper] GPU brick pool {gpuBrickCap:N0} bodies ({gpuBrickCap * 512L / (1 << 20)} MB; CPU pool {_pool.Capacity:N0}): task 93f; " +
                                  $"sealed bricks {(TerrainClipmap.SealHiddenBricks ? "take no body (task 201a)" : "OFF (-gpuseal 0)")}");
        if (SmallMirror && ArgInt("-fluiddir", 1) == 1) Clipmap.EnableFluidDir(storeWindowChunks);
        if (IsTg2World && ShellsOn)
            UnityEngine.Debug.Log($"[Phase4Bootstrapper] GPU mirror box {mirrorChunks} ({(SmallMirror ? "-smallmirror: task 93e" : "today's")}), " +
                                  $"load radius stays {EngineConfig.TG2_LOAD_RADIUS_CHUNKS} chunks, fluid terrain directory {(Clipmap.FluidDirEnabled ? "on" : "off")}");
        // Edit-driven cascade rebuilds off the main thread (LODCascadeManager's
        // ASYNC REBUILD block). -cascadeasync 0 is the A/B.
        LODCascadeManager.AsyncRebuildEnabled = LODCascadeManager.AsyncRequestedByArgs();
        // -centredband (2026-10-01): the V2 band centred on the eye, for A/B
        // against the terrain-aware placement (StreamManager.TerrainAwareBand).
        VoxelEngine.Streaming.StreamManager.TerrainAwareBand = Array.IndexOf(Environment.GetCommandLineArgs(), "-centredband") < 0;
        // -genworkers N (task 20, diagnostic): chunk-gen worker count for this
        // launch only; absent or 0 = EngineConfig's derivation, unchanged.
        {
            string[] args = Environment.GetCommandLineArgs();
            int gi = Array.LastIndexOf(args, "-genworkers");
            VoxelEngine.Streaming.StreamManager.GenWorkersOverride =
                gi >= 0 && gi + 1 < args.Length && int.TryParse(args[gi + 1], out int gw) && gw > 0 ? gw : 0;
            // -evictslice N (task 123): out-of-range chunks evicted per frame after
            // a chunk crossing; 0 (the default) = the whole slab in the crossing
            // frame. Task 123 tested 32 (EngineConfig.EVICT_SLICE_PER_FRAME).
            int ei = Array.LastIndexOf(args, "-evictslice");
            VoxelEngine.Streaming.StreamManager.EvictSlicePerFrame =
                ei >= 0 && ei + 1 < args.Length && int.TryParse(args[ei + 1], out int es) && es >= 0 ? es : 0;
            // -admitbudget <ms> (task 168d, cut E): per-frame time budget for the
            // streamer's admission drain; 0 / absent = the count cap only (as before).
            int ai = Array.LastIndexOf(args, "-admitbudget");
            VoxelEngine.Streaming.StreamManager.AdmitBudgetMs =
                ai >= 0 && ai + 1 < args.Length && double.TryParse(args[ai + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double ab) && ab > 0 ? ab : 0;
            if (VoxelEngine.Streaming.StreamManager.AdmitBudgetMs > 0)
                UnityEngine.Debug.Log($"[StreamManager] admission time budget {VoxelEngine.Streaming.StreamManager.AdmitBudgetMs:F1} ms/frame (-admitbudget, task 168d)");
            // -uploadring 0|1 (task 168e, cut E): mirror uploads through the staging ring + the per-frame cap
            // -uploadcap KB (default 1024; 0 = keep the 3 MiB cap). -uploadcheck: GPU readback vs a CPU shadow.
            int ui = Array.LastIndexOf(args, "-uploadring");
            UploadRing.Enabled = ui >= 0 && ui + 1 < args.Length && args[ui + 1] == "1";
            int uc = Array.LastIndexOf(args, "-uploadcap");
            if (uc >= 0 && uc + 1 < args.Length && int.TryParse(args[uc + 1], out int ucKb) && ucKb >= 0) UploadRing.CapBytes = ucKb * 1024;
            UploadShadow.Enabled = Array.IndexOf(args, "-uploadcheck") >= 0;
            if (UploadRing.Enabled || UploadShadow.Enabled)
                UnityEngine.Debug.Log($"[UploadRing] -uploadring {(UploadRing.Enabled ? 1 : 0)} cap {UploadRing.CapBytes / 1024} KiB  -uploadcheck {(UploadShadow.Enabled ? "on" : "off")} (task 168e)");
        }
        // Task 93d (8.15 row D1, owner Q49): with the shells on, tiers 1-2 never draw,
        // so they are not created (task 55's ledger: 193 MB). Shells off: as before.
        bool shellsRequested = IsTg2World && ShellsOn;
        Cascades = !LODCascadeManager.TiersWanted(IsTg2World, ShellsOn ? 1 : 0, ArgInt("-keeptiers", 0)) ? null
                 : new LODCascadeManager(mirrorChunks, tier => ArgInt($"-tier{tier}cap", 0) > 0 ? ArgInt($"-tier{tier}cap", 0)   // task 140: -tier1cap / -tier2cap N, measurement only
                                                          : IsTg2World ? EngineConfig.Tg2CascadeTierPoolCap(tier)
                                                                       : EngineConfig.CascadeTierPoolCap(tier));
        if (shellsRequested)
            UnityEngine.Debug.Log($"[Phase4Bootstrapper] cascade tiers 1-2 {(Cascades == null ? "NOT allocated (shells draw; -keeptiers 1 = allocate)" : "allocated (-keeptiers 1)")}");

        UnityEngine.Debug.Log($"[Phase4Bootstrapper] store ring {storeWindowChunks}, GPU mirror {mirrorChunks} " +
                              $"(camera altitude ceiling {EngineConfig.MIRROR_CEILING_METRES:F1}m -- see EngineConfig)");

        // The shader's content-ceiling early exit, driven from config rather
        // than the hardcoded 128 it used through Phase 3.
        RaymarchFeature.ContentCeilingVoxelY = (StreamManager.MAX_GENERATED_CHUNK_Y + 1) * EngineConfig.CHUNK_EDGE_VOXELS;

        // DERIVE the load radius rather than trusting a hand-picked number.
        //
        // This is here because the first Phase 4 run died on StreamManager's own
        // assert: the inspector default was 15, sized against the window's
        // half-width, but the EVICT radius is what has to fit and it always sits
        // HYSTERESIS_RING_CHUNKS (2) further out -- 17 against a maximum of 15.
        // The comment justifying 15 did the metres arithmetic and simply never
        // added the ring.
        //
        // COVERAGE CONSEQUENCE, worth knowing before reading Gate C's captures:
        // at load radius 13 terrain exists to 166.4m axis-aligned and ~235m
        // diagonally, while LODConfig's tier-2 outer bound is 290m. Rays past
        // the loaded region hit the window bound and terminate as sky. That is
        // the correct behaviour of a 32-chunk window with a 2-chunk ring, NOT a
        // regression in the bounds guard or the cascade. Widening it means
        // either WINDOW_CHUNKS_XZ 32->64 (clipmap 268MB -> 1.07GB, no) or
        // HYSTERESIS_RING_CHUNKS 2->1 (+12.8m). Measure before doing either.
        int maxRadius = StreamManager.MaxLoadRadiusChunks(_store.WindowDims);
        int loadRadius = _loadRadiusChunks <= 0 ? maxRadius : _loadRadiusChunks;
        if (IsTg2World) loadRadius = Math.Min(loadRadius, EngineConfig.TG2_LOAD_RADIUS_CHUNKS);
        if (loadRadius > maxRadius)
        {
            UnityEngine.Debug.LogWarning(
                $"[Phase4Bootstrapper] load radius {loadRadius} exceeds the maximum {maxRadius} for a " +
                $"{_store.WindowDims.x}x{_store.WindowDims.z} window (the eviction ring needs " +
                $"{EngineConfig.HYSTERESIS_RING_CHUNKS} chunks beyond it). Clamping to {maxRadius}.");
            loadRadius = maxRadius;
        }
        UnityEngine.Debug.Log($"[Phase4Bootstrapper] load radius {loadRadius} chunks " +
                              $"({loadRadius * 12.8f:F1}m), evict radius " +
                              $"{loadRadius + EngineConfig.HYSTERESIS_RING_CHUNKS}, max {maxRadius}.");

        Streamer = new StreamManager(_store, _pool, _allocator, Clipmap, Cascades,
                                     Meta, DeltaDirectory, loadRadius);
        // Free managed Trees2 ProtoBuild[] copies (~10.6 MiB); runtime uses unmanaged Trees2Shared.Lib.
        if (IsTg2World) VoxelEngine.WorldGen.Trees2Library.ReleaseManagedBuilt();
        // Task 108 (8.15 E2): `-savesummaries 0` = D.1 saves write no D.5 summary.
        Streamer.SavedSummaries.WriteEnabled = ArgInt("-savesummaries", 1) != 0;
        Coalescer = new CoalesceScheduler(_store, _pool, Clipmap, Cascades);

        // Task 93c1 (gameplay step 4, P21): an interactive Playground session
        // starts in the best easy area (TerrainGen.PlayStart; task 98: a mild
        // biome's first, -playstartmild 0 = any biome); rigs, capture
        // runs and -playstart 0 keep Tg2Spawn.
        // KEEP=1 (-keepdeltas) resumes where the last session ended instead
        // (PlayerPose, beside player.json).
        PlayStartActive = false; PlayResume = null;
        if (IsTg2World && Playground.IsPlayStartRun() && FindAnyObjectByType<Playground>() != null)
        {
            var tgs = Streamer.TerrainGenSource;
            if (TerrainGen.PlayStart.Find(tgs.Map, out var start, Playground.PlayStartPrefersMild()))
            {
                PlayStartActive = true;
                PlayStartM = new Vector3(start.column.x * 0.1f + 0.05f, (start.groundY + 1) * 0.1f + 2f, start.column.y * 0.1f + 0.05f);
                UnityEngine.Debug.Log($"[Phase4Bootstrapper] play start (easy area): {start} -> {PlayStartM.x:F1},{PlayStartM.y:F1},{PlayStartM.z:F1} m");
            }
            string posePath = Path.Combine(worldDir, PlayerPose.FileName);
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-keepdeltas") >= 0 && File.Exists(posePath))
            {
                PlayResume = PlayerPose.FromJson(File.ReadAllText(posePath), tgs.Spec.mapVersion, out string poseErr);
                UnityEngine.Debug.Log(PlayResume != null
                    ? $"[Phase4Bootstrapper] -keepdeltas: resuming at {PlayResume.x:F1},{PlayResume.y:F1},{PlayResume.z:F1} m ({posePath})"
                    : $"[Phase4Bootstrapper] -keepdeltas: pose not used ({poseErr}): {posePath}");
            }
        }

        if (IsTg2World && Camera.main != null)
        {
            // The island's own frame: stand on dry land near the centre.
            Camera.main.transform.position = PlayResume != null ? new Vector3(PlayResume.x, PlayResume.y + 1.6f, PlayResume.z)
                                           : PlayStartActive ? PlayStartM : Tg2Spawn(Streamer.TerrainGenSource);
            Camera.main.transform.rotation = Quaternion.Euler(_cameraSpawnEuler);
        }
        else if (_overrideCameraOnStart && Camera.main != null)
        {
            Camera.main.transform.position = ResolveSpawn();
            Camera.main.transform.rotation = Quaternion.Euler(_cameraSpawnEuler);
        }

        // ---- Fill the initial window ----
        sw.Restart();
        Vector3 camPos = Camera.main != null ? Camera.main.transform.position
                       : IsTg2World ? (PlayStartActive ? PlayStartM : Tg2Spawn(Streamer.TerrainGenSource)) : ResolveSpawn();
        if (IsTg2World && Array.IndexOf(Environment.GetCommandLineArgs(), "-farop") >= 0) RecordFarOp(camPos);
        Streamer.Update(camPos);
        if (_fillWindowOnStart)
        {
            // PrimeWindow, not WaitForIdle. WaitForIdle drives the normal
            // streaming pipeline, which measured 399 chunks in 16,239ms on the
            // previous run -- ~40ms/chunk wall against Phase 3's 3.8ms with
            // Parallel.For over the same generator, i.e. effective parallelism
            // near 1. PrimeWindow uses the mechanism Phase 3 already measured
            // fast, for the one case that needs bulk throughput.
            Streamer.PrimeWindow(camPos);
            // Mop up anything PrimeWindow skipped (records already mid-flight
            // from the Update() above). NOT on the TerrainGen world: its prime
            // fills only the near square on purpose (StreamManager
            // V_PRIME_RADIUS_CHUNKS) and play streams the rest.
            if (!IsTg2World) Streamer.WaitForIdle();
            // Tier-0 upload deliberately bypasses the per-frame byte cap here so
            // the rig does not begin measuring against a half-uploaded window.
            // This is the one place that cap is intentionally ignored.
            Clipmap.UploadDirty(_store, _pool);

            // CASCADES ARE NOT FLUSHED HERE. They stay budgeted even at startup:
            // 729 chunks x 2 tiers of DownsampleChunkToTier is ~4.4s in a single
            // call, which is most of what made the first run look hung. Distant
            // terrain instead resolves over the first few seconds of play while
            // tier 0 -- everything inside 128m -- is already complete.
        }
        UnityEngine.Debug.Log($"[Phase4Bootstrapper] Initial window fill: {sw.ElapsedMilliseconds}ms, " +
                              $"{_store.ResidentCount} chunks resident, pool {_store.PoolUtilisation:P1}");

        // Far band (DESIGN_LARGE_WORLD §4.2, Step 1 prototype). Opt-in with
        // -farband 1, so every existing rig and scene is unchanged by default.
        // The TerrainGen world ALWAYS has it: outside the voxel band (above,
        // below, beyond) the far band is the only thing that draws the island.
        // Task 198 (diagnostic, -dashprobe 1): keep the far texels' CPU copy (FarField.Shadow, 20 MB) for the dash oracle.
        if (ArgInt("-dashprobe", 0) == 1) VoxelEngine.Rendering.FarField.ShadowTexels = true;
        if (VoxelEngine.Rendering.FarField.RequestedByArgs() || IsTg2World)
            _far = new VoxelEngine.Rendering.FarField(Meta, camPos, IsTg2World ? Streamer.TerrainGenSource.Map : null,
                                                      Streamer.Ops,    // task 82: the far band draws the save's edit ops
                                                      Streamer.SavedSummaries,   // task 108 (8.15 E2): and the saved edit summaries
                                                      IsTg2World ? Streamer.TerrainGenSource : null);   // task 270b6: borrow its map planes (disposed after _far, OnDestroy)
        ApplyBandToRenderer();

        if (shellsRequested)
        {
            var layout = ShellLayout.From(ShellPresetFromArgs());
            Shells = new ShellStreamer(layout, Streamer.TerrainGenSource, ShellWorkers);
            Shells.Ops = Streamer.Ops;   // 8.14 row 9: shells apply the save's edit ops on generation
            // Task 93a (8.15 §5 "Live"): resident block edits redraw into the shells that
            // cover them. `-editsummaries 0` = tracked but not drawn (the pre-93a picture).
            Shells.AttachEdits(Store);
            Shells.SummariesEnabled = ArgInt("-editsummaries", 1) != 0;
            // Task 108 (8.15 E2): evicted edited chunks keep their look from D.5.
            // `-savedsummaries 0` = not read (the 93a picture: dropped on eviction).
            Shells.Saved = Streamer.SavedSummaries;
            Shells.SavedSummariesEnabled = ArgInt("-savedsummaries", 1) != 0;
            // Task 93b2: `-shellcolreuse 0` = a column pass per shell chunk and the
            // pre-93b2 dispatch (no column affinity); the same bytes either way.
            bool colReuse = ArgInt("-shellcolreuse", 1) != 0;
            Shells.ColumnAffinity = colReuse; Streamer.TerrainGenSource.ShellColumnReuse = colReuse;
            // Task 93b2 (owner Q54 (a)): the cave fill runs on shells >= 1. `-shellfillfrom 3`
            // = task 83's shells >= 3 (the pre-change bytes; diagnostic A/B).
            Streamer.TerrainGenSource.FirstFillShell = Mathf.Clamp(ArgInt("-shellfillfrom", TerrainGenChunkSource.FIRST_FILL_SHELL), 1, 8);
            // Task 93b2d: `-shellfillfast 0` = 52aad5e's fill scans (the same bytes; A/B arms).
            Streamer.TerrainGenSource.ShellFillFast = ArgInt("-shellfillfast", 1) != 0;
            ShellStreamer.Active = Shells;
            RaymarchFeature.ShellIterCap = ArgInt("-shelliters", RaymarchFeature.ShellIterCap);
            int dbg = ArgInt("-shellsdebug", -1);
            if (dbg >= 0) _shellsDebugAt = Time.realtimeSinceStartup + dbg;
            RaymarchFeature.ShellTint = dbg >= 0;
            long bytes = 0; for (int k = 1; k < layout.ShellCount; k++) bytes += Shells.Store(k).BytesAllocated;
            UnityEngine.Debug.Log($"[Shells] preset {layout.Preset} ({layout.SizingRows} rows): shells 1-{layout.ShellCount - 1} allocated, " +
                                  $"GPU {bytes / 1e6:F1} MB (8.14 §2 formula {layout.ShellsTotalMBEstimate:F0} MB); drawn (11b), cascade tiers 1-2 " +
                                  (Cascades == null ? "not allocated (93d)" : "allocated, off while drawn"));
        }

        StartupMs = total.Elapsed.TotalMilliseconds;
        UnityEngine.Debug.Log($"[Phase4Bootstrapper] Total startup: {StartupMs:F0}ms");
    }

    void LateUpdate()
    {
        MemWatch.Tick();   // task 218: -memwatch <MB> (diagnostic, default off)
        if (Streamer == null) return;
        Vector3 camPos = DebugStreamCentre ?? (Camera.main != null ? Camera.main.transform.position : transform.position);

        // TIMED, because the whole streaming system runs HERE, in LateUpdate.
        // FrameGapProbe splits the frame at its own LateUpdate, and Unity's
        // execution order between the two components is arbitrary -- so without
        // this number there is no way to tell "the stall is in render
        // submission" from "the stall is in Streamer.Update", and the probe was
        // reporting 98% of stutter wall clock in that interval either way.
        // TransferToSharedPool in particular is covered by NO existing phase
        // timer and copies up to MAX_CHUNK_LOADS_PER_FRAME x 4096 dense bodies
        // into the 366 MB shared pool every frame.
        // 8.15 C1: the world clock runs on GAME time (scaled), in play and in rigs alike;
        // world.state is only written when the run saves terrain (WorldState header).
        Streamer.AdvanceClock(Time.deltaTime);
        UploadRing.TickShared();   // task 168e: poll the staging slots' GPU guards (once per frame)
        // Task 208: the valve evicts out-of-view chunks first (the camera frustum, no alloc).
        if (Camera.main != null) { GeometryUtility.CalculateFrustumPlanes(Camera.main, _valvePlanes); Streamer.SetViewFrustum(_valvePlanes); }
        else Streamer.ClearViewFrustum();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Streamer.Update(RefTier0Centre ?? camPos);
        double streamMs = sw.Elapsed.TotalMilliseconds;
        Coalescer.Update();
        FrameGapProbe.LastStreamerMs = streamMs;
        ApplyBandToRenderer();
        FrameGapProbe.LastAdmitted = Streamer.LastAdmitted;
        {
            var ph = FrameGapProbe.LastStreamPhases;
            ph[0] = Streamer.LastSlideMs; ph[1] = Streamer.LastDispatchMs; ph[2] = Streamer.LastDrainCompletionsMs;
            ph[3] = Streamer.LastTransferMs; ph[4] = Streamer.LastValveMs; ph[5] = Streamer.LastSweepMs;
            ph[6] = Streamer.LastUploadMs - Streamer.LastCascadeMs; ph[7] = Streamer.LastCascadeMs;
        }
        FrameGapProbe.LastUploadBytes = Streamer.LastUploadBytes;
        FrameGapProbe.LastSetDataCalls = Streamer.LastUploadStats.brickRuns + Streamer.LastUploadStats.chunksUploaded;
        if (Shells != null && !DebugHoldShellsFar)
        {
            // The shells share the 3 MiB/frame cap (8.14 row 14): what the 0.1 m
            // mirror and the cascades left of it this frame.
            double shT0 = sw.Elapsed.TotalMilliseconds;   // task 115: -spikelog's shells_ms
            Shells.Update(camPos, UploadRing.FrameBudget(EngineConfig.MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME) - Streamer.LastUploadBytes);
            UploadRing.FlushShared();   // task 168e: the shells' staged writes, in one flush
            FrameGapProbe.LastShellsMs = sw.Elapsed.TotalMilliseconds - shT0;
            if (_shellsDebugAt >= 0f && Time.realtimeSinceStartup >= _shellsDebugAt) { WriteShellsDebug("t"); _shellsDebugAt = -1f; }
        }
        double farT0 = sw.Elapsed.TotalMilliseconds;
        if (_far != null)
        {
            if (!DebugHoldShellsFar) _far.Update(camPos);
            Streamer.LayerRange(out int lo, out int hi);
            // Task 197: the shells take every column tier 0 lacks -- refused, resident but not yet (re)uploaded, or
            // not resident (valve-evicted / streaming) where shell 1's published directory holds it.
            _shellHolds ??= c => Shells != null && Shells.PublishedHolds(Shells.FirstShell, c >> Shells.FirstShell);
            _far.UpdateResidency(_store, Clipmap.WindowOriginBricks / EngineConfig.CHUNK_EDGE_BRICKS, Clipmap.WindowDimsChunks, lo, hi,
                                 Shells != null || Clipmap.GpuPoolRefusedNow > 0 ? Clipmap : null, Shells != null ? _shellHolds : null);
        }
        FrameGapProbe.LastFarMs = sw.Elapsed.TotalMilliseconds - farT0;
        FrameGapProbe.LastCoalescerMs = sw.Elapsed.TotalMilliseconds - streamMs;
    }

    private static Func<int3, bool> _shellHolds;   // task 197: cached (no per-frame delegate allocation)

    /// Task 201a (capture only, `-gpusealcmp 1`): the shell streamer and the far band stop updating, so a
    /// pose's stills differ only by what the arms change (tier 0 still streams and uploads).
    internal static bool DebugHoldShellsFar;

    /// `-quality low|medium|high|ultra` (default High: rigs pin High, row 16).
    private static QualityPreset ShellPresetFromArgs()
    {
        string[] a = Environment.GetCommandLineArgs();
        int qi = Array.LastIndexOf(a, "-quality");
        return ShellLayout.Parse(qi >= 0 && qi + 1 < a.Length ? a[qi + 1] : null);
    }

    /// The CPU 0.1 m brick pool's cap. Task 93g (8.15 row D4): the tg2 world's is
    /// EngineConfig.TG2_BRICK_POOL_CAP; `-cpubrickcap N` overrides it for one run
    /// (diagnostic before/after arms in one build). The flat world (rigs) keeps
    /// BRICK_POOL_CAP and ignores the flag.
    public static int CpuBrickCap(bool tg2)
    {
        if (!tg2) return EngineConfig.BRICK_POOL_CAP;
        int n = ArgInt("-cpubrickcap", 0);
        return n > 0 ? n : EngineConfig.TG2_BRICK_POOL_CAP;
    }

    private static int ArgInt(string name, int fallback)
    {
        string[] a = Environment.GetCommandLineArgs();
        int i = Array.LastIndexOf(a, name);   // last match, as PlaygroundCapture's ArgInt
        return i >= 0 && i + 1 < a.Length && int.TryParse(a[i + 1], out int v) ? v : fallback;
    }

    /// Task 77: the shells' occupancy picture, report and validator results.
    private static void WriteShellsDebug(string when)
    {
        string dir = Path.Combine(Application.persistentDataPath, "Shells");
        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
        string png = Path.Combine(dir, $"shells_{stamp}_{when}.png");
        ShellDebugView.WritePng(Shells, png);
        var sb = new System.Text.StringBuilder(ShellDebugView.Report(Shells));
        for (int k = Shells.FirstShell; k <= Shells.LastShell; k++)
        {
            var st = Shells.Store(k);
            int stale = ShellValidator.CountStaleSlots(Shells, k, out string ex1);
            int pool = ShellValidator.CountPoolErrors(st, out string ex2);
            int gpu = st.DirectoryDirty ? -1 : ShellValidator.CountGpuDirectoryMismatches(st, out string ex3);
            sb.AppendLine($"  validator shell {k}: stale slots {stale}{(ex1 != null ? " (" + ex1 + ")" : "")}, pool errors {pool}{(ex2 != null ? " (" + ex2 + ")" : "")}, " +
                          $"GPU directory mismatches {(gpu < 0 ? "n/a (dirty)" : gpu.ToString())}");
        }
        File.WriteAllText(Path.ChangeExtension(png, ".txt"), sb.ToString());
        UnityEngine.Debug.Log($"[Shells] {when}: {png}\n{sb}");
    }

    /// V2: the voxel march owns exactly the loaded band. Flat worlds keep the
    /// boot-time [0, 128) this file has always set.
    private void ApplyBandToRenderer()
    {
        if (Streamer == null || !Streamer.VerticalStreaming) return;
        Streamer.LayerRange(out int lo, out int hi);
        RaymarchFeature.ContentFloorVoxelY = lo * EngineConfig.CHUNK_EDGE_VOXELS;
        RaymarchFeature.ContentCeilingVoxelY = (hi + 1) * EngineConfig.CHUNK_EDGE_VOXELS;
    }

    /// Spawn for the TerrainGen island, in metres: the first dry column at
    /// least 20 m above the sea on a spiral out from the island centre, eye
    /// 2 m above its ground.
    public static Vector3 Tg2Spawn(TerrainGenChunkSource src)
    {
        var spec = src.Spec; var view = src.Map.View; var o = src.O;
        float c = spec.worldSizeVoxels * 0.5f;
        for (int i = 0; i < 2000; i++)
        {
            float a = i * 2.39996f, r = 40f * i;       // golden-angle spiral, 4 m apart radially
            float2 p = new float2(c + r * math.cos(a), c + r * math.sin(a));
            var col = TerrainGen.ShapeField.Sample(in spec, in view, in o, p.x, p.y, 1);
            if (col.height < spec.seaLevelY + 200 || col.water > col.height) continue;
            return new Vector3(p.x * 0.1f, (col.height + 1) * 0.1f + 2f, p.y * 0.1f);
        }
        return new Vector3(c * 0.1f, (spec.seaLevelY + 800) * 0.1f, c * 0.1f);
    }

    void OnApplicationQuit()
    {
        // Clean shutdown flushes pending edits. The rig's force-quit test
        // deliberately bypasses this path (Process.Kill) -- that is the point.
        if (Shells != null && ArgInt("-shellsdebug", -1) >= 0) WriteShellsDebug("quit");
        if (Streamer != null)
        {
            int n = Streamer.FlushAllDirty();
            if (n > 0) UnityEngine.Debug.Log($"[Phase4Bootstrapper] Flushed {n} dirty chunks on quit.");
        }
    }

    void OnDestroy()
    {
        _far?.Dispose();
        _far = null;
        if (IsTg2World) { RaymarchFeature.ContentFloorVoxelY = 0; RaymarchFeature.ContentCeilingVoxelY = 128; }
        // Task 270b1 (from agy/improvements): Shells BEFORE Streamer. The ShellGen
        // workers read the Streamer's TerrainGen source (world map, tree library),
        // which Streamer.Dispose frees; Shells.Dispose joins them first.
        if (ShellStreamer.Active == Shells) ShellStreamer.Active = null;
        Shells?.Dispose(); Shells = null;
        Streamer?.Dispose();
        Clipmap?.Dispose();
        Cascades?.Dispose();
        _pool?.Dispose();
        Clipmap = null; Cascades = null; Store = null; Pool = null; Meta = null; SmallMirror = false;
        VoxelEngine.Rendering.TorchFloodPool.Store = null;   // task 158
        VoxelEngine.Rendering.TorchFloodPool.Shutdown();     // task 165: no flood / merge job outlives the world
        Streamer = null; Coalescer = null; MetaRoundtripStatus = null;
    }
}