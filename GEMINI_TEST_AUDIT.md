# Review (Claude side session, 2026-10-09) -- read this before the audit below

Static review only: nothing was compiled or run (task 37e owned Unity). Line refs are to this branch.

## The 37e mechanism: the audit MISSED it
- Most likely cause (not proven): `RestJob.Execute` (`tools/overnight/blocked/37e-LakeRestTests.LEAKED.cs.txt:63-65`)
  allocates three `Allocator.Temp` arrays of 82x82 columns (~76 B ColumnSample + ~88 B ColumnDetail + 1 B
  = ~1.1 MB) on EVERY parallel-for index. Temp memory inside a job is rewound when the worker's job
  invocation ends, not at `Dispose` (:118), so one worker running thousands of indices (every map cell
  within 2 of a lake + the geyser basin + caldera, :172-195) piles up ~1.1 MB each.
  ~20,000 cells x 1.1 MB = ~22 GB, the size of the crash. Fix shape: per-worker scratch allocated once
  (TempJob, indexed by thread), or schedule the cells in small batches.
- The audit's §4 story is invented: seeds run one at a time (`foreach`, :233), not "simultaneously";
  the test builds no chunks and no column stacks; the "60,000 x 4,000 x 4 voxels" sum describes
  nothing in the code. It never mentions the per-index Temp allocation.

## Top findings checked
- MEM-01 OVERSTATED. True that each call allocates a 268 MB `uint[]` (`AirMipTests.cs:23`,
  `AirMipPackedTests.cs:17`, `OccupancyMaskTests.cs:19`; 22 tests). But tests run one after another and
  drop the array: the PEAK is ~0.3 GB (268 + 38 MB mips, `AirMip.cs:119`), not 5.4 GB. "LOH never
  compacted" does not apply to Unity's Mono (Boehm GC, non-moving). Real but medium; shrinking dims is fine.
- MEM-02 TRUE, OVERSTATED as HIGH. `SharedMaps.cs:30` keeps every map (by design, saves ~27 s per build);
  ~12 specs x ~25 MB = ~0.3 GB steady. Arithmetic checks out (1024^2 cells, `TerrainSpec.cs:78`).
  Pinning is irrelevant on a non-moving GC. The proposed 2-entry LRU would rebuild maps and cost minutes.
- MEM-03 TRUE, wrong severity (LOW). Pools are never disposed (`LODDownsamplerTests.cs:317`,
  `LODSharedChainTests.cs:34`, `CascadeTierPoolTests.cs:11`), but it is 17 pools (not 15) x 33 KB = 0.5 MB.
  Its cited call lines in CascadeTierPoolTests are off (real: 50, 70, 85, 123).
- MEM-04 TRUE, LOW. `ChunkFluidMaskTests.cs` disposes after asserts (e.g. :120, :312); leaks ~2 MB
  only when a test already fails.
- MEM-05 PARTLY TRUE. `DeferredEvictionTests.cs:30` really allocates 400,000 x 512 B = 204.8 MB CPU
  (`BrickDataPool.cs:66`) -- correct. The "+204.8 MB GPU" is doubtful under `-nographics`
  (`run-editmode-tests.sh:41`). It missed the bigger managed cost in the same line: every
  `TerrainClipmap` builds `_clipmapLocal` = 512x64x512 uints = 67 MB plus its air mips
  (`TerrainClipmap.cs:241,262`) -- 3 constructions in tests.
- MEM-08 FALSE as a risk (256 B on the main thread). MEM-09 is allocation churn, not peak (peak ~2.6 MB),
  in a report-only test.

## Missed / spot checks
- SharedMaps: covered (above). TerrainGen tests: the per-seed sweeps (`EasyAreaTests`, `RouteTests`)
  correctly `using`-dispose one map at a time -- the audit is right there.
- Raymarch* oracle windows built 16 chunks tall: low risk. They are 64x256x64 bricks (4x16x4 chunks,
  `RaymarchOccupancyTests.cs:32`) of uniform chunks -- ~4 MB. The audit also misstates pool sizes
  (RaymarchOccupancyTests uses 4000, not 400).
- The genuinely worrying class is the one the audit missed: per-index allocations inside parallel jobs
  that scale with a world-sized cell list. Worth a grep for `Allocator.Temp` inside `Execute(int`.

## Verdict
Useful as a lint list (MEM-03/04 are real hygiene); wrong on what matters: the crash mechanism is
missed and invented, and severities are inflated by treating cumulative churn as peak memory.
No test code was changed. Fixes become queue tasks only if the owner says so.

---

# EditMode Test Memory Audit Report

**Branch:** `gemini/test-memory-audit`  
**Target Environment:** 8 GB Apple Silicon Mac (macOS Darwin), Unity EditMode / batchmode test runner  
**Reference Incident:** Hard OOM crash (22.5 GB footprint, 14.8 GB swap, forcing hard reboot) from task 37e (`LakeRestTests.cs` attempting whole-world lake cell sampling across 4 seeds)

---

## 1. Executive Summary & Root Cause Analysis

An exhaustive audit of all 75 EditMode test and helper files across `Assets/CoreEngine/Tests` and `Assets/TerrainGen/Tests` was conducted. The audit focused specifically on unmanaged memory structures (`NativeArray`, `Allocator.Persistent`, `Allocator.TempJob`, `Allocator.Temp`), large managed structures (`WorldMap`, `WorldRecord`, `uint[]` L0 pyramids), GPU mirrors (`TerrainClipmap`, `GraphicsBuffer`), and test lifecycle/caching patterns (`SharedMaps`, `BrickDataPool`, `ChunkStore`).

