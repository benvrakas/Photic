using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Schools of fish are one shape with all fish on top of each other; the game's shader moves each to a place it reads from a picture on the card.
    /// So the traced scene leaves them out, and their glow comes from here: the places are read back, and groups of fish light the water.
    public unsafe class FishSchools
    {
        // As Spot in plugin.cpp: a patch of glow and eight points it is made of. A normal of zero shines to all sides.
        public struct Point { public Vector3 At, Normal, Light; }
        public struct Spot { public Vector3 At; public float Size; public Vector3 Light, Normal; public float Area; public Point P0, P1, P2, P3, P4, P5, P6, P7; }
        private const int Points = 8, Wide = 160, Rows = 128, MostSpots = 320, LookSize = 32;
        private const float Farthest = 90;

        private class Places { public Vector4[] At = new Vector4[Wide * Rows]; public bool Known, Asked; public float Time; }
        private class Look { public Vector3 Glow; public float Cover; public bool Known; } // average light of the glowing part of a fish's picture, and its share of the picture
        private readonly List<Places> _places = new List<Places>();
        private readonly Dictionary<int, Look> _looks = new Dictionary<int, Look>();
        private readonly NativeArray<Spot> _spots = new NativeArray<Spot>(MostSpots, Allocator.Persistent);
        private readonly List<Vector3> _fish = new List<Vector3>(); private readonly List<Vector3>[] _cells = new List<Vector3>[64];
        private static readonly AccessTools.FieldRef<VFXSchoolFishManager, List<VFXSchoolFish>> Schools = AccessTools.FieldRefAccess<VFXSchoolFishManager, List<VFXSchoolFish>>("schools");
        private static readonly System.Reflection.FieldInfo Textures = AccessTools.Field(typeof(VFXSchoolFishManager), "schoolsTextures");
        private static System.Reflection.FieldInfo _position;
        private VFXSchoolFishManager _of;
        private int _nearby, _placed; public string State => $"{_nearby} schools within {Farthest:0} m, {_placed} of them placed, {Count} patches of light";
        public int Count { get; private set; }

        // Asking a material is slow and its name makes garbage, so that is done once a second.
        private class Tint { public Vector4 Day, Dark; public float Until; }
        private readonly Dictionary<int, Tint> _tints = new Dictionary<int, Tint>();
        private static readonly int GlowDay = Shader.PropertyToID("_GlowStrength"), GlowDark = Shader.PropertyToID("_GlowStrengthNight"), GlowColor = Shader.PropertyToID("_GlowColor");
        private Vector4 TintOf(Material m, float night)
        {
            int id = m.GetInstanceID(); if (!_tints.TryGetValue(id, out var t)) _tints[id] = t = new Tint();
            if (Time.unscaledTime >= t.Until)
            {
                float day = m.GetFloat(GlowDay), dark = m.HasProperty(GlowDark) ? m.GetFloat(GlowDark) : day; var c = (Vector4)m.GetColor(GlowColor).linear * GlowStrengths.Of(m.name.Replace(" (Instance)", ""));
                t.Day = c * day; t.Dark = c * dark; t.Until = Time.unscaledTime + 1;
            }
            return Vector4.Lerp(t.Day, t.Dark, night) * Settings.GlowCreature;
        }
        private int _again;

        internal static bool Is(Renderer r) => r.GetComponent<VFXSchoolFish>() != null;
        internal void Release() { _spots.Dispose(); }

        /// The glow of all schools near the camera, ready for the plugin. Valid until the next call.
        internal Spot* Fill(Vector3 eye, float night, out int count)
        {
            var at = Fish(eye, night, out count); at = (Spot*)_spots.GetUnsafePtr(); Holograms.Add(at, MostSpots, eye, ref count); Gas.Light(at, MostSpots, eye, ref count); return count > 0 ? at : null;
        }
        private Spot* Fish(Vector3 eye, float night, out int count)
        {
            // A fish swims a few centimetres in four pictures: no need to sort them all into groups for each one.
            var m = VFXSchoolFishManager.main;
            if (m != null && _of == m && --_again > 0) { count = Count; return count > 0 ? (Spot*)_spots.GetUnsafePtr() : null; }
            _again = 4; count = 0; Count = 0;
            if (m == null) return null;
            if (_of != m) { _of = m; _places.Clear(); }
            var schools = Schools(m); int near = 0, known = 0; var spots = (Spot*)_spots.GetUnsafePtr();
            for (int i = 0; i < schools.Count; i++)
            {
                var s = schools[i];
                if (s == null || !s.meshRenderer.enabled || !s.gameObject.activeInHierarchy) continue;
                float away = Vector3.Distance(s.transform.position, eye);
                if (away > Farthest) continue;
                near++;
                while (_places.Count <= i / Rows) _places.Add(new Places());
                var places = _places[i / Rows]; Ask(m, i / Rows, places);
                var material = s.meshRenderer.sharedMaterial;
                if (!places.Known || material == null) continue;
                var look = LookOf(material);
                if (!look.Known || look.Cover <= 0) continue;
                if (!Find(s, i, places, out float area)) continue;
                known++;
                var tint = TintOf(material, night);
                // Each fish is a flat card that shines to both sides.
                float lit = area * look.Cover * 2; var light = Vector3.Scale(look.Glow, tint) * lit;
                if (Mathf.Max(light.x, light.y, light.z) <= 0) continue;
                Group(away < 30 ? 2 : 1, light, lit, spots, ref count);
            }
            Count = count; _nearby = near; _placed = known;
            return count > 0 ? spots : null;
        }

        /// For the test: how far the fish of the nearest schools are from where the game has the school, and the same if the rows were upside down.
        public string Audit(Vector3 eye, out bool good)
        {
            string said = ""; int all = 0, right = 0; var m = VFXSchoolFishManager.main;
            for (int i = 0; m != null && i < Schools(m).Count; i++)
            {
                var s = Schools(m)[i];
                if (s == null || !s.isVisible || Vector3.Distance(s.transform.position, eye) > Farthest || i / Rows >= _places.Count || !_places[i / Rows].Known) continue;
                float Off(int row) { var sum = Vector3.zero; for (int k = 0; k < Wide; k++) sum += (Vector3)_places[i / Rows].At[row * Wide + k] / Wide; return Vector3.Distance(sum, s.transform.position); }
                float a = Off(i % Rows), b = Off(Rows - 1 - i % Rows); all++; if (a < 12) right++;
                said += $"; {s.name.Replace("(Clone)", "")} number {i}: {a:0.0} m (mirrored {b:0.0} m)";
            }
            good = all > 0 && right == all; return $"{right} of {all} visible schools in place{said}";
        }

        private void Ask(VFXSchoolFishManager m, int page, Places to)
        {
            if (to.Asked || Time.unscaledTime < to.Time + 0.03f) return;
            var list = (System.Collections.IList)Textures.GetValue(m);
            if (page >= list.Count) return;
            var pair = list[page]; _position = _position ?? AccessTools.Field(pair.GetType(), "positionTexture");
            var texture = (RenderTexture)_position.GetValue(pair);
            if (texture == null || !texture.IsCreated()) return;
            to.Asked = true; to.Time = Time.unscaledTime;
            AsyncGPUReadback.Request(texture, 0, r =>
            {
                to.Asked = false;
                if (r.hasError) return;
                r.GetData<Vector4>().CopyTo(to.At); to.Known = true;
            });
        }

        // Where the fish of one school are, and the area of one of them. The game gives all fish of a school the same size, which depends on its place in the list.
        private bool Find(VFXSchoolFish s, int index, Places places, out float area)
        {
            int row = index % Rows, n = Mathf.Min(Wide, s.meshFilter.sharedMesh.vertexCount / 4); var middle = s.transform.position; _fish.Clear();
            for (int i = 0; i < n; i++)
            {
                Vector3 p = places.At[row * Wide + i];
                if ((p - middle).sqrMagnitude < 40 * 40) _fish.Add(p); // a school that has not moved yet has no places
            }
            var half = s.particleSize * Mathf.Lerp(s.particleRandomScaleMin, s.particleRandomScaleMax, row / (float)Rows);
            area = 4 * half.x * half.y;
            return _fish.Count > 0;
        }

        // Neighbours together, at most parts^3 groups.
        private void Group(int parts, Vector3 light, float lit, Spot* spots, ref int count)
        {
            Vector3 lo = _fish[0], hi = lo;
            foreach (var p in _fish) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            var size = Vector3.Max(hi - lo, Vector3.one * 1e-3f);
            for (int i = 0; i < parts * parts * parts; i++) if (_cells[i] == null) _cells[i] = new List<Vector3>(); else _cells[i].Clear();
            foreach (var p in _fish)
            {
                int C(int k) => Mathf.Min(parts - 1, (int)((p[k] - lo[k]) / size[k] * parts));
                _cells[(C(0) * parts + C(1)) * parts + C(2)].Add(p);
            }
            for (int i = 0; i < parts * parts * parts && count < MostSpots - 64; i++)
            {
                var c = _cells[i]; int n = c.Count;
                if (n == 0) continue;
                var o = new Spot { Light = light * n, Area = lit * n };
                foreach (var p in c) o.At += p / n;
                float wide = 0; foreach (var p in c) wide += (p - o.At).sqrMagnitude / n;
                o.Size = Mathf.Sqrt(wide);
                var at = &o.P0;
                for (int k = 0; k < Points; k++) at[k] = new Point { At = c[Mathf.Min(n - 1, (int)((k + 0.5f) / Points * n))], Light = o.Light };
                spots[count++] = o;
            }
        }

        private Look LookOf(Material m)
        {
            int id = m.GetInstanceID();
            if (_looks.TryGetValue(id, out var look)) return look;
            _looks[id] = look = new Look();
            if (!m.IsKeywordEnabled("MARMO_EMISSION")) { look.Known = true; return look; }
            // Most keep their glow in a picture of its own, some in the green of one that also holds shine and gloss.
            bool packed = m.IsKeywordEnabled("UWE_SIG"); var glow = m.GetTexture(packed ? "_SIGMap" : "_Illum"); var shape = m.GetTexture("_MainTex");
            if (glow == null || shape == null) { look.Known = true; return look; }
            float cut = Mathf.Max(0.05f, m.IsKeywordEnabled("MARMO_ALPHA_CLIP") ? m.GetFloat("_Cutoff") : 0.3f);
            var active = RenderTexture.active; Vector4[] a = null, b = null;
            void Read(Texture from, Action<Vector4[]> to)
            {
                var t = RenderTexture.GetTemporary(LookSize, LookSize, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                UnityEngine.Graphics.Blit(from, t);
                AsyncGPUReadback.Request(t, 0, r =>
                {
                    RenderTexture.ReleaseTemporary(t);
                    if (r.hasError) { _looks.Remove(id); return; }
                    to(r.GetData<Vector4>().ToArray());
                    if (a == null || b == null) return;
                    int lit = 0; var sum = Vector3.zero;
                    for (int i = 0; i < a.Length; i++) if (b[i].w > cut) { var g = packed ? Vector3.one * a[i].y : (Vector3)a[i]; sum += g; lit++; }
                    look.Cover = lit / (float)a.Length; look.Glow = lit > 0 ? sum / lit : Vector3.zero; look.Known = true;
                    Plugin.Log.LogInfo($"fish school {m.name}: glow {look.Glow.x:0.000} {look.Glow.y:0.000} {look.Glow.z:0.000} over {look.Cover:0.00} of the picture");
                });
            }
            Read(glow, v => a = v); Read(shape, v => b = v);
            RenderTexture.active = active; return look;
        }
    }
}
