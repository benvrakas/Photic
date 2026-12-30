using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The glowing maps of the scanner room and the Seaglide, and the picture a Cyclops shows of itself on its bridge. The game draws them see-through, so rays never meet them and they lit nothing.
    /// Their light comes from here: from points on the map's own surface, spread over all of it, so that no orb shows in the middle.
    public static unsafe class Holograms
    {
        private const float Farthest = 60, Every = 0.4f; private const int Kept = 240, Parts = 3;
        private class Map
        {
            public MiniWorld Of; public CyclopsHolographicHUD Ship; public float Next; public float Area, Radius; public Color Color; public string Said = "";
            public readonly List<FishSchools.Spot> Spots = new List<FishSchools.Spot>(); // places measured from the map's middle, light = share of the whole
        }
        private static readonly List<Map> _maps = new List<Map>(); private static readonly Dictionary<int, Vector3[]> _shapes = new Dictionary<int, Vector3[]>();
        private static readonly List<Vector3> _read = new List<Vector3>(), _at = new List<Vector3>(); private static readonly List<Vector3>[] _cells = new List<Vector3>[Parts * Parts];
        private static readonly int ColorId = Shader.PropertyToID("_Color"), FadeId = Shader.PropertyToID("_FadeRadius");
        /// For logs and tests.
        public static string State { get { string s = $"{_maps.Count} maps"; foreach (var m in _maps) if (m.Of != null || m.Ship != null) s += "; " + m.Said; return s; } }

        internal static void Init(Harmony h) { h.Patch(AccessTools.Method(typeof(MiniWorld), "Start"), postfix: new HarmonyMethod(typeof(Holograms), nameof(Started))); h.Patch(AccessTools.Method(typeof(CyclopsHolographicHUD), "Start"), postfix: new HarmonyMethod(typeof(Holograms), nameof(Boarded))); }
        private static void Started(MiniWorld __instance) { Clean(); _maps.Add(new Map { Of = __instance }); }
        private static void Boarded(CyclopsHolographicHUD __instance) { Clean(); _maps.Add(new Map { Ship = __instance }); }
        private static void Clean() => _maps.RemoveAll(m => m.Of == null && m.Ship == null);

        /// Adds the light of all maps near the camera to the list.
        internal static void Add(FishSchools.Spot* to, int most, Vector3 eye, ref int count)
        {
            float strength = Settings.GlowHologram; if (strength <= 0) return;
            foreach (var m in _maps)
            {
                Component w = m.Of != null ? (Component)m.Of : m.Ship; if (w == null || !w.gameObject.activeInHierarchy || m.Of != null && m.Of.materialInstance == null) continue; var middle = w.transform.position; if ((middle - eye).sqrMagnitude > Farthest * Farthest) continue;
                if (Time.unscaledTime >= m.Next || Time.unscaledTime < m.Next - 2 * Every) { m.Next = Time.unscaledTime + Every; if (m.Of != null) Measure(m, middle); else Look(m, middle); }
                if (m.Spots.Count == 0) continue;
                // The colour the map has on screen is the light it gives, so without the boost that glowing textures get. It fades out when the map is switched off.
                var c = m.Of != null ? m.Of.materialInstance.GetColor(ColorId) : m.Color; var light = (Vector3)(Vector4)c.linear * (Mathf.Clamp01(c.a) * strength * 2 * m.Area / Settings.NormalGlow); // to both sides
                if (Mathf.Max(light.x, light.y, light.z) <= 0) continue;
                foreach (var s in m.Spots)
                {
                    if (count >= most) return; var o = s; float share = s.Area; o.At += middle; o.Light = light * share; o.Area = 2 * m.Area * share;
                    var p = &o.P0; for (int k = 0; k < 8; k++) { p[k].At += middle; p[k].Light = o.Light; }
                    to[count++] = o;
                }
            }
        }

        // Where the map's surface is, inside the circle that the game shows of it.
        private static void Measure(Map m, Vector3 middle)
        {
            m.Spots.Clear(); _at.Clear(); var holder = m.Of.hologramHolder; if (holder == null) return; float r = m.Radius = m.Of.materialInstance.GetFloat(FadeId); int blind = 0, parts = 0;
            foreach (var f in holder.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = f.sharedMesh; var on = f.GetComponent<MeshRenderer>(); if (mesh == null || on == null || !on.enabled) continue; if (on.bounds.SqrDistance(middle) > r * r) continue; parts++;
                if (!_shapes.TryGetValue(mesh.GetInstanceID(), out var at))
                {
                    if (_shapes.Count > 300) _shapes.Clear();
                    if (mesh.isReadable) { mesh.GetVertices(_read); int n = Mathf.Min(Kept, _read.Count); at = new Vector3[n]; for (int i = 0; i < n; i++) at[i] = _read[(int)((long)i * _read.Count / n)]; _read.Clear(); }
                    else { var b = mesh.bounds; at = new Vector3[64]; for (int i = 0; i < 64; i++) at[i] = b.center + new Vector3(((i & 7) + 0.5f) / 4 - 1, 0, ((i >> 3) + 0.5f) / 4 - 1) * b.extents.x; }
                    _shapes[mesh.GetInstanceID()] = at;
                }
                if (!mesh.isReadable) blind++;
                var place = f.transform.localToWorldMatrix; foreach (var v in at) { var p = place.MultiplyPoint3x4(v) - middle; if (p.sqrMagnitude < r * r) _at.Add(p); }
            }
            m.Area = Mathf.PI * r * r; m.Said = $"{m.Of.transform.parent?.name}: radius {r:0.00} m, {parts} pieces ({blind} not readable), {_at.Count} points, colour {m.Of.materialInstance.GetColor(ColorId)}, {m.Of.materialInstance.shader.name}";
            if (_at.Count == 0) return; int side = r < 0.6f ? 1 : Parts;
            for (int i = 0; i < side * side; i++) if (_cells[i] == null) _cells[i] = new List<Vector3>(); else _cells[i].Clear();
            foreach (var p in _at) { int x = Mathf.Clamp((int)((p.x / r + 1) * 0.5f * side), 0, side - 1), z = Mathf.Clamp((int)((p.z / r + 1) * 0.5f * side), 0, side - 1); _cells[x * side + z].Add(p); }
            // Every part of the map gives as much light as it covers of the circle, not as many corners as it has.
            float all = 0; for (int i = 0; i < side * side; i++) if (_cells[i].Count > 0) all += Cover(i, side);
            for (int i = 0; i < side * side; i++)
            {
                var c = _cells[i]; int n = c.Count; if (n == 0) continue; var o = new FishSchools.Spot { Area = Cover(i, side) / all }; foreach (var p in c) o.At += p / n;
                float wide = 0; foreach (var p in c) wide += (p - o.At).sqrMagnitude / n; o.Size = Mathf.Max(0.05f, Mathf.Sqrt(wide));
                var at = &o.P0; for (int k = 0; k < 8; k++) at[k].At = c[Mathf.Min(n - 1, (int)((k + 0.5f) / 8 * n))]; m.Spots.Add(o);
            }
        }
        // The ship's hull and rooms are thin shells that only show at their edges, so they give about a third of what a full surface would.
        private static void Look(Map m, Vector3 middle)
        {
            m.Spots.Clear(); _at.Clear(); bool any = false; var all = new Bounds();
            foreach (var r in m.Ship.GetComponentsInChildren<MeshRenderer>())
            {
                var on = r.sharedMaterial; if (!r.enabled || on == null || !on.name.StartsWith("CyclopsMini", System.StringComparison.Ordinal)) continue; if (any) all.Encapsulate(r.bounds); else { all = r.bounds; m.Color = on.GetColor(ColorId); any = true; }
                var b = r.bounds; for (int i = 0; i < 8; i++) _at.Add(b.center + Vector3.Scale(b.extents * 0.6f, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1)) - middle);
            }
            if (!any) return; var size = all.size; m.Area = 0.33f * Mathf.PI / 4 * size.y * Mathf.Max(size.x, size.z) * 1.5f; m.Said = $"Cyclops: {size.ToString("0.00")} m, colour {m.Color}"; int n = _at.Count;
            var o = new FishSchools.Spot { Area = 1 }; foreach (var p in _at) o.At += p / n; float wide = 0; foreach (var p in _at) wide += (p - o.At).sqrMagnitude / n; o.Size = Mathf.Max(0.05f, Mathf.Sqrt(wide));
            var at = &o.P0; for (int k = 0; k < 8; k++) at[k].At = _at[(k * 7 + 3) * n / 64 % n]; m.Spots.Add(o);
        }
        private static float Cover(int i, int side) => side == 1 ? 1 : i == 4 ? 0.14f : i % 2 == 1 ? 0.135f : 0.08f; // of a circle cut into nine: the middle, the sides, the corners
    }
}
