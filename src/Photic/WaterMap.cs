using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Photic
{
    /// What the water is like at every point around the camera: three nested grids of 32x32x32 cells of 4, 8 and 16 m (128, 256 and 512 m wide).
    /// The game's own grid ends 64 m away, which is nearer than most biomes let you see.
    /// Same sources as the game: the biome map, with AtmosphereVolume shapes on top (caves, wrecks, the Lost River).
    /// Looking things up happens on the main thread, a little per frame; blending the edges happens on another thread.
    internal sealed class WaterMap
    {
        public const int Cells = 32, Levels = 3, Values = 12;
        private const int All = Cells * Cells * Cells;
        private const float RefreshEvery = 3;             // seconds; terrain that loads later brings its own shapes
        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        public sealed class Level
        {
            public readonly float CellSize;
            public Vector3 Corner;                        // of the finished grid
            public float[] Data;                          // finished: loss and clear zone, scatter and share of the sun, own light and level of the region
            public bool Fresh;                            // changed since it was last handed over
            internal readonly byte[] Kind = new byte[All], NextKind = new byte[All];
            internal Vector3 NextCorner; internal bool Known, Whole; internal float Done = -100, All_ = -100; // when it was last finished, and when every cell of it was last asked anew
            public bool Again;                            // blend once more, with the same kinds
            public Level(float size) { CellSize = size; }
        }
        public readonly Level[] Grids = { new Level(4), new Level(8), new Level(16) };
        public bool Ready { get; private set; }
        public float WorstMs;                             // most time taken in one frame, for tests

        private readonly Dictionary<string, byte> _numbers = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private readonly List<float[]> _kinds = new List<float[]>(); private readonly List<string> _names = new List<string>();
        private readonly List<AtmosphereVolume> _shapes = new List<AtmosphereVolume>();
        private Level _busy; private int _at, _todos; private readonly int[] _todo = new int[All]; private readonly byte[] _nothing = Nothing(); private readonly bool[] _near = new bool[All]; private readonly byte[] _columns = new byte[Cells * Cells * Layers]; private readonly int[] _layer = new int[Cells]; private const int Layers = 8; private Task<float[]> _blend;
        private float _transmission = -1, _regions = -1; private bool _rooms;

        public void Update(Vector3 eye)
        {
            var biomes = WaterBiomeManager.main; var world = LargeWorld.main;
            if (biomes == null || (world == null ? !Watch.Menu : !world.IsMounted())) return; // the menu has one kind of water everywhere
            long start = Stopwatch.GetTimestamp(); double most = Ready ? 0.3 : 4;
            var water = biomes.GetComponent<WaterscapeVolume>();
            float regions = RegionFog.Stamp + Rooms.Stamp; if (water != null && water.GetTransmission() != _transmission) { _regions = regions; _transmission = water.GetTransmission(); _numbers.Clear(); _kinds.Clear(); _names.Clear(); foreach (var l in Grids) l.Known = false; _busy = _blend == null ? null : _busy; }
            if (regions != _regions)
            {
                // Only how thick each kind is has changed, not which kind is where: looking up all cells again took seconds, and until then the water was that of the look before.
                _regions = regions; for (int n = 0; n < _kinds.Count; n++) { var k = (float[])_kinds[n].Clone(); float thick = Rooms.Level(_names[n], k[1] / k[11]), by = thick / k[11]; for (int i = 0; i < 11; i++) if (i != 3 && i != 7) k[i] *= by; k[11] = thick; _kinds[n] = k; }
                foreach (var l in Grids) l.Again = l.Known;
                // TRIAL(T-140): the slider first, then the look at the cells that is going on: beside a wreck that took so long that nothing changed for more than four seconds.
                if (_blend == null && _busy != null && _busy.Known) { _busy.NextCorner = _busy.Corner; _busy.All_ = float.MinValue; _busy = null; }
                if (_rooms != Settings.RoomsOn.On) { _rooms = Settings.RoomsOn.On; foreach (var l in Grids) l.All_ = float.MinValue; } // which kind is where changes too, in the wrapping of the gun (NameAt)
            }

            if (_blend != null)
            {
                if (!_blend.IsCompleted) return;
                if (_blend.Status == TaskStatus.RanToCompletion) { { if (_busy.Data != null) lock (_spare) _spare.Push(_busy.Data); } _busy.Data = _blend.Result; _busy.Corner = _busy.NextCorner; _busy.Fresh = true; _busy.Done = Time.unscaledTime; if (_busy.Whole) _busy.All_ = _busy.Done; }
                else Plugin.Log.LogError("water map: " + _blend.Exception?.GetBaseException());
                _blend = null; _busy = null;
                Ready = Ready || Array.TrueForAll(Grids, l => l.Data != null);
            }
            if (_busy == null) foreach (var l in Grids) if (l.Again) { _busy = l; l.Whole = false; Mix(); return; }
            if (_busy == null)
            {
                // In fast flight the finest is due all the time, and must not keep the others waiting: first comes what has waited longest, for its size.
                Level next = null; Vector3 to = default; bool keep = false; float longest = float.MinValue;
                foreach (var l in Grids)
                {
                    // Snapped to whole cells, so the picture never crawls while swimming.
                    float half = Cells / 2 * l.CellSize, s = l.CellSize;
                    var corner = new Vector3(Mathf.Floor(eye.x / s) * s - half, Mathf.Floor(eye.y / s) * s - half, Mathf.Floor(eye.z / s) * s - half);
                    bool moved = !l.Known || (corner - l.NextCorner).sqrMagnitude > 0.01f, stale = Time.unscaledTime - l.All_ > (moved ? RefreshEvery * 2 : RefreshEvery); // in flight, blocks of the world load and bring other water with them
                    if (!moved && !stale) continue;
                    float waited = (Time.unscaledTime - l.Done) / l.CellSize; if (waited > longest) { longest = waited; next = l; to = corner; keep = l.Known && !stale; }
                }
                if (next == null) return; Begin(next, to, keep);
            }
            float size = _busy.CellSize; var from = _busy.NextCorner;
            for (; _at < _todos; _at++)
            {
                if ((_at & 31) == 31 && (Stopwatch.GetTimestamp() - start) / TicksPerMs > most) break;
                int i = _todo[_at]; var p = from + new Vector3(i % Cells + 0.5f, i / Cells % Cells + 0.5f, i / (Cells * Cells) + 0.5f) * size;
                _busy.NextKind[i] = _near[i] ? NumberAt(p, world, biomes) : Column(i, p, world, biomes);
            }
            if (_at >= _todos)
            {
                Buffer.BlockCopy(_busy.NextKind, 0, _busy.Kind, 0, All); _busy.Known = true;
                Mix();
            }
            WorstMs = Mathf.Max(WorstMs, (float)((Stopwatch.GetTimestamp() - start) / TicksPerMs));
        }

        // Blends the kinds of the grid being worked on, on another thread.
        private void Mix()
        {
            _busy.Again = false; var kinds = _kinds.ToArray(); var cells = _cells; Buffer.BlockCopy(_busy.Kind, 0, cells, 0, All); // only one is worked on at a time
            _blend = Task.Run(() => Blend(cells, kinds));
        }

        // reuse: keep what is known of the cells that are still inside, and look up only the new ones.
        private void Begin(Level l, Vector3 corner, bool reuse)
        {
            var by = (corner - l.NextCorner) / l.CellSize; int dx = Mathf.RoundToInt(by.x), dy = Mathf.RoundToInt(by.y), dz = Mathf.RoundToInt(by.z);
            _busy = l; _at = 0; l.NextCorner = corner; l.Whole = !reuse; _todos = 0; Buffer.BlockCopy(_nothing, 0, l.NextKind, 0, All);
            // Rows are copied in one piece, and only the cells that are new go on the list.
            int first = Mathf.Clamp(-dx, 0, Cells), end = Mathf.Clamp(Cells - dx, first, Cells);
            for (int z = 0, row = 0; z < Cells; z++) for (int y = 0; y < Cells; y++, row += Cells)
            {
                int b = y + dy, c = z + dz, from = 0, to = 0; if (reuse && end > first && (uint)b < Cells && (uint)c < Cells) { from = first; to = end; Buffer.BlockCopy(l.Kind, from + dx + Cells * (b + Cells * c), l.NextKind, row + from, to - from); }
                for (int x = 0; x < from; x++) _todo[_todos++] = row + x; for (int x = to; x < Cells; x++) _todo[_todos++] = row + x;
            }
            // The game can give whole blocks of the world a kind of water of their own, one above the other.
            Array.Clear(_near, 0, All); for (int i = 0; i < _columns.Length; i++) _columns[i] = 255; var land = LargeWorld.main; int lowest = int.MaxValue;
            if (land != null && land.streamer != null) for (int y = 0; y < Cells; y++) { _layer[y] = Mathf.FloorToInt(land.land.transform.InverseTransformPoint(corner + new Vector3(0, (y + 0.5f) * l.CellSize, 0)).y / Mathf.Max(1, land.streamer.blocksPerBatch.y)); lowest = Mathf.Min(lowest, _layer[y]); }
            for (int y = 0; y < Cells; y++) _layer[y] = lowest == int.MaxValue ? 0 : Mathf.Min(_layer[y] - lowest, Layers - 1);
            _shapes.Clear();
            if (AtmosphereDirector.main == null) return;
            var box = new Bounds(corner + Vector3.one * (Cells / 2 * l.CellSize), Vector3.one * (Cells * l.CellSize));
            foreach (var v in AtmosphereDirector.main.GetVolumes())
                if (v != null && v.affectsVisuals && !string.IsNullOrEmpty(v.overrideBiome) && v.GetCollider() != null && v.GetCollider().bounds.Intersects(box)) _shapes.Add(v);
            _shapes.Sort((a, b) => a.GetSortKey().CompareTo(b.GetSortKey())); // the last one wins, as in the game
            foreach (var v in _shapes)
            {
                Vector3 low = (v.GetCollider().bounds.min - corner) / l.CellSize - Vector3.one * 0.5f, high = (v.GetCollider().bounds.max - corner) / l.CellSize - Vector3.one * 0.5f; int A(float f) => Mathf.Clamp(Mathf.FloorToInt(f), 0, Cells - 1); int Z(float f) => Mathf.Clamp(Mathf.CeilToInt(f), 0, Cells - 1);
                for (int z = A(low.z); z <= Z(high.z); z++) for (int y = A(low.y); y <= Z(high.y); y++) for (int x = A(low.x); x <= Z(high.x); x++) _near[x + Cells * (y + Cells * z)] = true;
            }
        }
        private static byte[] Nothing() { var a = new byte[All]; for (int i = 0; i < All; i++) a[i] = 255; return a; }
        private byte Column(int i, Vector3 p, LargeWorld world, WaterBiomeManager biomes)
        {
            int x = i % Cells, y = i / Cells % Cells, z = i / (Cells * Cells), at = x + Cells * (z + Cells * _layer[y]); if (_columns[at] == 255) _columns[at] = Number(world != null ? world.GetBiome(p) ?? "" : "", biomes); return _columns[at];
        }
        /// For tests: cells of the finished grids that differ from what the game says there now.
        public string Compare()
        {
            string all = ""; var biomes = WaterBiomeManager.main; if (_busy != null || _blend != null) return "busy";
            foreach (var l in Grids)
            {
                int wrong = 0, shaped = 0; var swaps = new Dictionary<string, int>(); Begin(l, l.NextCorner, false); _busy = null;
                for (int i = 0; i < All; i++) { if (_near[i]) shaped++; var p = l.NextCorner + new Vector3(i % Cells + 0.5f, i / Cells % Cells + 0.5f, i / (Cells * Cells) + 0.5f) * l.CellSize; if (NumberAt(p, LargeWorld.main, biomes) != l.Kind[i]) { wrong++; string had = "?"; foreach (var k in _numbers) if (k.Value == l.Kind[i]) { had = k.Key; break; } had += " is now " + NameAt(p, LargeWorld.main, out _) + (_near[i] ? " (shape)" : ""); swaps.TryGetValue(had, out int c); swaps[had] = c + 1; } }
                all += $"{l.CellSize} m: {wrong} of {All} cells wrong, {shaped} near a shape; "; foreach (var k in swaps) if (k.Value > 200) all += $"[{k.Key}: {k.Value}] "; all += $"{Time.unscaledTime - l.Done:0.0} s old; ";
            }
            return all;
        }
        private byte NumberAt(Vector3 p, LargeWorld world, WaterBiomeManager biomes) => Number(NameAt(p, world, out _), biomes);
        internal string NameHere(Vector3 p) => NameAt(p, LargeWorld.main, out _);
        private string NameAt(Vector3 p, LargeWorld world, out bool shaped)
        {
            shaped = true; bool wrapped = false;
            for (int i = _shapes.Count - 1; i >= 0; i--)
            {
                var v = _shapes[i];
                if (v == null || v.GetCollider() == null || !v.GetCollider().bounds.Contains(p) || !v.Contains(p)) continue; if (Settings.RoomsOn.On && string.Equals(v.overrideBiome, Rooms.Wrap, StringComparison.OrdinalIgnoreCase)) { wrapped = true; continue; } return wrapped && !Rooms.Dry(v.overrideBiome) ? DryBeside(p) ?? v.overrideBiome : v.overrideBiome;
            }
            if (wrapped && DryBeside(p) is string dry) return dry;
            shaped = false; return world != null ? world.GetBiome(p) ?? "" : "";
        }
        // In the wrapping around the gun: the dry room next to this point, in its walls and in the gaps between two rooms. Further away there is the water of the place. Not below a room, where the moonpool's water is.
        private string DryBeside(Vector3 p)
        {
            string best = null; float least = Rooms.WrapDry * Rooms.WrapDry;
            foreach (var v in _shapes)
            {
                if (v == null || v.GetCollider() == null || !Rooms.Dry(v.overrideBiome)) continue; var c = v.GetCollider(); if (p.y < c.bounds.min.y - 2 || c.bounds.SqrDistance(p) >= least) continue;
                float d = (c.ClosestPoint(p) - p).sqrMagnitude; if (d < least) { least = d; best = v.overrideBiome; }
            }
            return best;
        }
        private byte Number(string biome, WaterBiomeManager biomes)
        {
            if (_numbers.TryGetValue(biome, out var n)) return n;
            biomes.GetSettings(biome, out WaterscapeVolume.Settings s); // an unknown name, such as beyond the edge of the world, gets the game's neutral water
            Vector4 k = s.GetExtinctionAndScatteringCoefficients(), e = s.GetEmissive(); Color c = s.scatteringColor.linear; float thick = Rooms.Level(biome, k.y); k *= thick; e *= thick;
            n = (byte)Mathf.Min(_kinds.Count, 254);
            if (n == _kinds.Count) _names.Add(biome); if (n == _kinds.Count) _kinds.Add(new[] { k.x, k.y, k.z, s.startDistance, c.r * k.w, c.g * k.w, c.b * k.w, s.sunlightScale * _transmission, e.x, e.y, e.z, thick });
            return _numbers[biome] = n;
        }

        // Every cell becomes the average of itself and its neighbours, once per direction. Averaging the numbers is what gives water between
        // two biomes a colour between theirs.
        // The arrays are used over and over: 1.5 MB each, several times a second in flight, would make the game stop to clean its memory.
        private static readonly Stack<float[]> _spare = new Stack<float[]>(); private readonly byte[] _cells = new byte[All];
        private static float[] Spare() { lock (_spare) return _spare.Count > 0 ? _spare.Pop() : new float[All * Values]; }
        private static float[] Blend(byte[] cells, float[][] kinds)
        {
            var a = Spare(); var b = Spare();
            for (int i = 0; i < All; i++) Array.Copy(kinds[cells[i]], 0, a, i * Values, Values);
            for (int axis = 0, step = 1; axis < 3; axis++, step *= Cells)
            {
                for (int i = 0; i < All; i++)
                {
                    int at = i / step % Cells, l = (at > 0 ? i - step : i) * Values, m = i * Values, r = (at < Cells - 1 ? i + step : i) * Values;
                    for (int k = 0; k < Values; k++) b[m + k] = a[l + k] * 0.25f + a[m + k] * 0.5f + a[r + k] * 0.25f;
                }
                var t = a; a = b; b = t;
            }
            lock (_spare) _spare.Push(b); return a;
        }

        /// The water at one point, read from the finest finished grid that holds it.
        public bool At(Vector3 p, float[] into)
        {
            foreach (var l in Grids)
            {
                if (l.Data == null) return false;
                var f = (p - l.Corner) / l.CellSize - Vector3.one * 0.5f; int x = Mathf.FloorToInt(f.x), y = Mathf.FloorToInt(f.y), z = Mathf.FloorToInt(f.z);
                if (x < 0 || y < 0 || z < 0 || x > Cells - 2 || y > Cells - 2 || z > Cells - 2) continue;
                f -= new Vector3(x, y, z); Array.Clear(into, 0, Values);
                for (int n = 0; n < 8; n++)
                {
                    float w = ((n & 1) != 0 ? f.x : 1 - f.x) * ((n & 2) != 0 ? f.y : 1 - f.y) * ((n & 4) != 0 ? f.z : 1 - f.z);
                    int i = (x + (n & 1) + Cells * (y + (n >> 1 & 1) + Cells * (z + (n >> 2)))) * Values;
                    for (int k = 0; k < Values; k++) into[k] += l.Data[i + k] * w;
                }
                return true;
            }
            return false;
        }
    }
}