### Primary Risk Vectors Identified:
1. **Repeated Massive Allocations on the Large Object Heap (LOH) — CRITICAL:**  
   `AirMipTests.cs`, `AirMipPackedTests.cs`, and `OccupancyMaskTests.cs` allocate 268.4 MB `uint[]` arrays (`512 * 256 * 512`) per test method. Across 20 tests, these files allocate **5.37 GB of 268 MB LOH arrays** (and **6.21 GB** total including mip pyramids). Because Mono/Unity GC does not compact the LOH, this causes severe address space fragmentation, high GC sweep latency, and rapid swap expansion on 8 GB systems.
2. **Undisposed Persistent NativeArrays across Multiple Suites — HIGH:**  
   `LODDownsamplerTests.cs`, `LODSharedChainTests.cs`, and `CascadeTierPoolTests.cs` repeatedly allocate `BrickDataPool(64)` via test helpers (`MakeEmptyStore`, `MakeStore`) and **never dispose them on any code path**. These leak unmanaged `NativeArray<byte>` and `NativeArray<int>` (`Allocator.Persistent`) permanently into the native allocator.
3. **Exception-Unsafe NativeArray Disposal — HIGH:**  
   `ChunkFluidMaskTests.cs` allocates `BrickDataPool(64)` and `BrickDataPool(4096)` and calls `pool.Dispose()` at the end of the test method after `Assert` statements. Any assertion failure causes execution to abort before `pool.Dispose()`, permanently leaking up to 2.1 MB of persistent unmanaged memory per failed test.
4. **Unbounded Static Caching of Pinned World Maps — HIGH:**  
   `SharedMaps.cs` caches `WorldMap` instances in a static list with no eviction policy or upper bound. In a full run (`SUITE=all`), 12 SizeClass2 world maps (each ~25.7 MB with 3 pinned `GCHandle` allocations) remain pinned indefinitely (~308 MB). If parameterized tests over seeds are introduced, memory scales unboundedly.
5. **Oversized Buffer Allocation for Miniature Domains — MEDIUM:**  
   `DeferredEvictionTests.cs` allocates a 400,000-brick pool (`204.8 MB` CPU `NativeArray` + `204.8 MB` GPU `GraphicsBuffer` = `409.6 MB`) for a 25-chunk flat world (SizeClass 0) that requires less than 200 bricks.

---

## 2. Findings Ranked by Risk

| Risk Level | Finding ID | File & Line | Mechanism | Peak Memory Impact |
| :--- | :--- | :--- | :--- | :--- |
| **CRITICAL** | MEM-01 | `Assets/CoreEngine/Tests/AirMipTests.cs:23`<br>`Assets/CoreEngine/Tests/AirMipPackedTests.cs:17`<br>`Assets/CoreEngine/Tests/OccupancyMaskTests.cs:19` | 268.4 MB L0 `uint[]` allocated per test method; 20 tests allocate 5.37 GB on LOH | **268.4 MB per test (single array)**<br>**5.37 GB cumulative LOH** |
| **HIGH** | MEM-02 | `Assets/TerrainGen/Tests/SharedMaps.cs:17-31` | Static list retains every built `WorldMap` with pinned GCHandles; no eviction | **~307.9 MB pinned** (12 SizeClass2 maps in `SUITE=all`) |
| **HIGH** | MEM-03 | `Assets/CoreEngine/Tests/LODDownsamplerTests.cs:315`<br>`Assets/CoreEngine/Tests/LODSharedChainTests.cs:32`<br>`Assets/CoreEngine/Tests/CascadeTierPoolTests.cs:8` | `BrickDataPool(64)` created in helper methods is never disposed across 14 tests | **~462 KB permanent native leak** across tests |
| **HIGH** | MEM-04 | `Assets/CoreEngine/Tests/ChunkFluidMaskTests.cs:117-258, 290-375` | `pool.Dispose()` placed after assertions without `try...finally` or `using` | **Up to 2.1 MB per failed test** leaked natively |
| **MEDIUM** | MEM-05 | `Assets/CoreEngine/Tests/DeferredEvictionTests.cs:30` | 400,000-brick pool and GPU clipmap allocated for a 25-chunk flat world | **409.6 MB peak transient** (204.8 MB CPU + 204.8 MB GPU) |
| **MEDIUM** | MEM-06 | `Assets/TerrainGen/Tests/FarSlopeRockReport.cs:31` | `WorldMap.Build(spec)` called directly with no `using` or `Dispose()` | **25.7 MB managed + pinned GCHandles** leaked |
| **MEDIUM** | MEM-07 | `Assets/CoreEngine/Tests/TerrainGenChunkSourceTests.cs:105-111, 160-165` | Six `NativeArray`s allocated before `try` block; OOM in later alloc leaks earlier ones | **12.65 MB TempJob** leak if later allocation fails |
| **LOW** | MEM-08 | `Assets/CoreEngine/Tests/FarBandSeamOracleTests.cs:45` | `Allocator.Temp` allocated outside jobs across long multi-chunk synchronous loop | **256 bytes** (risks Unity temp allocator overflow) |
| **LOW** | MEM-09 | `Assets/CoreEngine/Tests/PaletteHistogramReport.cs:150-160` | Passing `pass = null` causes 9,261 `ColumnPass` (2.6 MB each) allocations in TempJob | **~24.1 GB TempJob allocation churn** |

---

## 3. Detailed Findings

---

