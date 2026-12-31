using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Photic
{
    /// Where something upright that stands still passes through the water: walls of bases, their legs, foundations, wrecks. Shore feels for the ground from above, which misses these: a room only looks like a roof there,
    /// and thin things fall between its rays. Here the game is asked for everything solid that crosses the still level, and the outline of each thing at that level is felt out once with level rays, a few each frame.
    /// The map says for every place where the nearest outline is; Wakes.compute makes foam there.
    public static class Waterline
    {
        private const int N = 256, Reaches = 6; private const float Metre = 0.375f, Reach = 2.2f, Half = 45, Budget = 0.15f;
        private class Thing { public Collider C; public Base Home; public bool Skip, Cut, Done; public int Next; public Vector2 Eye; public Vector3 At; public Quaternion Turn; public Bounds Box; public List<Vector2> Now = new List<Vector2>(), New = new List<Vector2>(); }
        private static readonly Dictionary<Collider, Thing> _things = new Dictionary<Collider, Thing>(); private static readonly List<Collider> _gone = new List<Collider>(); private static readonly Collider[] _found = new Collider[2048]; private static readonly HashSet<Collider> _here = new HashSet<Collider>();
        private static Texture2D _map; private static readonly Color32[] _drawn = new Color32[N * N]; private static readonly float[] _best = new float[N * N]; private static Vector2[] _points = new Vector2[4096];
        private static Task _drawing; private static bool _changed; private static float _looked = -9; private static Vector2 _middle; private static Thing _at;
        public static Texture Map => _map; public static float Ms { get; private set; }
        /// 1 / metres of the map, whether there is anything, how far it looks, how far its points lie apart.
        internal static Vector4 Place;
        /// What was found, for tests.
        public static string State
        {
            get { int all = 0, waits = 0, points = 0; foreach (var t in _things.Values) if (!t.Skip) { all++; if (!t.Done) waits++; points += t.Now.Count; } return $"{all} things in the waterline, {waits} not felt out yet, {points} points"; }
        }

        /// How many points of outlines lie between two distances from a place, for tests.
        public static int Between(Vector3 at, float from, float to) { int n = 0; foreach (var t in _things.Values) foreach (var p in t.Now) { float d = Vector2.Distance(p, new Vector2(at.x, at.z)); if (d >= from && d < to) n++; } return n; }

        internal static void Update(Vector3 eye, float level)
        {
            if (_map == null) { _map = new Texture2D(N, N, TextureFormat.RGBA32, false, true) { name = "Photic waterline", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; Draw(0); _map.SetPixels32(_drawn); _map.Apply(false); }
            bool on = Settings.ShoreFoam > 0; Place = new Vector4(1 / (N * Metre), on ? 1 : 0, Reach, Metre); if (!on) return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); float Spent() => (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            var at = new Vector2(eye.x, eye.z); if (Time.unscaledTime - _looked > 0.5f) { _looked = Time.unscaledTime; Look(eye, level, at); }
            else while (Spent() < Budget && (_at != null || Pick(at))) if (Feel(_at, level)) { _at.Done = true; _at = null; _changed = true; }
            if (_drawing != null && _drawing.IsCompleted) { _drawing = null; _map.SetPixels32(_drawn); _map.Apply(false); }
            else if (_drawing == null && (_changed || (at - _middle).sqrMagnitude > 9))
            {
                _changed = false; _middle = at; int n = 0;
                foreach (var t in _things.Values) foreach (var p in t.Now) { if (Mathf.Abs(p.x - at.x) > Half || Mathf.Abs(p.y - at.y) > Half) continue; if (n == _points.Length) Array.Resize(ref _points, n * 2); _points[n++] = p; }
                _drawing = Task.Run(() => Draw(n));
            }
            Ms = Spent();
        }
        // Everything that crosses the still level now. New things wait to be felt out; what has moved too, and what is too large for the map once the player has moved on.
        private static void Look(Vector3 eye, float level, Vector2 at)
        {
            int n = Physics.OverlapBoxNonAlloc(new Vector3(eye.x, level, eye.z), new Vector3(Half, 0.05f, Half), _found, Quaternion.identity, 1 << LayerID.Default, QueryTriggerInteraction.Ignore); _here.Clear();
            for (int i = 0; i < n; i++)
            {
                var c = _found[i]; _here.Add(c); var way = c.transform;
                if (!_things.TryGetValue(c, out var t)) { _things[c] = t = new Thing { C = c, Skip = !Still(c), Home = c.GetComponentInParent<Base>(), At = way.position, Turn = way.rotation, Box = c.bounds }; continue; }
                if (t.Skip || !t.Done) continue; if ((way.position - t.At).sqrMagnitude > 1e-4f || Quaternion.Angle(way.rotation, t.Turn) > 0.5f || (c.bounds.size - t.Box.size).sqrMagnitude > 1e-4f || t.Cut && (at - t.Eye).sqrMagnitude > 25) { t.Done = false; t.At = way.position; t.Turn = way.rotation; t.Box = c.bounds; }
            }
            _gone.Clear(); foreach (var c in _things.Keys) if (!_here.Contains(c)) _gone.Add(c); foreach (var c in _gone) { if (_things[c].Now.Count > 0) _changed = true; if (_at == _things[c]) _at = null; _things.Remove(c); }
        }
        // Whatever swims or drives makes its own white water (Wakes).
        private static bool Still(Collider c)
        {
            var body = c.attachedRigidbody; if (body != null && (!body.isKinematic || body.GetComponent<WorldForces>() != null)) return false; return c.GetComponentInParent<Creature>() == null && c.GetComponentInParent<Player>() == null;
        }
        private static bool Pick(Vector2 eye)
        {
            float best = float.MaxValue; foreach (var t in _things.Values) if (!t.Skip && !t.Done && t.C != null) { float far = (new Vector2(t.Box.center.x, t.Box.center.z) - eye).sqrMagnitude + (t.Now.Count > 0 ? 1e6f : 0); if (far < best) { best = far; _at = t; } }
            if (_at == null) return false; _at.Next = 0; _at.New.Clear(); _at.Eye = eye; return true;
        }
        // One level ray through the thing: along x or z, from one side or the other. True when that was the last.
        private static bool Feel(Thing t, float level)
        {
            if (t.C == null || !t.C.enabled) { t.Now.Clear(); return true; }
            Vector3 lo = t.Box.min, hi = t.Box.max; float x0 = Mathf.Max(lo.x, t.Eye.x - Half), x1 = Mathf.Min(hi.x, t.Eye.x + Half), z0 = Mathf.Max(lo.z, t.Eye.y - Half), z1 = Mathf.Min(hi.z, t.Eye.y + Half); t.Cut = x0 > lo.x || x1 < hi.x || z0 > lo.z || z1 < hi.z;
            float step = Mathf.Clamp(Mathf.Min(hi.x - lo.x, hi.z - lo.z) / 3, 0.08f, 0.3f); int nx = x1 > x0 ? Mathf.CeilToInt((x1 - x0) / step) : 0, nz = z1 > z0 ? Mathf.CeilToInt((z1 - z0) / step) : 0, k = t.Next++;
            if (nx > 0 && nz > 0 && k < 2 * (nx + nz))
            {
                bool alongZ = k < 2 * nx, back = (k & 1) == 1; int i = (alongZ ? k : k - 2 * nx) / 2; float side = alongZ ? x0 + (i + 0.5f) * (x1 - x0) / nx : z0 + (i + 0.5f) * (z1 - z0) / nz, from = (alongZ ? z0 : x0) - 0.1f, to = (alongZ ? z1 : x1) + 0.1f;
                var way = (alongZ ? Vector3.forward : Vector3.right) * (back ? -1 : 1); var p = alongZ ? new Vector3(side, level, back ? to : from) : new Vector3(back ? to : from, level, side); float left = to - from; bool hollow = t.C is MeshCollider m && !m.convex;
                for (int h = 0; h < 8 && left > 0; h++)
                {
                    if (!t.C.Raycast(new Ray(p, way), out var hit, left)) break; if (Wet(t, hit)) t.New.Add(new Vector2(hit.point.x, hit.point.z)); if (!hollow) break; p = hit.point + way * 0.1f; left -= hit.distance + 0.1f;
                }
                return false;
            }
            var was = t.Now; t.Now = t.New; t.New = was; return true;
        }
        // Is there open water in front? Not inside another solid thing, and not in a room. Cells of a base are wider than its rooms, and a tube may pass above open water, so what counts is whether the base stands around the place.
        private static bool Wet(Thing t, RaycastHit hit)
        {
            var n = hit.normal; n.y = 0; if (n.sqrMagnitude < 0.01f) return false; var p = hit.point + n.normalized * 0.25f; if (Physics.CheckSphere(p, 0.08f, 1 << LayerID.Default, QueryTriggerInteraction.Ignore)) return false;
            if (t.Home == null || t.Home.GetCell(t.Home.WorldToGrid(p)) == Base.CellType.Empty) return true;
            int free = 0; for (int i = 0; i < 8; i++) if (!Physics.Raycast(p, Quaternion.Euler(0, i * 45, 0) * Vector3.forward, out var wall, 12, 1 << LayerID.Default, QueryTriggerInteraction.Ignore) || !wall.collider.transform.IsChildOf(t.Home.transform)) free++; return free > 2; // a long corridor is open to two sides
        }
        // On another thread. For every place the way to the nearest point (r, g) and how far that is (b), in shares of Reach.
        private static void Draw(int n)
        {
            for (int i = 0; i < N * N; i++) { _best[i] = Reach * Reach; _drawn[i] = new Color32(128, 128, 255, 255); }
            for (int k = 0; k < n; k++)
            {
                var p = _points[k]; int cx = Mathf.FloorToInt(p.x / Metre), cz = Mathf.FloorToInt(p.y / Metre);
                for (int z = cz - Reaches; z <= cz + Reaches; z++) for (int x = cx - Reaches; x <= cx + Reaches; x++)
                {
                    float dx = p.x - (x + 0.5f) * Metre, dz = p.y - (z + 0.5f) * Metre, d = dx * dx + dz * dz; int at = (x & (N - 1)) + (z & (N - 1)) * N; if (d >= _best[at]) continue; _best[at] = d;
                    _drawn[at] = new Color32((byte)((dx / Reach * 0.5f + 0.5f) * 255 + 0.5f), (byte)((dz / Reach * 0.5f + 0.5f) * 255 + 0.5f), (byte)(Mathf.Sqrt(d) / Reach * 255 + 0.5f), 255);
                }
            }
        }
    }
}
