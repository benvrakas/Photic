using System;
using System.IO;
using System.Text;

namespace Photic.EarlyStart
{
    /// Finds the list of graphics systems in the game's settings file (globalgamemanagers) and puts DirectX 12 first, with DirectX 11 behind it for cards
    /// that can't do it. Works on a copy; reads the file's own table of contents, so it does not matter if another mod has changed the file.
    internal static class GraphicsApi
    {
        private const int D3D11 = 2, D3D12 = 18, BuildSettings = 141;

        /// The changed file, or null with the reason. An empty reason means that DirectX 12 comes first already.
        public static byte[] Change(byte[] file, out string why)
        {
            why = null; var (at, size) = Find(file, BuildSettings); if (at < 0) { why = "the game's settings file has a layout this mod does not know"; return null; }
            // The list: how many, then a number for each. Nothing else in this part looks like it.
            for (int i = at; i + 8 <= at + size; i += 4)
            {
                int n = BitConverter.ToInt32(file, i); if (n < 1 || n > 5 || i + 4 + n * 4 > at + size) continue;
                bool list = true, ours = false; for (int k = 0; k < n; k++) { int api = BitConverter.ToInt32(file, i + 4 + k * 4); ours |= api == D3D11 || api == D3D12; list &= api == D3D11 || api == D3D12 || api == 17 || api == 21; }
                if (!list || !ours) continue; if (BitConverter.ToInt32(file, i + 4) == D3D12) { why = ""; return null; }
                var copy = (byte[])file.Clone(); BitConverter.GetBytes(D3D12).CopyTo(copy, i + 4); if (n > 1) BitConverter.GetBytes(D3D11).CopyTo(copy, i + 8); return copy;
            }
            why = "the list of graphics systems was not found"; return null;
        }

        // Unity's file format, version 21: a header with the highest byte first, then what kinds of things there are, then where each thing is.
        private static (int, int) Find(byte[] f, int kind)
        {
            int Big(int i) => f[i] << 24 | f[i + 1] << 16 | f[i + 2] << 8 | f[i + 3];
            if (f.Length < 64 || Big(8) != 21 || f[16] != 0) return (-1, 0); int data = Big(12), p = 20;
            while (f[p] != 0) p++; p++; p += 4; bool tree = f[p++] != 0; if (tree) return (-1, 0);
            int kinds = BitConverter.ToInt32(f, p); p += 4; var ids = new int[kinds];
            for (int i = 0; i < kinds; i++) { ids[i] = BitConverter.ToInt32(f, p); p += 7; if (ids[i] == 114) p += 16; p += 16; }
            int things = BitConverter.ToInt32(f, p); p += 4;
            for (int i = 0; i < things; i++)
            {
                p = (p + 3) & ~3; int start = BitConverter.ToInt32(f, p + 8), size = BitConverter.ToInt32(f, p + 12), type = BitConverter.ToInt32(f, p + 16); p += 20;
                if (type >= 0 && type < kinds && ids[type] == kind) return (data + start, size);
            }
            return (-1, 0);
        }
    }
}