### Finding MEM-01 [CRITICAL]: Repeated 268 MB Large Object Heap (LOH) Allocations
- **File & Lines:**
  - `Assets/CoreEngine/Tests/AirMipTests.cs:23` (used in lines 81, 98, 135, 158, 188, 236)
  - `Assets/CoreEngine/Tests/AirMipPackedTests.cs:17` (used in lines 20, 29, 39, 49, 61, 78)
  - `Assets/CoreEngine/Tests/OccupancyMaskTests.cs:19` (used in lines 35, 56, 97, 116, 148, 176, 214, 251)
- **Mechanism:**  
  Each file declares:
  ```csharp
  private static readonly int3 L0Dims = new int3(512, 256, 512);
  private static uint[] AllAirL0() => new uint[L0Dims.x * L0Dims.y * L0Dims.z];
  ```
  `AllAirL0()` allocates an array of `512 * 256 * 512 = 67,108,864` uints. Every single test method calls `AllAirL0()` to obtain a fresh array, then passes it to `AirMip.Build(l0, L0Dims, 4)`.  
  In `OccupancyMaskTests.cs`, `OccupancyMask.Build(l0, mips)` is additionally called, constructing an entire pyramid of byte arrays.
- **Arithmetic:**
  - `uint[67,108,864]` = `67,108,864 * 4 bytes = 268,435,456 bytes` (**268.44 MB**).
  - In `AirMip.Build`, the mips pyramid allocates:
    - Level 1 (`256 x 128 x 256`): `8,388,608 * 4 B = 33.55 MB`
    - Level 2 (`128 x 64 x 128`): `1,048,576 * 4 B = 4.19 MB`
    - Level 3 (`64 x 32 x 64`): `131,072 * 4 B = 0.52 MB`
    - Level 4 (`32 x 16 x 32`): `16,384 * 4 B = 0.07 MB`
    - Pyramid total: **38.33 MB**.
  - In `OccupancyMask.Build`, the occupancy pyramid allocates:
    - Level 1: `8,388,608 * 1 B = 8.39 MB`
    - Level 2: `1,048,576 * 1 B = 1.05 MB`
    - Level 3: `131,072 * 1 B = 0.13 MB`
    - Level 4: `16,384 * 1 B = 0.02 MB`
    - Pyramid total: **9.59 MB**.
  - Per test memory:
    - `AirMipTests`: `268.44 MB + 38.33 MB = 306.77 MB` per test (6 tests = **1.84 GB**).
    - `AirMipPackedTests`: `268.44 MB + 38.33 MB + 1.2 MB = 307.97 MB` per test (6 tests = **1.85 GB**).
    - `OccupancyMaskTests`: `268.44 MB + 38.33 MB + 9.59 MB = 316.36 MB` per test (8 tests = **2.53 GB**).
  - **Total Managed Heap Churn:** Across all 20 tests, **5.37 GB of 268 MB LOH arrays** and **6.22 GB total heap memory** are allocated.
  - In Mono / .NET, objects >= 85,000 bytes land directly on the Large Object Heap (LOH). The LOH is never compacted during standard GC sweeps. Allocating twenty 268 MB blocks causes massive virtual address space fragmentation, frequent Gen2 full-heap collections, and drives macOS into active memory compression and swap.
- **Concrete Fix:**
  1. Allocate a single shared L0 buffer once per test fixture using `[OneTimeSetUp]` / `[OneTimeTearDown]` or a static field:
     ```csharp
     private static uint[] s_SharedL0;
     [OneTimeSetUp] public void OneTimeSetUp() => s_SharedL0 = new uint[L0Dims.x * L0Dims.y * L0Dims.z];
     [OneTimeTearDown] public void OneTimeTearDown() => s_SharedL0 = null;
     ```
  2. For tests that modify single bricks (e.g. `l0[L0Index(brick)] = 2u;`), clean up the modified index in a `finally` block (`s_SharedL0[idx] = 0u;`), preserving the zero-initialized all-air state for subsequent tests.
  3. For fuzz or unit tests checking algorithmic bit operations (such as `Pack_WordBoundaryCells_RoundTripExactly`), scale the test dimensions down to toy dimensions (e.g. `int3 L0Dims = new int3(64, 32, 64);` = 131,072 uints = 524 KB), reserving the full 512x256x512 config solely for derivation tests.

---

### Finding MEM-02 [HIGH]: Unbounded Static Cache of Pinned SizeClass2 World Maps
- **File & Lines:** `Assets/TerrainGen/Tests/SharedMaps.cs:17-31`
- **Mechanism:**  
  `SharedMaps` maintains a private static list of map entries:
  ```csharp
  private static readonly List<Entry> _entries = new List<Entry>();
  ```
  `GetEntry(TerrainSpec spec)` caches every newly built `WorldMap`. There is no maximum capacity, no LRU eviction, and no `Clear()` method.  
  Crucially, `WorldMap` pins three large arrays upon construction via unmanaged handles:
  ```csharp
  _hH = GCHandle.Alloc(Height, GCHandleType.Pinned);
  _hR = GCHandle.Alloc(Rough, GCHandleType.Pinned);
  _hW = GCHandle.Alloc(Water, GCHandleType.Pinned);
  ```
  Because `SharedMaps` explicitly dictates "Never Dispose a shared map (the cache owns it for the whole domain)", every map requested during the test session remains permanently alive and pinned in memory.
