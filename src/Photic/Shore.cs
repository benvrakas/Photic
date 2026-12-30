using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace Photic
{
    /// Where something solid that stands still meets the water: rocks, beaches, bases, the Aurora. A map of 96 m around the player that says how high the ground is at every place, compared
    /// with the still sea. It is asked for with a few hundred of the game's own collision rays per frame, and fills up within a second. Waves that reach the ground make foam there (Wakes.compute).
    public static class Shore
    {
        private const int N = 128, PerFrame = 256; private const float Metre = 0.75f, Deepest = 4, Highest = 4;
        private static Texture2D _map; private static readonly float[] _high = new float[N * N]; private static readonly Vector2Int[] _whose = new Vector2Int[N * N]; private static int _next; private static readonly List<Vector2Int> _ask = new List<Vector2Int>(); private static NativeArray<RaycastCommand> _rays; private static NativeArray<RaycastHit> _hits;
        public static Texture Map => _map; public static float WorstMs { get; private set; }
        private static bool _whole; private static Vector2Int _mid;
        /// 1 / metres of the map, strength.
        internal static Vector4 Place;
        /// Share of the map that is known, and how much of it lies near the surface; for tests.
        public static (float Known, float Near) Filled(Vector3 eye)
        {
            int known = 0, near = 0; var mid = Cell(eye); for (int i = 0; i < N * N; i++) if (Inside(_whose[i], mid)) { known++; if (Mathf.Abs(_high[i]) < 1) near++; } return (known / (float)(N * N), near / (float)(N * N));
        }
        private static Vector2Int Cell(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / Metre), Mathf.FloorToInt(p.z / Metre));
        private static bool Inside(Vector2Int c, Vector2Int mid) => c.x >= mid.x - N / 2 && c.x < mid.x + N / 2 && c.y >= mid.y - N / 2 && c.y < mid.y + N / 2;
        private static int At(Vector2Int c) => (c.x & (N - 1)) + (c.y & (N - 1)) * N;

        internal static void Update(Vector3 eye, float level)
        {
            if (_map == null)
            {
                _map = new Texture2D(N, N, TextureFormat.RFloat, false, true) { name = "Photic shore", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
                for (int i = 0; i < N * N; i++) { _high[i] = -Deepest; _whose[i] = new Vector2Int(int.MinValue, 0); } _map.SetPixelData(_high, 0); _map.Apply(false);
                _rays = new NativeArray<RaycastCommand>(PerFrame * 3, Allocator.Persistent); _hits = new NativeArray<RaycastHit>(PerFrame * 3, Allocator.Persistent);
            }
            Place = new Vector4(1 / (N * Metre), Settings.ShoreFoam, 0, 0); if (Settings.ShoreFoam <= 0) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); var mid = Cell(eye); _ask.Clear(); bool still = _whole && mid == _mid; _mid = mid; _whole = true; int first = still ? PerFrame / 4 : N * N;
            // New places first, then the others again, because the world loads bit by bit and people build.
            for (int k = 0; k < first; k++)
            {
                if (_ask.Count >= PerFrame) { _whole = false; break; }
                int i = (_next + k) & (N * N - 1), x = i & (N - 1), y = i / N; var corner = new Vector2Int(mid.x - N / 2, mid.y - N / 2); var c = new Vector2Int(corner.x + ((x - corner.x) & (N - 1)), corner.y + ((y - corner.y) & (N - 1)));
                if (_whose[i] == c && k >= PerFrame / 4) continue; _ask.Add(c); if (k < PerFrame / 4 && _whose[i] == c) continue; if (_whose[i] != c) { _whose[i] = c; _high[i] = -Deepest; }
            }
            _next = (_next + PerFrame / 4) & (N * N - 1); int mask = 1 << LayerID.Default | 1 << LayerID.TerrainCollider;
            int count = _ask.Count; bool changed = false; for (int n = 0; n < count; n++)
            {
                bool real = n < _ask.Count; float x = real ? (_ask[n].x + 0.5f) * Metre : 0, z = real ? (_ask[n].y + 0.5f) * Metre : 0, far = real ? 1 : 0;
                _rays[n * 3] = new RaycastCommand(new Vector3(x, level + 25, z), Vector3.down, (25 + Deepest) * far, mask);     // from high up
                _rays[n * 3 + 1] = new RaycastCommand(new Vector3(x, level + 0.05f, z), Vector3.up, 25 * far, mask);            // is it only a roof over the water? From inside a rock this finds nothing
                _rays[n * 3 + 2] = new RaycastCommand(new Vector3(x, level + 0.05f, z), Vector3.down, Deepest * far, mask);     // and what is below the roof
            }
            bool was = Physics.queriesHitTriggers; Physics.queriesHitTriggers = false; if (count > 0) RaycastCommand.ScheduleBatch(_rays.GetSubArray(0, count * 3), _hits.GetSubArray(0, count * 3), 16).Complete(); Physics.queriesHitTriggers = was;
            for (int n = 0; n < _ask.Count; n++)
            {
                float high = Still(_hits[n * 3]) ? _hits[n * 3].point.y - level : -Deepest; if (high > 0.1f && Still(_hits[n * 3 + 1])) high = Still(_hits[n * 3 + 2]) ? _hits[n * 3 + 2].point.y - level : -Deepest;
                int at = At(_ask[n]); high = Mathf.Clamp(high, -Deepest, Highest); if (Mathf.Abs(_high[at] - high) > 0.005f || !still) changed = true; _high[at] = high;
            }
            if (changed) { _map.SetPixelData(_high, 0); _map.Apply(false); } WorstMs = Mathf.Max(WorstMs * 0.995f, (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        }
        private static bool Still(RaycastHit h) { var c = h.collider; if (c == null) return false; var body = c.attachedRigidbody; return body == null || body.isKinematic; }
    }
}
