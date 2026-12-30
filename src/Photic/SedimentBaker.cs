using System;
using System.Collections.Generic;

namespace Photic
{
    /// Works out how much loose sediment lies on each metre of ground in a cube of terrain. It rains down evenly, less under a low roof; from the highest place down, each keeps what its slope can hold and passes
    /// the rest downhill, so that hollows and the feet of slopes fill up and cliffs stay bare. Plain numbers, no Unity: Sediment.cs runs it on a thread of its own.
    internal sealed class SedimentBaker
    {
        internal const int Halo = 16, Block = 160, Tree = 32, TreesPerBlock = 5; // metres. Halo: terrain around the part that is wanted, so that no edge shows
        private byte[] _types = new byte[0], _density = new byte[0]; private int[] _cellAt = new int[0]; private readonly List<int> _cells = new List<int>(); private float[] _load = new float[1 << 16];
        private readonly float[] _flat, _steep; private int _x, _y, _z;
        /// Metres along a side, and what was found: 0 to 255 for every metre, x + Size * (z + Size * y).
        internal int Size { get; private set; } internal byte[] Amount = new byte[0];
        internal SedimentBaker(float[] flat, float[] steep) { _flat = flat; _steep = steep; }

        /// How readily a kind of ground holds silt. The game's table has some 90 names, most with a biome in front ("CZSand", "LostRiver_Ground"), so this goes by the word inside.
        internal static float Loose(string material)
        {
            string m = (material ?? "").ToLowerInvariant(); if (m.Length == 0) return 0.6f; if (m.Contains("lava")) return 0; // no name: not listed, or between two slopes
            if (m.Contains("sand") || m.Contains("ground") || m.Contains("floor") || m.Contains("path") || m.Contains("plateau")) return 1;
            return m.Contains("grass") || m.Contains("plant") || m.Contains("algae") || m.Contains("roots") ? 0.7f : 0.5f; // rock and coral: some settles on anything level
        }

        /// Starts a new cube, open water everywhere. x, y, z: its lowest metre of terrain.
        internal void Begin(int size, int x, int y, int z)
        {
            Size = size; _x = x; _y = y; _z = z; int n = size * size * size; if (_types.Length < n) { _types = new byte[n]; _density = new byte[n]; _cellAt = new int[n]; Amount = new byte[n]; }
            Array.Clear(_types, 0, n); Array.Clear(_density, 0, n); Array.Clear(Amount, 0, n);
        }
        /// A block of terrain as the game stores it: 125 trees, z fastest, then y, then x. except: trees that come from elsewhere.
        internal void PutBlock(byte[] raw, int bx, int by, int bz, HashSet<(int, int, int)> except)
        {
            if (raw == null || raw.Length < 4 || BitConverter.ToInt32(raw, 0) < 4) return; int at = 4;
            for (int x = 0; x < TreesPerBlock; x++) for (int y = 0; y < TreesPerBlock; y++) for (int z = 0; z < TreesPerBlock; z++)
            {
                if (at + 2 > raw.Length) return; int bytes = (raw[at] | raw[at + 1] << 8) * 4; at += 2; int tx = bx * TreesPerBlock + x, ty = by * TreesPerBlock + y, tz = bz * TreesPerBlock + z;
                if (bytes > 0 && at + bytes <= raw.Length && (except == null || !except.Contains((tx, ty, tz)))) PutTree(raw, at, tx, ty, tz); at += bytes;
            }
        }
        internal void PutTree(byte[] raw, int at, int tx, int ty, int tz) { if (raw.Length >= at + 4) Fill(raw, at, 0, tx * Tree - _x, ty * Tree - _y, tz * Tree - _z, Tree); }
        private void Fill(byte[] raw, int tree, int node, int x, int y, int z, int width)
        {
            int size = Size; if (x >= size || y >= size || z >= size || x + width <= 0 || y + width <= 0 || z + width <= 0) return;
            int at = tree + node * 4; byte type = raw[at], dense = raw[at + 1]; int child = raw[at + 2] | raw[at + 3] << 8;
            if (child == 0 || width == 1)
            {
                if (type == 0 && dense == 0) return; int x0 = Math.Max(x, 0), x1 = Math.Min(x + width, size), z0 = Math.Max(z, 0), z1 = Math.Min(z + width, size), y1 = Math.Min(y + width, size);
                for (int yy = Math.Max(y, 0); yy < y1; yy++) for (int zz = z0; zz < z1; zz++) for (int i = x0 + size * (zz + size * yy), end = i + x1 - x0; i < end; i++) { _types[i] = type; _density[i] = dense; }
                return;
            }
            int half = width / 2; for (int c = 0; c < 8; c++) Fill(raw, tree, child + c, x + (c >> 2 & 1) * half, y + (c >> 1 & 1) * half, z + (c & 1) * half, half);
        }