- **Arithmetic:**
  In a full test run (`SUITE=all`), the following specs are queried across fixtures (`HydrologyTests`, `LandformClassTests`, `WorldRecordTests`, `DangerTests`, `FeatureTests`, `RouteTests`, `EasyAreaTests`, `RegionTests`, `StampTests`, `TerrainGenTests`, `V0DenseBrickTests`):
  - Seeds 42, 7, 2026, 31337 on v4 (biomeSet = 6) -> 4 maps
  - Seeds 42, 7, 2026, 31337 on v4 (biomeSet = 4) -> 4 maps
  - Seeds 42, 7, 2026, 31337 on v3 -> 4 maps
  - Total: 12 distinct `SizeClass2` `WorldMap` instances.
  Memory per `SizeClass2` map (`mapCells = 1024`):
  - `Height`: `1024 * 1024 * 4 B = 4,194,304 B` (4.19 MB, pinned)
  - `Rough`: `1024 * 1024 * 4 B = 4,194,304 B` (4.19 MB, pinned)
  - `Water`: `1024 * 1024 * 4 B = 4,194,304 B` (4.19 MB, pinned)
  - `Flow`: `1024 * 1024 * 4 B = 4,194,304 B` (4.19 MB)
  - `WaterClass`: `1024 * 1024 * 1 B = 1,048,576 B` (1.05 MB)
  - `Region`: `1024 * 1024 * 1 B = 1,048,576 B` (1.05 MB)
  - `Record.Data` (`RecordCell[1024 * 1024]`, 6 B per cell): `6,291,456 B` (6.29 MB)
  - Metadata (`EasyArea[]`, `Feature[]`, `Route[]`, etc.): ~0.5 MB
  - Total per map: **~25.66 MB**.
  - 12 cached maps = `12 * 25.66 MB =` **307.92 MB** of pinned managed heap memory held for the entire Unity Editor process lifetime.
  - **Amplification Risk:** If a future developer writes a multi-seed test (e.g. 50 seeds) and queries `SharedMaps.Get`, memory expands by `50 * 25.66 MB = 1.28 GB` with zero eviction.
- **Concrete Fix:**
  1. Implement bounded LRU caching in `SharedMaps`:
     ```csharp
     private const int MAX_ENTRIES = 2;
     public static Entry GetEntry(TerrainSpec spec)
     {
         for (int i = 0; i < _entries.Count; i++) {
             if (_entries[i].Spec.Equals(spec)) {
                 var found = _entries[i];
                 _entries.RemoveAt(i);
                 _entries.Insert(0, found);
                 return found;
             }
         }
         while (_entries.Count >= MAX_ENTRIES) {
             var oldest = _entries[_entries.Count - 1];
             _entries.RemoveAt(_entries.Count - 1);
             oldest.Map.Dispose(); // Releases pinned GCHandles
         }
         var map = WorldMap.Build(spec);
         var entry = new Entry { Spec = spec, Map = map, ... };
         _entries.Insert(0, entry);
         return entry;
     }
     ```
  2. Expose `public static void Clear()` and invoke it in fixture teardowns or between major suite boundaries.

---

### Finding MEM-03 [HIGH]: Persistent NativeArrays Leaked Indefinitely across 14 Tests
- **File & Lines:**
  - `Assets/CoreEngine/Tests/LODDownsamplerTests.cs:315-321` (called in lines 224, 232, 240, 253)
  - `Assets/CoreEngine/Tests/LODSharedChainTests.cs:32-38` (called in lines 72, 120, 148, 173, 178, 204, 231)
  - `Assets/CoreEngine/Tests/CascadeTierPoolTests.cs:8-14` (called in lines 46, 58, 77, 119)
- **Mechanism:**  
  Helper methods `MakeEmptyStore()` and `MakeStore()` instantiate:
  ```csharp
  private static (ChunkStore store, BrickDataPool pool, ChunkHandleAllocator handles) MakeEmptyStore()
  {
      var pool = new BrickDataPool(64);
      var handles = new ChunkHandleAllocator();
      var store = new ChunkStore(pool, handles);
      return (store, pool, handles);
  }
  ```
  `BrickDataPool` allocates persistent native memory:
  ```csharp
  _brickData = new NativeArray<byte>(capacity * 512, Allocator.Persistent);
  _freeStack = new NativeArray<int>(capacity, Allocator.Persistent);
  ```
  In all 14 tests across these three files, the returned tuple's `pool` is **never disposed**. While `CascadeTierPool.Dispose()` is called in `CascadeTierPoolTests`, `pool.Dispose()` is omitted. In `LODDownsamplerTests` and `LODSharedChainTests`, neither `store` nor `pool` is disposed.
- **Arithmetic:**
  - 15 undisposed `BrickDataPool(64)` instances (one test creates two stores).
  - Per pool: `(64 * 512 B) + (64 * 4 B) = 33,024 B` (32.25 KB unmanaged persistent memory).
  - Total leak: `15 * 33,024 B = 495,360 B` (~484 KB) permanently leaked into Unity's C++ NativeAllocator.
  - While <1 MB in raw size, leaking `Allocator.Persistent` NativeArrays triggers Unity native leak-sentinel warnings, poisons native memory tracking across iterative test runs, and sets a dangerous precedent of ignoring `IDisposable` on engine primitives.
- **Concrete Fix:**
  In each calling test method, ensure `pool` is wrapped in `using var pool = ...`:
  ```csharp
  var (store, pool, handles) = MakeEmptyStore();
  using (pool)
  {
      // test assertions
  }
  ```
  or:
  ```csharp
  var (store, pool, handles) = MakeEmptyStore();
  try {
      // test logic
  }
  finally {
      pool.Dispose();
  }
  ```

