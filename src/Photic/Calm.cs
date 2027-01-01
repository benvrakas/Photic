using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Where the sea reaches into caves and under wide roofs it lies calm: small ripples instead of wind waves, no white caps, no surf. TRIAL(T-135), decided by the test "pools".
    /// A map of 128 m around the camera holds how enclosed the water is: how many metres one has to go over the water to the open sky, asked of the game's own collision shapes a few places a picture. Walls block the way, so an overhang by the sea stays sea.
    /// Sea.hlsl uses it wherever it is asked how high the water stands, so waves, floating things, the waterline, the fog and wet surfaces agree.
    public static class Calm
    {
        private const int N = 128, PerCell = 6, Most = 256, Usual = 32; private const float From = 6, Full = 20; // metres of the way to the open sky from which it gets calmer, and where nothing of the waves is left
        private static Texture2D _map; private static readonly float[] _now = new float[N * N], _aim = new float[N * N]; private static readonly Vector2Int[] _whose = new Vector2Int[N * N]; private static readonly byte[] _is = new byte[N * N]; // 1 = under a roof, 2, 4 = a wall towards the next place along x, z, 8 = inside rock
        private static readonly int[] _way = new int[N * N], _line = new int[N * N], _asked = new int[Most]; private static NativeArray<RaycastCommand> _rays; private static NativeArray<RaycastHit> _hits;
        private static int _next, _covered; private static bool _news, _moving;
        public static bool Working { get; private set; }
        public static float Ms { get; private set; }
        public static Texture Map => _map != null ? (Texture)_map : Texture2D.blackTexture;
        internal static Vector4 Place { get; private set; } // camera x and z, 1 / metres of the map, 1 = there is one

        internal static void Nothing() { Working = false; Place = Vector4.zero; Shader.SetGlobalTexture("_Calm", Map); Shader.SetGlobalVector("_CalmAt", Place); }
        /// How enclosed the sea is at a place, 0 to 1; for tests.
        public static float At(Vector3 p) { int x = Mathf.FloorToInt(p.x), z = Mathf.FloorToInt(p.z), i = (z & (N - 1)) * N + (x & (N - 1)); return Working && _whose[i] == new Vector2Int(x, z) ? Mathf.Max(_now[i], 0) : 0; }
        internal static void Tick(Camera cam, float level)
        {
            if (!Settings.PoolsOn.On || cam == null || Mathf.Abs(cam.transform.position.y - level) > 60) { if (Working) Nothing(); return; }
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); var eye = cam.transform.position;
            if (_map == null) { _map = new Texture2D(N, N, TextureFormat.RFloat, false, true) { name = "Photic, how enclosed the sea is", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; _rays = new NativeArray<RaycastCommand>(Most * PerCell, Allocator.Persistent); _hits = new NativeArray<RaycastHit>(Most * PerCell, Allocator.Persistent); }
            if (!Working) for (int i = 0; i < _whose.Length; i++) _whose[i] = new Vector2Int(int.MinValue, 0); Working = true;
            var corner = new Vector2Int(Mathf.FloorToInt(eye.x) - N / 2, Mathf.FloorToInt(eye.z) - N / 2); int n = 0, mask = 1 << LayerID.Default | 1 << LayerID.TerrainCollider; float low = level + 0.3f, top = level + 300;
            Vector2Int Cell(int i) { int x = i & (N - 1), y = i / N; return new Vector2Int(corner.x + ((x - corner.x) & (N - 1)), corner.y + ((y - corner.y) & (N - 1))); }
            void Ask(int i, Vector2Int c)
            {
                var p = new Vector3(c.x + 0.5f, low, c.y + 0.5f); int k = n * PerCell; _asked[n++] = i; _whose[i] = c;
                _rays[k] = new RaycastCommand(new Vector3(p.x, top, p.z), Vector3.down, top - level - 0.7f, mask); _rays[k + 1] = new RaycastCommand(p, Vector3.up, 250, mask);
                _rays[k + 2] = new RaycastCommand(p, Vector3.right, 1, mask); _rays[k + 3] = new RaycastCommand(p + Vector3.right, Vector3.left, 1, mask); _rays[k + 4] = new RaycastCommand(p, Vector3.forward, 1, mask); _rays[k + 5] = new RaycastCommand(p + Vector3.forward, Vector3.back, 1, mask); // both ways: a ray only meets the front of a face
            }
            for (int k = 0; k < N * N && n < Most; k++) { int i = k * 129 & (N * N - 1); var c = Cell(i); if (_whose[i] == c) continue; _now[i] = -1; Ask(i, c); }
            while (n < Usual) { _next = (_next + 129) & (N * N - 1); Ask(_next, Cell(_next)); }
            bool was = Physics.queriesHitTriggers; Physics.queriesHitTriggers = false; RaycastCommand.ScheduleBatch(_rays.GetSubArray(0, n * PerCell), _hits.GetSubArray(0, n * PerCell), 32).Complete(); Physics.queriesHitTriggers = was;
            bool Met(int k) { var c = _hits[k].collider; return c != null && !Roofs.Moves(c); }
            for (int j = 0; j < n; j++)
            {
                int i = _asked[j], k = j * PerCell; byte now = 0; bool over = Met(k + 1); if (over || Met(k)) { now = 1; if (!over) now |= 8; } // the ceiling alone counts too: the top of a mountain may have no collision shape yet, and a ray from above goes through the ceiling's back
                if (Met(k + 2) || Met(k + 3)) now |= 2; if (Met(k + 4) || Met(k + 5)) now |= 4;
                if (now != _is[i] || _now[i] < 0) { _covered += (now & 1) - (_is[i] & 1); _is[i] = now; _news = true; }
            }
            if (_news && Time.frameCount % 12 == 0) { _news = false; Spread(corner); _moving = true; }
            if (_moving)
            {
                _moving = false; float step = Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 0.7f; for (int i = 0; i < _now.Length; i++) { float a = _aim[i], b = _now[i]; if (a == b) continue; if (b < 0) _now[i] = a; else { _now[i] = Mathf.MoveTowards(b, a, step); _moving = true; } }
                _map.SetPixelData(_now, 0); _map.Apply(false);
            }
            Place = new Vector4(eye.x, eye.z, 1f / N, _covered > 0 ? 1 : 0); Shader.SetGlobalTexture("_Calm", _map); Shader.SetGlobalVector("_CalmAt", Place);
            Ms = Mathf.Max(Ms * 0.99f, (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        }
        // From every place under the open sky over the water, step by step, until no new place is reached.
        private static void Spread(Vector2Int corner)
        {
            int At(int x, int z) => ((corner.y + z) & (N - 1)) * N + ((corner.x + x) & (N - 1)); int head = 0, tail = 0; const int never = 1 << 20;
            for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) { int i = At(x, z); bool open = (_is[i] & 1) == 0; _way[i] = open ? 0 : never; if (open) _line[tail++] = z * N + x; }
            void Go(int to, int far, int x, int z) { if (_way[to] <= far || (_is[to] & 8) != 0) return; _way[to] = far; _line[tail++] = z * N + x; }
            while (head < tail)
            {
                int c = _line[head++], x = c & (N - 1), z = c / N, i = At(x, z), far = _way[i] + 1; if (x < N - 1 && (_is[i] & 2) == 0) Go(At(x + 1, z), far, x + 1, z); if (z < N - 1 && (_is[i] & 4) == 0) Go(At(x, z + 1), far, x, z + 1);
                if (x > 0 && (_is[At(x - 1, z)] & 2) == 0) Go(At(x - 1, z), far, x - 1, z); if (z > 0 && (_is[At(x, z - 1)] & 4) == 0) Go(At(x, z - 1), far, x, z - 1);
            }
            // The steps go along x and z only, so a slanting way counts as longer than it is.
            for (int i = 0; i < _aim.Length; i++) _aim[i] = (_is[i] & 8) != 0 ? -1 : Mathf.SmoothStep(0, 1, (_way[i] * 0.85f - From) / (Full - From));
            // Rock takes the calm of the roughest water beside it, or the water along a shore would get calmer from the blending of the map.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) { int i = At(x, z); if (_aim[i] >= 0) { _line[i] = -1; continue; } float least = 2; for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) { int u = x + dx, v = z + dz; if (u < 0 || v < 0 || u >= N || v >= N) continue; float a = _aim[At(u, v)]; if (a >= 0 && a < least) least = a; } _line[i] = least > 1.5f ? -1 : (int)(least * 1000); }
                for (int i = 0; i < _aim.Length; i++) if (_line[i] >= 0) _aim[i] = _line[i] / 1000f;
            }
            for (int i = 0; i < _aim.Length; i++) if (_aim[i] < 0) _aim[i] = 0;
        }
    }
}
