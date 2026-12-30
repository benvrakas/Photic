using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Turns down the parts of the game's own lighting that traced light replaces. The game keeps them per "sky": an even light, and one
    /// blurry image of the surroundings that everything shiny reflects.
    public static class Ambient
    {
        private static readonly AccessTools.FieldRef<mset.Sky, Vector4> Exposures = AccessTools.FieldRefAccess<mset.Sky, Vector4>("exposures");
        private static readonly AccessTools.FieldRef<mset.Sky, bool> Outdoors = AccessTools.FieldRefAccess<mset.Sky, bool>("outdoors");
        private static float _indoors = 1, _outdoors = 1, _images = 1;

        /// 1 = as the game has it, 0 = none. Outdoors the even light stays, except with path tracing: there it stands in for light scattered by
        /// the water. Images are only changed for solid things; and for glass, which gets a traced reflection of its own (Glass.cs).
        public static void Set(float indoors, float outdoors, float images)
        {
            if (indoors == _indoors && outdoors == _outdoors && images == _images) return;
            _indoors = indoors; _outdoors = outdoors; _images = images; _again = true;
        }
        private static bool _again; private static readonly List<SkyApplier> _seen = new List<SkyApplier>(), _unseen = new List<SkyApplier>();
        private static bool Seen(SkyApplier a) { if (a.renderers != null) foreach (var r in a.renderers) if (r != null && r.isVisible) return true; return false; }
        /// Once per frame. A new mode or preset reaches thousands of things, each of which keeps these values itself. What is in the picture gets them first, the rest within the next frames. Switching the mode sets several values
        /// one after the other, which counts as one change here.
        internal static void Tick(double budget)
        {
            if (!_again && _seen.Count + _unseen.Count == 0) return; var clock = System.Diagnostics.Stopwatch.StartNew();
            if (_again)
            {
                _again = false; _seen.Clear(); _unseen.Clear(); foreach (var a in Object.FindObjectsOfType<SkyApplier>()) (Seen(a) ? _seen : _unseen).Add(a);
                var all = mset.SkyManager.Get(); if (all != null && all.GlobalSky != null) all.GlobalSky.Apply();
            }
            else for (int n = 1; _seen.Count + _unseen.Count > 0; n++)
            {
                var from = _seen.Count > 0 ? _seen : _unseen; var a = from[from.Count - 1]; from.RemoveAt(from.Count - 1); if (a != null) a.DebugRefreshSky(); if ((n & 7) == 0 && clock.Elapsed.TotalMilliseconds > budget) break;
            }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(mset.Sky), "ApplyFast"), prefix: new HarmonyMethod(typeof(Ambient), nameof(Before)), postfix: new HarmonyMethod(typeof(Ambient), nameof(After)));
            harmony.Patch(AccessTools.Method(typeof(mset.Sky), "ApplyGlobally"), prefix: new HarmonyMethod(typeof(Ambient), nameof(BeforeAll)), postfix: new HarmonyMethod(typeof(Ambient), nameof(After)));
        }

        private static readonly List<Material> _materials = new List<Material>();
        // The values belong to the whole object. Where one has solid and glass parts, such as a fabricator, the solid part decides: otherwise the
        // fixed image would lie under our reflections there.
        private static bool Solid(Renderer r)
        {
            r.GetSharedMaterials(_materials); bool any = false;
            foreach (var m in _materials) if (m != null) { if (m.renderQueue < 2500) return true; any = true; }
            return !any;
        }
        // Rays give light to what the game's surface data knows. See-through creatures and plants (jelly rays, ghosts, caps of jellyshrooms) are drawn after that, so they keep the game's even light, or nothing but their glow would be left.
        private static bool _keep = true;
        /// For tests: off takes the even light from them too. TRIAL(T-72)
        public static bool KeepSeeThrough { get => _keep; set { if (_keep == value) return; _keep = value; foreach (var a in Object.FindObjectsOfType<SkyApplier>()) a.DebugRefreshSky(); } }
        private static void Before(mset.Sky __instance, Renderer target, out Vector4 __state)
        {
            if (Floating.IsLarge(target)) { __state = Exposures(__instance); return; }
            bool solid = Solid(target), glass = !solid && Glass.Is(target); float even = Exposures(__instance).x; Scale(__instance, _images == 1 || solid || glass, out __state);
            if (_keep && !solid && !glass && Replaced.IsAlive(target)) Exposures(__instance).x = even;
        }
        private static void BeforeAll(mset.Sky __instance, out Vector4 __state) => Scale(__instance, true, out __state);
        private static void Scale(mset.Sky sky, bool solid, out Vector4 was)
        {
            ref var e = ref Exposures(sky);
            was = e;
            e.x *= Outdoors(sky) ? _outdoors : _indoors;
            if (solid) e.y *= _images;
        }
        private static void After(mset.Sky __instance, Vector4 __state) => Exposures(__instance) = __state;

        // Every biome has its own image, so at a border one fades into the other. Turning back halfway turns the fade around too.
        private const float FadeTime = 2.5f;
        private static mset.Sky _first, _second; private static float _share, _when = -1; private static Vector3 _where; // share of the second one
        /// The images of the water around a place, and how strong the game shows them. For rays that end in open water.
        internal static void Around(Vector3 at, out Texture first, out Texture second, out Vector2 strength)
        {
            first = second = null; strength = Vector2.zero;
            var sky = WaterBiomeManager.main != null ? WaterBiomeManager.main.GetBiomeEnvironment(at) : null;
            float now = Time.unscaledTime, step = (now - _when) / FadeTime; bool jump = _first == null || _when < 0 || now - _when > 1 || (at - _where).sqrMagnitude > 20 * 20;
            _when = now; _where = at;
            if (sky == null) { _first = _second = null; return; }
            if (jump) { _first = sky; _second = null; _share = 0; }
            else
            {
                if (sky != _first && sky != _second) { if (_share <= 0 || _second == null) { _second = sky; _share = 0; } else if (_share >= 1) { _first = _second; _second = sky; _share = 0; } }
                bool toSecond = sky == _second || sky != _first && _share > 0.5f; // a third one has to wait until this fade is done
                _share = Mathf.Clamp01(_share + (toSecond ? step : -step));
            }
            // The game's shaders dim it at night, by 90% at most.
            float dim = 1 - Mathf.Clamp(1 - Shader.GetGlobalFloat(ShaderPropertyID._UweLocalLightScalar), 0, 0.9f), smooth = _share * _share * (3 - 2 * _share);
            first = _first.SpecularCube; strength.x = first != null ? Exposures(_first).y * dim * (1 - smooth) : 0;
            if (_second != null && smooth > 0) { second = _second.SpecularCube; strength.y = second != null ? Exposures(_second).y * dim * smooth : 0; }
        }
        public static string Sky => $"{(_first != null ? _first.name : "none")} {1 - _share:0.00}, {(_second != null ? _second.name : "none")} {_share:0.00}";
    }
}
