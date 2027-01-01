using System;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace Photic
{
    /// What keeps the rain off: the highest solid thing at every place, 64 m around the player, asked of the game's own collision shapes a few places a picture while it rains or something is wet from rain; and the boxes of vehicles, which move and so are no roofs.
    /// The rock over some caves is there only from below, for the ray that comes from above falls through it; so a second ray looks up from the ground.
    /// Drops in the air (Sea.shader), rings on the water (Sea.hlsl) and wet surfaces (WetHow.hlsl) look it up with Roof.hlsl.
    public static class Roofs
    {
        internal const int N = 128; internal const float Metre = 0.5f; private const int Usual = 128, Most = 1024, Boxes = Wet.Most + 1; // places asked in a picture: usually, and while many are unknown
        private const float Unknown = 1e4f; // counts as covered until it is known
        private static Texture2D _map; private static readonly float[] _tops = new float[N * N]; private static readonly Vector2Int[] _whose = new Vector2Int[N * N]; private static readonly int[] _asked = new int[Most]; private static readonly float[] _found = new float[Most]; private static int _next, _when = -9;
        private static NativeArray<RaycastCommand> _rays; private static NativeArray<RaycastHit> _hits; private static readonly RaycastHit[] _all = new RaycastHit[24];
        private static readonly Matrix4x4[] _into = new Matrix4x4[Boxes]; private static readonly Vector4[] _low = new Vector4[Boxes], _high = new Vector4[Boxes];
        public static bool Known => _when >= Time.frameCount - 1; public static float WorstMs { get; private set; }

        /// Whether rain gets to a place. What is not known yet counts as covered.
        internal static bool Open(Vector3 p)
        {
            if (!Known) return false; var c = new Vector2Int(Mathf.FloorToInt(p.x / Metre), Mathf.FloorToInt(p.z / Metre)); int i = (c.x & N - 1) + (c.y & N - 1) * N; return _whose[i] == c && _tops[i] < p.y;
        }
        internal static void Begin()
        {
            if (_map != null) return; for (int i = 0; i < _tops.Length; i++) { _tops[i] = Unknown; _whose[i] = new Vector2Int(int.MinValue, 0); }
            _map = new Texture2D(N, N, TextureFormat.RFloat, false, true) { name = "Photic roofs", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; _map.SetPixelData(_tops, 0); _map.Apply(false);
            Shader.SetGlobalTexture("_Roofs", _map); Shader.SetGlobalFloat("_RoofsPerMetre", 1 / (N * Metre)); Shader.SetGlobalMatrixArray("_DryInto", _into); Shader.SetGlobalVectorArray("_DryLow", _low); Shader.SetGlobalVectorArray("_DryHigh", _high);
        }
        /// Everybody who needs it calls this in every picture; it works once.
        internal static void Tick(Vector3 eye, float level)
        {
            if (_when == Time.frameCount) return; _when = Time.frameCount; Begin(); long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Wet.Boxes(eye, level, _into, _low, _high); Shader.SetGlobalMatrixArray("_DryInto", _into); Shader.SetGlobalVectorArray("_DryLow", _low); Shader.SetGlobalVectorArray("_DryHigh", _high);
            if (!_rays.IsCreated) { _rays = new NativeArray<RaycastCommand>(Most, Allocator.Persistent); _hits = new NativeArray<RaycastHit>(Most, Allocator.Persistent); }
            var corner = new Vector2Int(Mathf.FloorToInt(eye.x / Metre) - N / 2, Mathf.FloorToInt(eye.z / Metre) - N / 2); float top = Mathf.Max(eye.y + 60, level + 250), deep = top - eye.y + 100; int mask = 1 << LayerID.Default | 1 << LayerID.TerrainCollider, n = 0; // from above the mountains: a ray that starts inside one misses it
            Vector2Int Cell(int i) { int x = i & (N - 1), y = i / N; return new Vector2Int(corner.x + ((x - corner.x) & (N - 1)), corner.y + ((y - corner.y) & (N - 1))); }
            void Ask(int i, Vector2Int c) { _asked[n] = i; _rays[n++] = new RaycastCommand(new Vector3((c.x + 0.5f) * Metre, top, (c.y + 0.5f) * Metre), Vector3.down, deep, mask); }
            // New places first, scattered, so that rain comes back evenly after a jump. Then the others in turn, for what was built or loaded since.
            for (int k = 0; k < N * N; k++) { int i = k * 129 & (N * N - 1); var c = Cell(i); if (_whose[i] == c) continue; _tops[i] = Unknown; if (n < Most) Ask(i, c); }
            while (n < Usual) { _next = (_next + 129) & (N * N - 1); Ask(_next, Cell(_next)); }
            bool was = Physics.queriesHitTriggers; Physics.queriesHitTriggers = false; RaycastCommand.ScheduleBatch(_rays.GetSubArray(0, n), _hits.GetSubArray(0, n), 16).Complete();
            for (int k = 0; k < n; k++)
            {
                int i = _asked[k]; var hit = _hits[k]; float high = hit.collider != null ? hit.point.y : -Unknown;
                if (Moves(hit.collider)) { high = -Unknown; int m = Physics.RaycastNonAlloc(_rays[k].from, Vector3.down, _all, deep, mask); for (int j = 0; j < m; j++) if (!Moves(_all[j].collider)) high = Mathf.Max(high, _all[j].point.y); } // what drives or swims by is no roof, but there may be one below it
                _found[k] = high; _rays[k] = new RaycastCommand(new Vector3(_rays[k].from.x, Mathf.Max(high, level) + 0.3f, _rays[k].from.z), Vector3.up, 200, mask);
            }
            RaycastCommand.ScheduleBatch(_rays.GetSubArray(0, n), _hits.GetSubArray(0, n), 16).Complete(); for (int k = 0; k < n; k++) { int i = _asked[k]; var over = _hits[k]; _tops[i] = over.collider != null && !Moves(over.collider) ? over.point.y : _found[k]; _whose[i] = Cell(i); }
            Physics.queriesHitTriggers = was; _map.SetPixelData(_tops, 0); _map.Apply(false);
            WorstMs = Mathf.Max(WorstMs * 0.995f, (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        }
        internal static bool Moves(Collider c) { var body = c != null ? c.attachedRigidbody : null; return body != null && (!body.isKinematic || body.GetComponent<Vehicle>() != null || body.GetComponent<SubControl>() != null); }
    }
}
