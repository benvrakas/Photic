using System;
using UnityEngine;

namespace Photic
{
    /// A drop of water on glass that runs when it is pulled hard enough: on the diver's mask (MaskWater.cs) and on the window of the vehicle one steers (WetWindow.cs).
    /// One physics for both, in metres: what holds a drop, how fast it runs, how its way and the drop itself dry. Only the size of the glass differs, so a large window takes longer to clear than a mask. Lengths are in units of the pane, whose size in metres the caller gives.
    internal struct Drop
    {
        public Vector2 At, Go; public float Size, Left, Seed, Dries; public int Bulges; public bool Air; // Left: how far it still runs until it leaves a bead behind; Dries: what is left of its life, as a share of the time the pane takes to clear
        internal const float Fastest = 0.2f, Hangs = 4.5f, WayDries = 0.5f; // metres a second under its own weight; seconds until what stays hanging has dried; how much of a wet way dries in a second
        /// Seconds until a pane is clear: the way down over it, and what stays hanging. high: metres.
        public static float Clear(float high) => Hangs + high / Fastest;
        /// One step. pull: 1 = its weight; metre: metres in one unit; since: seconds since the last one, if Glide came in between. True when it leaves a bead behind.
        public bool Run(Vector2 pull, float dt, float metre, float since)
        {
            float hold = 0.0008f + 0.0004f * Mathf.PerlinNoise(Seed, 7) + 0.0009f * Mathf.PerlinNoise(At.x * metre * 140 + 50, At.y * metre * 100 + Seed), hard = pull.magnitude, free = hard * Size * metre - hold; // the glass is cleaner in some places than in others, so they stop and go
            if (free <= 0 && Go.sqrMagnitude < 1e-6f) { Go = Vector2.zero; return false; } var want = pull * (Mathf.Clamp(free * 60, 0, Fastest * Mathf.Max(1, hard)) / metre / Mathf.Max(hard, 1e-4f)); want.x += (Mathf.PerlinNoise(At.y * metre * 100 + Seed, 3) - 0.5f) * want.magnitude * 0.7f; Go = Vector2.Lerp(Go, want, 1 - Mathf.Exp(-since * 10)); return Glide(dt);
        }
        /// On as it was going.
        public bool Glide(float dt) { var step = Go * dt; At += step; float went = step.magnitude; Size -= went * 0.008f; Left -= went / Size; return Left < 0; }
        /// How large it still looks while it dries, for a pane that takes this many seconds: it shrinks in its last second.
        public float Shrunk(float clear) => Size * Mathf.Sqrt(Mathf.Clamp01(Dries * clear / Mathf.Min(1, clear * 0.2f)));

        private const int Grid = 64; private static readonly int[] _first = new int[Grid * Grid]; private static int[] _next = new int[0];
        /// A drop that runs into another takes it along. most: how large one gets.
        public static void Merge(Drop[] all, int n, float most)
        {
            // Only drops in the same corner can meet, so each goes into a square of a grid first.
            if (_next.Length < all.Length) _next = new int[all.Length]; Array.Clear(_first, 0, _first.Length); float per = 1 / (most * 1.1f); int Square(float x) => Mathf.FloorToInt(x * per); // 1.1: the farthest that two can be apart is 1.3 * sqrt(0.7) of the largest
            for (int i = 0; i < n; i++) { int at = (Square(all[i].At.x) & Grid - 1) + (Square(all[i].At.y) & Grid - 1) * Grid; _next[i] = _first[at]; _first[at] = i + 1; }
            for (int i = 0; i < n; i++)
            {
                if (all[i].Go.sqrMagnitude < 0.0004f || all[i].Size <= 0) continue; int x = Square(all[i].At.x), y = Square(all[i].At.y);
                for (int c = 0; c < 9; c++) for (int k = _first[(x + c % 3 - 1 & Grid - 1) + (y + c / 3 - 1 & Grid - 1) * Grid] - 1; k >= 0; k = _next[k] - 1)
                {
                    if (k == i || all[k].Size <= 0 || all[k].Size > all[i].Size) continue; float reach = all[i].Size + all[k].Size * 0.3f; if ((all[i].At - all[k].At).sqrMagnitude > reach * reach * 0.7f) continue;
                    float a = all[i].Size, b = all[k].Size; if (b < a * 0.4f && Vector2.Dot(all[k].At - all[i].At, all[i].Go) < 0) continue; all[i].Size = Mathf.Min(most, Mathf.Pow(a * a * a + b * b * b, 1 / 3f)); all[k].Size = 0;
                }
            }
        }
        private static Vector3[] _bulges;
        /// The k-th bulge of a drop, from a small stock of shapes: where it is, in sizes of the drop, and z: how large it is.
        public Vector3 Bulge(int k)
        {
            if (_bulges == null) { _bulges = new Vector3[64 * 8]; for (int i = 0; i < _bulges.Length; i++) { float s = (i / 8 + 0.5f) * 1.5625f; int j = i % 8; float a = s * 7.3f + j * 2.4f, far = j == 0 ? 0 : 0.40f + 0.32f * Mathf.Abs(Mathf.Sin(s * 3.1f + j * 5.7f)); _bulges[i] = new Vector3(Mathf.Cos(a) * far, Mathf.Sin(a) * far, j == 0 ? 0.95f : 0.50f + 0.30f * Mathf.Abs(Mathf.Sin(s * 1.7f + j * 3.3f))); } }
            return _bulges[((int)(Seed * 0.64f) & 63) * 8 + k];
        }
    }
}