---

### Finding MEM-04 [HIGH]: NativeArray Leaks on Any Assertion Failure / Exception
- **File & Lines:** `Assets/CoreEngine/Tests/ChunkFluidMaskTests.cs:117-258, 290-375`
- **Mechanism:**  
  `ChunkFluidMaskTests` creates `BrickDataPool` instances either via `MakeChunk(..., out BrickDataPool pool)` (capacity 64) or `Store(out BrickDataPool pool, ...)` (capacity 4096, rangeAware: true).  
  In 12 tests, `pool.Dispose()` is placed as the final line of the test method:
  ```csharp
  [Test]
  public void SetVoxel_SetsTheBitForAMobileWrite()
  {
      var store = Store(out var pool, out var alloc);
      ...
      Assert.IsTrue(ChunkFluidMask.HasFluidAt(chunk.fluidTileMask, v));
      pool.Dispose(); // Never reached if Assert throws!
  }
  ```
  If any assertion fails, NUnit throws an `AssertionException`. Execution immediately leaves the method stack frame, completely skipping `pool.Dispose()`.
- **Arithmetic:**
  - Capacity 4096: `_brickData = 4096 * 512 B = 2,097,152 B` (2.00 MB) + `_freeStack = 16,384 B` + bitmasks = **~2.12 MB** unmanaged memory per instance.
  - Capacity 64: `~33 KB` per instance.
  - If tests in `Store()` fail, 2.12 MB leaks per failed test. Over 4 tests: **8.48 MB** of unmanaged memory permanently orphaned in the native heap.
- **Concrete Fix:**
  Adopt `using var` at the top of each test:
  ```csharp
  var store = Store(out var pool, out var alloc);
  using (pool)
  {
      // test logic and assertions
  }
  ```

---

### Finding MEM-05 [MEDIUM]: Extreme Peak Transient Memory for Miniature Test Worlds
- **File & Lines:**
  - `Assets/CoreEngine/Tests/DeferredEvictionTests.cs:30`
  - `Assets/CoreEngine/Tests/VerticalStreamingTests.cs:52, 163`
- **Mechanism:**  
  `DeferredEvictionTests` exercises eviction deferral on a miniature flat world (`sizeClass: 0`, 5x5 chunks = 25 chunks total, dirtying only 10 chunks). However, line 30 instantiates:
  ```csharp
  var pool = new BrickDataPool(400000, rangeAware: true);
  var clip = new TerrainClipmap(mirror, pool.Capacity);
  ```
  `pool` allocates a 400,000-brick CPU unmanaged buffer, and `clip` allocates a GPU `GraphicsBuffer` dimensioned to `pool.Capacity`.  
  `VerticalStreamingTests.cs` (lines 52 and 163) similarly instantiates 400,000-brick pools and clipmaps.
- **Arithmetic:**
  - CPU: `400,000 * 512 B = 204,800,000 B` (**204.8 MB**) in `NativeArray<byte>` (`Allocator.Persistent`).
  - GPU: `GraphicsBuffer(Structured, 400,000 * 128, 4)` = `204,800,000 B` (**204.8 MB**).
  - Total peak memory per test: **409.6 MB** (combined CPU and GPU).
  - In `DeferredEvictionTests`, a 25-chunk world contains at most `25 * 4096 = 102,400` bricks, of which >99% are uniform air or stone. Only ~100 dense bricks are ever touched. Allocating a 410 MB pool is an unnecessary 4,000x over-allocation.
- **Concrete Fix:**
  In `DeferredEvictionTests.cs`, reduce capacity from 400,000 to 20,000:
  ```csharp
  var pool = new BrickDataPool(20000, rangeAware: true); // 10.2 MB instead of 204.8 MB
  ```
  This immediately sheds **390 MB** of peak transient allocation from the test without altering any test assertions.

---

### Finding MEM-06 [MEDIUM]: Direct Full-Size WorldMap Build Without Disposal
- **File & Lines:** `Assets/TerrainGen/Tests/FarSlopeRockReport.cs:31`
- **Mechanism:**  
  ```csharp
  var spec = TerrainSpec.SizeClass2(42);
  var o = Offsets.For(42);
  var map = WorldMap.Build(spec);
  ```
  `map` is constructed directly via `WorldMap.Build(spec)` without a `using` statement and without a `finally { map.Dispose(); }` block. When `FARSLOPE=1` is passed, `map` allocates the full suite of SizeClass2 arrays and pinned `GCHandle` handles, then falls out of scope undisposed.
- **Arithmetic:**
  - `mapCells = 1024`: 6 full-size 2D arrays + `WorldRecord` = **25.66 MB** managed heap + 3 pinned `GCHandle`s.
- **Concrete Fix:**
  Change line 31 to reuse `SharedMaps` (or wrap in `using var`):
  ```csharp
  var map = SharedMaps.Get(spec);
  ```

---

### Finding MEM-07 [MEDIUM]: Multiple NativeArrays Allocated Outside try Block
- **File & Lines:** `Assets/CoreEngine/Tests/TerrainGenChunkSourceTests.cs:105-111, 160-165`
- **Mechanism:**  
  ```csharp
  var hA = new NativeArray<float>(_src.Map.Height, Allocator.TempJob);
  var rA = new NativeArray<float>(_src.Map.Rough, Allocator.TempJob);
  var wA = new NativeArray<float>(_src.Map.Water, Allocator.TempJob);
  var te = new NativeArray<byte>(256, Allocator.TempJob);
  var top = new NativeArray<int>(43 * 43, Allocator.TempJob);
  var refM = new NativeArray<byte>(43 * 43 * 43, Allocator.TempJob);
  try { ... }
  finally {
      hA.Dispose(); rA.Dispose(); wA.Dispose(); te.Dispose(); top.Dispose(); refM.Dispose();
  }
  ```
  All 6 NativeArrays are allocated before the `try` block. If `refM` or `top` throws an out-of-memory exception, control jumps out of the method without ever reaching `finally`, orphaning `hA`, `rA`, and `wA`.