        internal byte Kind(int i) => _types[i];
        private bool Solid(int i) => _density[i] == 0 ? _types[i] != 0 : _density[i] >= 126; // the game's own rule
        internal void Settle()
        {
            int size = Size, layer = size * size; _cells.Clear();
            for (int y = 0; y < size; y++) for (int z = 0; z < size; z++) for (int x = 0, i = size * (z + size * y); x < size; x++, i++)
            {
                _cellAt[i] = -1; if ((_types[i] | _density[i]) == 0 || x == 0 || y == 0 || z == 0 || x == size - 1 || y == size - 1 || z == size - 1 || !Solid(i) || Solid(i + layer)) continue; _cellAt[i] = _cells.Count; _cells.Add(i);
            }
            if (_load.Length < _cells.Count) _load = new float[_cells.Count * 3 / 2];
            for (int c = 0; c < _cells.Count; c++)
            {
                int i = _cells[c], y = i / layer, roof = 0; for (int up = 2; up <= 12 && y + up < size; up++) if (Solid(i + up * layer)) { roof = up; break; }
                _load[c] = roof == 0 ? 1 : 0.35f + 0.05f * roof;
            }
            for (int c = _cells.Count - 1; c >= 0; c--)
            {
                int i = _cells[c], y = i / layer, z = i / size % size, x = i % size; float slope = Slope(x, y, z), hold = 1 - Smooth(18, 45, slope), loose = slope < 35 ? _flat[_types[i]] : _steep[_types[i]], keep = Math.Min(_load[c] * hold, 4);
                int down = hold < 0.98f || _load[c] > 1.5f ? Lowest(x, y, z) : -1; if (down >= 0 && down < c) _load[down] += (_load[c] - keep) * 0.9f;
                Amount[i] = (byte)Math.Min(255, 255 * 0.6f * loose * keep / (1 + 0.35f * keep));
            }
        }
        private float Field(int x, int y, int z) { int i = x + Size * (z + Size * y); byte d = _density[i]; return d == 0 ? _types[i] != 0 ? 1 : -1 : (d - 126f) / 126; }
        private float Slope(int x, int y, int z)
        {
            if (x < 2 || y < 2 || z < 2 || x >= Size - 2 || y >= Size - 2 || z >= Size - 2) return 0; float gx = 0, gy = 0, gz = 0;
            for (int k = -1; k <= 1; k++)
            {
                gx += Field(x + 2, y, z + k) - Field(x - 2, y, z + k) + Field(x + 2, y + 1, z + k) - Field(x - 2, y + 1, z + k);
                gz += Field(x + k, y, z + 2) - Field(x + k, y, z - 2) + Field(x + k, y + 1, z + 2) - Field(x + k, y + 1, z - 2);
                gy += Field(x + k, y + 2, z) - Field(x + k, y - 1, z) + Field(x, y + 2, z + k) - Field(x, y - 1, z + k);
            }
            return (float)(Math.Atan2(Math.Sqrt(gx * gx + gz * gz), Math.Max(-gy, 1e-3f)) * 57.29578);
        }
        /// The lowest ground among the eight neighbours, up to 4 m further down.
        private int Lowest(int x, int y, int z)
        {
            int best = -1, bestY = y, size = Size; for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue; int nx = x + dx, nz = z + dz; if (nx < 1 || nz < 1 || nx >= size - 1 || nz >= size - 1) continue; int n = nx + size * (nz + size * y); if (Solid(n) && Solid(n + size * size)) continue;
                for (int ny = y - 1; ny >= Math.Max(1, y - 4); ny--) { int c = _cellAt[nx + size * (nz + size * ny)]; if (c < 0) continue; if (ny < bestY) { bestY = ny; best = c; } break; }
            }
            return best;
        }
        private static float Smooth(float a, float b, float v) { v = Math.Max(0, Math.Min(1, (v - a) / (b - a))); return v * v * (3 - 2 * v); }
    }
}
