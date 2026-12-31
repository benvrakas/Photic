using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Switches off the parts of the game's own lighting that traced light takes over, so that nothing fake lies on top of it or below it.
    /// Handled elsewhere: even light, painted shadows and fixed images of the surroundings (Ambient), screen space reflections and corner
    /// darkening (Lens), the water (WaterFog).
    public static class Replaced
    {
        // ---- Light painted into textures ----
        // About 100 materials, most of them for bases, wrecks and the Aurora, keep a picture of the light their lamps once gave in the glow
        // texture's alpha. The game adds that to what glows. Creatures and plants use the same value for a real glow in their own colour (some have no other), so theirs stays and lights its surroundings.
        private struct Painted { public Material On; public float Day, Night; }
        private static readonly Dictionary<int, Painted> _painted = new Dictionary<int, Painted>();
        private static readonly Dictionary<string, Vector2> _known = new Dictionary<string, Vector2>(); // by name: a copy made while it is off would have lost it
        private static readonly int Lm = Shader.PropertyToID("_EmissionLM"), LmNight = Shader.PropertyToID("_EmissionLMNight");
        private static bool _traced;
        /// Tests only: leaves the game's own version on, to compare.
        public static bool KeepPainted { get => _keepPainted; set { _keepPainted = value; Apply(); } }
        public static bool KeepLamps, KeepShadows;
        private static bool _keepPainted;
        public static int PaintedCount => _painted.Count;

        internal static void Set(bool traced) { if (traced == _traced) return; _traced = traced; Apply(); }

        // What kind of thing it is, by the folder of the prefab it came from. A plant in a planter has a prefab of its own, so it does not count as part of the base.
        private static readonly string[] Alive = { "/Creatures/", "/Doodads/Coral_reef", "/Doodads/Land/", "/Doodads/Lava/", "/Doodads/Lost_river/", "/Doodads/Geometry/", "/Eggs/", "/Food/", "/Natural/", "/Seeds/" };
        private static readonly Dictionary<string, bool> _alive = new Dictionary<string, bool>(); private static readonly HashSet<int> _own = new HashSet<int>();
        internal static bool IsCreature(Renderer r) => r.GetComponentInParent<Creature>() != null || r.GetComponentInParent<VFXSchoolFish>() != null;
        internal static bool IsAlive(Renderer r)
        {
            return IsCreature(r) || Grown(r.transform);
        }
        internal static bool Grown(Transform from)
        {
            PrefabIdentifier id = null; for (var t = from; t != null && id == null; t = t.parent) id = t.GetComponent<PrefabIdentifier>(); if (id == null || string.IsNullOrEmpty(id.ClassId)) return false; if (_alive.TryGetValue(id.ClassId, out bool known)) return known;
            return _alive[id.ClassId] = UWE.PrefabDatabase.TryGetPrefabFilename(id.ClassId, out string file) && file != null && System.Array.Exists(Alive, a => file.IndexOf(a, System.StringComparison.OrdinalIgnoreCase) >= 0);
        }
        /// How strongly a creature or plant glows in its own colour, by day and at night. Zero for painted light.
        internal static Vector2 OwnColour(Material m) => m.HasProperty(Lm) && _own.Contains(m.GetInstanceID()) && m.IsKeywordEnabled("MARMO_EMISSION") ? new Vector2(m.GetFloat(Lm), m.HasProperty(LmNight) ? m.GetFloat(LmNight) : m.GetFloat(Lm)) : Vector2.zero;

        /// Called once for every material the ray tracer meets.
        internal static void Found(Material m, bool alive)
        {
            if (alive) { if (_own.Count > 5000) _own.Clear(); _own.Add(m.GetInstanceID()); return; }
            int id = m.GetInstanceID(); if (_painted.ContainsKey(id) || !m.HasProperty(Lm)) return;
            var v = new Vector2(m.GetFloat(Lm), m.HasProperty(LmNight) ? m.GetFloat(LmNight) : 0); string name = m.name.Replace(" (Instance)", "");
            if (v != Vector2.zero) _known[name] = v; else if (!_known.TryGetValue(name, out v)) return;
            _painted[id] = new Painted { On = m, Day = v.x, Night = v.y }; Put(_painted[id]);
        }
        private static void Put(Painted p)
        {
            bool on = !_traced || _keepPainted;
            p.On.SetFloat(Lm, on ? p.Day : 0); if (p.On.HasProperty(LmNight)) p.On.SetFloat(LmNight, on ? p.Night : 0);
        }
        private static readonly List<int> _gone = new List<int>();
        private static void Apply()
        {
            _gone.Clear(); foreach (var p in _painted) if (p.Value.On == null) _gone.Add(p.Key); else Put(p.Value);
            foreach (int id in _gone) _painted.Remove(id);
        }

        // ---- Lamps and shadow maps, while path tracing ----
        // The whole picture is replaced after the game has added its lamps, so those are drawn for nothing. Only solid things are meant: see-through
        // ones are drawn later and still use the game's lamps, so the lamps stay on.
        private static Shader _none, _theirs; private static BuiltinShaderMode _mode; private static bool _off;
        /// Whether the game's deferred lamps are left out of the picture now.
        public static bool LampsOff => _off;
        private struct Shadow { public Light On; public LightShadows Was; }
        private static readonly List<Shadow> _shadows = new List<Shadow>(); private static Camera _camera; private static bool _listening;

        /// Just before the player's camera draws. "replaced": this frame's picture will be replaced by ours.
        internal static void Lamps(Camera cam, bool replaced, List<Light> withShadows, bool keepSun)
        {
            Drawn(_camera); Glossy.Set(replaced); bool wanted = replaced; replaced &= !KeepLamps;
            if (replaced != _off)
            {
                _off = replaced;
                if (replaced)
                {
                    if (_none == null) _none = Plugin.Shader<Shader>("NoLamps.shader");
                    _mode = GraphicsSettings.GetShaderMode(BuiltinShaderType.DeferredShading); _theirs = GraphicsSettings.GetCustomShader(BuiltinShaderType.DeferredShading);
                    GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _none); GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, BuiltinShaderMode.UseCustom);
                }
                else { GraphicsSettings.SetCustomShader(BuiltinShaderType.DeferredShading, _theirs); GraphicsSettings.SetShaderMode(BuiltinShaderType.DeferredShading, _mode); }
            }
            if (!wanted || KeepShadows) return;
            if (!_listening) { _listening = true; Camera.onPostRender += Drawn; }
            _camera = cam;
            foreach (var l in withShadows)
            {
                if (l == null || !l.isActiveAndEnabled || (keepSun && l.type == LightType.Directional)) continue;
                var was = l.shadows; if (was == LightShadows.None) continue;
                _shadows.Add(new Shadow { On = l, Was = was }); l.shadows = LightShadows.None;
            }
        }
        // Put back at once: the game reads and changes these too.
        private static void Drawn(Camera cam)
        {
            if (cam == null || cam != _camera) return;
            foreach (var s in _shadows) if (s.On != null) s.On.shadows = s.Was;
            _shadows.Clear(); _camera = null;
        }
        public static string LampState => $"deferred lamps {(_off ? "off" : "on")}, game shader {(_theirs != null ? _theirs.name : GraphicsSettings.GetCustomShader(BuiltinShaderType.DeferredShading)?.name)}";
    }
}