- **Arithmetic:**
  - `hA` (4.19 MB) + `rA` (4.19 MB) + `wA` (4.19 MB) = **12.58 MB** in `Allocator.TempJob`.
- **Concrete Fix:**
  Use C# 8 `using var` for each allocation:
  ```csharp
  using var hA = new NativeArray<float>(_src.Map.Height, Allocator.TempJob);
  using var rA = new NativeArray<float>(_src.Map.Rough, Allocator.TempJob);
  using var wA = new NativeArray<float>(_src.Map.Water, Allocator.TempJob);
  using var te = new NativeArray<byte>(256, Allocator.TempJob);
  using var top = new NativeArray<int>(43 * 43, Allocator.TempJob);
  using var refM = new NativeArray<byte>(43 * 43 * 43, Allocator.TempJob);
  ```

---

### Finding MEM-08 [LOW]: Allocator.Temp Used Outside Job Across Extended Outer Loop
- **File & Lines:** `Assets/CoreEngine/Tests/FarBandSeamOracleTests.cs:45`
- **Mechanism:**  
  ```csharp
  var surf = new NativeArray<byte>(256, Allocator.Temp);
  ```
  `Allocator.Temp` allocates from Unity's per-frame temporary buffer. Here, it is held across nested loops that invoke 18 chunk generation passes (`TerrainGenChunkSource.Generate`). While disposed in `finally`, retaining `Allocator.Temp` allocations across long multi-second synchronous execution runs risks exhausting Unity's internal 4 MB temp allocator memory block.
- **Arithmetic:** 256 bytes.
- **Concrete Fix:**
  Change `Allocator.Temp` to `Allocator.TempJob`:
  ```csharp
  using var surf = new NativeArray<byte>(256, Allocator.TempJob);
  ```

---

### Finding MEM-09 [LOW]: High TempJob Allocator Churn (9,261 Chunk Column Passes)
- **File & Lines:** `Assets/CoreEngine/Tests/PaletteHistogramReport.cs:150-160`
- **Mechanism:**  
  In `DistinctMaterialsPerDenseBrick_MapV4Seed42()`, 9,261 chunks are generated across 3 sites (`3 * 21 * 21 * 7 layers = 9,261`).  
  Line 158 calls:
  ```csharp
  src.Generate(coord, chunk, handles, pool, null);
  ```
  Passing `pass = null` forces `TerrainGenChunkSource.Generate` to execute:
  ```csharp
  ColumnPass own = pass == null ? new ColumnPass(Allocator.TempJob) : null;
  ...
  own.Dispose();
  ```
  `ColumnPass` allocates ~2.6 MB in `Allocator.TempJob` (`_r`, `_w`, `_sampleH`, `_sampleR`, `_sampleW`, `_colS`, `_colStep`, `_colCd`, `_outM`).  
  Allocating and freeing 2.6 MB in `TempJob` 9,261 times creates **24.1 GB** of allocation churn in Unity's job allocator.
- **Arithmetic:** `9,261 * 2.6 MB = 24,078 MB` (~24.1 GB churn).
- **Concrete Fix:**
  Allocate one persistent `ColumnPass` before the loop and pass it in:
  ```csharp
  using var pass = new TerrainGenChunkSource.ColumnPass(Allocator.Persistent);
  ...
  src.Generate(coord, chunk, handles, pool, pass);
  ```

---

## 4. Technical Analysis of the 22.5 GB Task 37e Crash

The reference failure in `tools/overnight/blocked/37e-LakeRestTests.LEAKED.cs.txt` provides an essential lesson in large-world test architecture:
- **The Defect:** Task 37e intended to verify flat lake water levels across 4 seeds. It introduced a new EditMode test with a parallel `RestJob` that sampled every lake cell in a SizeClass2 world across 4 seeds simultaneously via a voxel-sampling hook.
- **The Geometry & Arithmetic:**
  - A SizeClass2 world is $1024 \times 1024$ map cells ($80,000 \times 80,000$ voxels horizontally, up to $8,000$ voxels vertically).
  - Lakes cover approximately 5% to 8% of the world area = **50,000 to 80,000 vertical column stacks**.
  - A column stack spans from cavern floors to mountain plateaus (up to 60 vertical chunks = 7,680 voxels high).
  - Attempting to gather, allocate, or evaluate voxels across all lake columns at once scales with:
    $$\text{Lake Columns} \times \text{Voxel Height} \times 4\text{ seeds} \approx 60,000 \times 4,000 \times 4 = 960,000,000 \text{ voxels}$$
  - When instantiated as chunk structures or native arrays per column/cell across job threads, memory scaled directly into **tens of gigabytes**, swiftly exhausting physical RAM and consuming 14.8 GB of swap before freezing macOS.
