// ==========================================
// Assets/CoreEngine/Simulation/FluidWriteCoalescer.cs
//
// TASK 270b6 (from agy/improvements wave 5, moved out of FluidOpListReadback so a test can drive it without a GPU
// simulation). One FluidOpListReadback.ApplyRange's voxel writes, coalesced for the two listeners that want boxes,
// not voxels:
//   - the sun cache: per CHUNK, a voxel box [lo, hiExcl) -> SunCache.NotifyEditedBox (exact dirty lines once the
//     mirror holds the chunk, instead of every held tile the whole chunk crosses going stale);
//   - the torch flood: per BRICK, an inclusive box of the air <-> solid writes -> TorchFloodPool.NotifyBrickBox (one
//     call per brick instead of one per voxel; the flood merges its edits per brick anyway).
// Direct-mapped caches emptied by bumping a generation (as ApplyRange's wake dedup, task 270b3). A collision hands the
// old entry on at once, so no write is ever lost; it only splits a box in two. Main thread only (ApplyRange).
// ==========================================
using System;
using Unity.Mathematics;

namespace VoxelEngine.Simulation
{
    public sealed class FluidWriteCoalescer
    {
        const int SC = 16, SC_MASK = SC - 1, TF = 64, TF_MASK = TF - 1;
        readonly int3[] _scKey = new int3[SC], _scLo = new int3[SC], _scHi = new int3[SC];
        readonly uint[] _scGen = new uint[SC];
        readonly int[] _scTouched = new int[SC];
        readonly int3[] _tfKey = new int3[TF], _tfLo = new int3[TF], _tfHi = new int3[TF];
        readonly uint[] _tfGen = new uint[TF];
        readonly int[] _tfTouched = new int[TF];
        uint _gen;
        int _scN, _tfN;

        /// This apply's listeners (Begin): SunCache.Active != null / TorchFloodPool.HasActiveTorches.
        public bool Sun { get; private set; }
        public bool Torch { get; private set; }
        /// Where the boxes go (tests replace them).
        public Action<int3, int3, int3> SunSink = VoxelEngine.Rendering.SunCache.NotifyEditedBox;   // (chunk, lo, hiExcl)
        public Action<int3, int3> TorchSink = VoxelEngine.Rendering.TorchFloodPool.NotifyBrickBox;   // (lo, hi) inclusive
        /// Boxes handed on (cumulative).
        public long SunBoxes, TorchBoxes;

        public void Begin(bool sun, bool torch)
        {
            Sun = sun; Torch = torch;
            _scN = _tfN = 0;
            if (++_gen == 0u)
            {
                Array.Clear(_scGen, 0, SC); Array.Clear(_tfGen, 0, TF);
                _gen = 1u;
            }
        }

        static int Slot(int3 key, int mask)
        {
            uint h = unchecked((uint)key.x * 73856093u) ^ unchecked((uint)key.y * 19349663u) ^ unchecked((uint)key.z * 83492791u);
            return (int)((h ^ (h >> 16)) & (uint)mask);
        }

        /// Voxel v of chunk `chunk` was written.
        public void SunVoxel(int3 v, int3 chunk)
        {
            int k = Slot(chunk, SC_MASK);
            if (_scGen[k] == _gen)
            {
                if (_scKey[k].Equals(chunk)) { _scLo[k] = math.min(_scLo[k], v); _scHi[k] = math.max(_scHi[k], v + 1); return; }
                SunSink(_scKey[k], _scLo[k], _scHi[k]); SunBoxes++;
            }
            else { _scGen[k] = _gen; _scTouched[_scN++] = k; }
            _scKey[k] = chunk; _scLo[k] = v; _scHi[k] = v + 1;
        }

        /// Voxel v opened or closed (air <-> not air).
        public void TorchVoxel(int3 v)
        {
            int3 b = v >> 3;
            int k = Slot(b, TF_MASK);
            if (_tfGen[k] == _gen)
            {
                if (_tfKey[k].Equals(b)) { _tfLo[k] = math.min(_tfLo[k], v); _tfHi[k] = math.max(_tfHi[k], v); return; }
                TorchSink(_tfLo[k], _tfHi[k]); TorchBoxes++;
            }
            else { _tfGen[k] = _gen; _tfTouched[_tfN++] = k; }
            _tfKey[k] = b; _tfLo[k] = v; _tfHi[k] = v;
        }

        /// End of the apply: hands every open box on.
        public void Flush()
        {
            for (int i = 0; i < _scN; i++) { int k = _scTouched[i]; SunSink(_scKey[k], _scLo[k], _scHi[k]); SunBoxes++; }
            for (int i = 0; i < _tfN; i++) { int k = _tfTouched[i]; TorchSink(_tfLo[k], _tfHi[k]); TorchBoxes++; }
            _scN = _tfN = 0;
        }
    }
}