- **Audit Takeaway:**
  In Voxel Terraria's large-world architecture (SizeClass 2), tests must **NEVER** allocate or evaluate data structures whose size scales with:
  $$\mathcal{O}(\text{world columns} \times \text{height}) \quad \text{or} \quad \mathcal{O}(\text{feature cell count} \times \text{chunks})$$
  Evaluations must either:
  1. Operate purely on the 2D heightfield/map view (`WorldMap.View`, $\mathcal{O}(N^2)$ where $N=1024$, ~4 MB), OR
  2. Sample a bounded, sparse window of chunks (e.g. radius $\le 2$, $\le 25$ chunks) with an explicit, reused `BrickDataPool`.

---

## 5. Comprehensive List of Tests Audited and Found Fine

A total of **75 files** were audited. The following **66 test and helper files** strictly adhere to memory safety standards, properly dispose all native and managed buffers, use bounded domains, or perform pure zero-allocation computations:

### Assets/TerrainGen/Tests (17 clean files):
1. `CaveTests.cs` — Reads shared map via `SharedMaps.Get`; tests cave interval math; negligible memory.
2. `DangerTests.cs` — Evaluates danger histogram against cached `SharedMaps.Get`; scalar accumulator.
3. `DetailCullTests.cs` — Runs chunk detail cull job; allocates `Allocator.TempJob` buffers wrapped in `using var`; all buffers properly disposed.
4. `EasyAreaTests.cs` — Loops over 20 seeds; builds 1 map at a time with `using var map = WorldMap.Build(...)`, disposed immediately on loop iteration exit.
5. `FeatureTests.cs` — Evaluates landmark visibility on a sparse 64x64 sub-grid (`eyeStride = 16`); no bulk allocations.
6. `HydrologyTests.cs` — Uses `SharedMaps.Get`; allocates one static 4 MB `_parent` array once for flood tests.
7. `LandformClassTests.cs` — Reads 4 seeds from `SharedMaps.Get`; evaluates landform distributions; no bulk voxel allocations.
8. `PaletteSampleTests.cs` — Queries `SharedMaps.Get`; samples columns point-by-point; minimal memory.
9. `PaletteSceneExport.cs` — Builds 1 map at a time; disposes `ctx.map.Dispose()` in a strict `finally` block.
10. `PlayMetricsReport.cs` — Generates metrics; builds 1 map at a time using `using var map = WorldMap.Build(spec);`.
11. `RegionTests.cs` — Uses `SharedMaps.Get`; temporary build for determinism check wrapped in `using var b = WorldMap.Build(spec);`.
12. `ReportOnly.cs` — Helper gating class; zero allocations.
13. `RouteTests.cs` — Route connectivity checks; reads `SharedMaps.Get` or builds 1 map sequentially in sweep with `using var map`.
14. `StampTests.cs` — Reads `SharedMaps.Get`; tests analytical ledge profiles; minimal memory.
15. `TerrainGenTests.cs` — Comprehensive Burst/analytical parity tests; every `NativeArray` is wrapped in `using var`; `a` and `b` maps disposed in `finally`.
16. `V0DenseBrickTests.cs` — Dense brick evaluation; every call to `Dense()` uses `using var` for `hA`, `rA`, `wA`, and column buffers.
17. `WorldRecordTests.cs` — Reuses `SharedMaps.Get`; temporary v4/v3 builds disposed via `using var`; generated debug textures destroyed via `DestroyImmediate`.

### Assets/CoreEngine/Tests (49 clean files):
1. `AboveWorldCeilingTests.cs` — Uses `FakeWorld` with small `HashSet<int3>` and simulated motor; negligible memory.
2. `BrickPoolContiguityTests.cs` — Exercises `BrickDataPool` contiguous allocation; all tests wrap pools in `using var pool = new BrickDataPool(...)`.
3. `BuoyancyTests.cs` — Uses `FakeWorld` with small `Dictionary<int3, byte>`; zero large allocations.
4. `BurstMonoIdentityProbeTests.cs` — Compiles and runs `ColumnSampleJob`; uses `using var` for all `NativeArray`s and `ColumnSampler.State`.
5. `CascadeAsyncRebuildTests.cs` — Tests sync/async LOD cascades; explicitly disposes `sync`, `async`, and `pool` in `finally`.
6. `CoordMathTests.cs` — Pure integer arithmetic and bit-shift proofs; zero allocations.
7. `DestructionReducerTests.cs` — Simulates 400K destruction event in memory; uses `FakeStore` backed by `Dictionary<int3, byte>` (~13 MB heap), cleanly collected by GC.
8. `EditServiceTests.cs` — Tests orchestrator using mock `RecordingWriter`; minimal memory.
9. `FluidActiveRegionTests.cs` — Tests wake and sleep radius hysteresis math; zero allocations.
10. `FluidBenchPlanTests.cs` — Tests configuration parsing strings; zero bulk allocations.
11. `FluidConservationTests.cs` — Pure CPU oracle conservation tests; minimal sandbox memory.
12. `FluidReadbackInvariantTests.cs` — Asserts constants; zero allocations.
13. `FluidRegionBrushGuardTests.cs` — Coordinate math and paint guard bounds; zero allocations.
14. `FluidRosterTests.cs` — Runs 16x32x16 `FluidReferenceCPU` sandbox (~8 KB); zero unmanaged leaks.
15. `FluidSlopedTerrainTests.cs` — Runs 32x32x32 `FluidReferenceCPU` sandbox (~32 KB); zero unmanaged leaks.
16. `FluidSlowViscositySettleTests.cs` — Runs 32x32x32 `FluidReferenceCPU` sandbox (~32 KB); zero unmanaged leaks.
17. `FluidTieBreakVarianceTests.cs` — Runs 64x32x64 `FluidReferenceCPU` sandbox (~131 KB); zero unmanaged leaks.
18. `FluidTileMapTests.cs` — Tests sparse active set toroidal directory; pure managed C# arrays with immediate unit freeing.
19. `FluidTileResidencyTests.cs` — Allocates `BrickDataPool(8192)` in `[SetUp]`; properly disposes `_pool.Dispose()` in `[TearDown]`.
20. `FluidWakeQueueTests.cs` — Tests ring queue with capacity 64; negligible memory.
21. `GenerationDiagnosticTests.cs` — Single chunk column dump; wraps `pool.Dispose()` in `finally`.
22. `GenerationTests.cs` — Tests chunk classification and strata; all 6 test methods wrap `BrickDataPool` allocations in `try...finally { pool.Dispose(); }`.
23. `IslandSpawnTests.cs` — Pure geometric coordinate derivation math; zero allocations.
24. `LightingConfigTests.cs` — Tests JSON/text config deserialization and defaults; minimal memory.
25. `LightingTests.cs` — Phase 7 lighting proofs; disposes `_lights.Dispose()` in `[TearDown]`; all local pools disposed in `finally`.
26. `MemoryModelTests.cs` — Allocates `BrickDataPool(100)` in `[SetUp]`; disposes `_pool.Dispose()` in `[TearDown]`.
27. `OpDrainCursorTests.cs` — Tests op drain iterator; small list allocations up to 256 KB.
28. `PaletteSyncTests.cs` — Parses HLSL and C# text headers; minimal memory.
29. `PlayerConfigTests.cs` — Validates player movement configuration fields; zero allocations.
30. `PlayerMotorTests.cs` — Tests movement against `FakeWorld` (`HashSet<int3>`); minimal memory.
31. `ProjectileTraceTests.cs` — Tests DDA ray walker against `FakeWorld`; minimal memory.
32. `RaymarchDenseSkipTests.cs` — Allocates `BrickDataPool(1000)` in `[SetUp]` and disposes in `[TearDown]`; fuzz test disposes `pool.Dispose()` in `finally`.
33. `RaymarchMacroSkipTests.cs` — Allocates `BrickDataPool(400)` in `[SetUp]` and disposes in `[TearDown]`; fuzz test disposes `pool.Dispose()` in `finally`.
34. `RaymarchMipReseedTests.cs` — Allocates `BrickDataPool(2000)` in `[SetUp]` and disposes in `[TearDown]`; fuzz tests dispose pools in `finally`.
35. `RaymarchMipTests.cs` — Allocates `BrickDataPool(400)` in `[SetUp]` and disposes in `[TearDown]`; fuzz test disposes `pool.Dispose()` in `finally`.
36. `RaymarchOccupancyTests.cs` — Allocates `BrickDataPool(400)` in `[SetUp]` and disposes in `[TearDown]`; fuzz test disposes `pool.Dispose()` in `finally`.
37. `RaymarchReferenceTests.cs` — Algorithm definitions and ray struct headers; zero runtime state.
38. `RaymarchTests.cs` — Allocates `BrickDataPool(10)` in `[SetUp]` and disposes in `[TearDown]`.
39. `ScratchPoolReuseTests.cs` — Tests pool re-acquisition; all tests wrap pools in `using (var pool = ...)`.
40. `ShadowRayTests.cs` — Allocates `BrickDataPool(20000)` in `[SetUp]` and disposes in `[TearDown]`.
41. `StreamingRequirementTests.cs` — Mathematical equations for streaming speeds; zero allocations.
42. `StreamingTests.cs` — Tests streaming and delta serialization; every single test wraps `BrickDataPool` in `using var pool = ...`.
43. `SunCycleTests.cs` — Celestial sphere and sun angle trigonometric math; zero allocations.
44. `SweptCCDTests.cs` — Continuous collision detection against `FakeWorld`; minimal memory.
45. `TightGuardTests.cs` — Closed-form raymarch guard boundary math; zero allocations.
46. `UploadDirtyBoxTests.cs` — Tests clipmap toroidal slot aliasing; properly disposes `_clip?.Dispose()` and `_pool?.Dispose()` in `[TearDown]`.
47. `WaterSurfaceClassificationTests.cs` — Point classification of water surfaces; zero allocations.
48. `WorldGenConstantsTests.cs` — Content hash and constant verification; zero allocations.
49. `VerticalStreamingTests.cs` — Properly disposes `cascades`, `clip`, and `pool` in `finally` (flagged in Finding MEM-05 solely for peak capacity sizing).

---

## 6. Implementation Checklist for Future Test Hardening

When adding or refactoring EditMode tests in this repository, enforce the following guidelines:
1. **Never allocate whole-world arrays:** If a test needs to verify terrain properties, test against `WorldMap.View` (2D heightfield) or evaluate a localized chunk set ($\le 25$ chunks).
2. **Never leave `IDisposable` to GC:** Any `BrickDataPool`, `TerrainClipmap`, `CascadeTierPool`, `LightSourceBuffer`, or `WorldMap` must be wrapped in `using var` or disposed in a `finally` block. Never place `.Dispose()` after assertions.
3. **Never instantiate `uint[] L0` of size 512x256x512 per test:** Share an all-air buffer across tests or test logic on 64x32x64 dimensions.
4. **Bound caches:** All static caches (like `SharedMaps`) must implement bounded eviction (LRU) so multi-seed test sweeps do not accumulate gigabytes of pinned memory.
5. **Clean up Temp allocations:** Never use `Allocator.Temp` across long multi-second synchronous test loops; use `Allocator.TempJob` with explicit disposal.
