using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The game's surface data has no room for the sharpness and the strength of very shiny things (see Shine.hlsl). While our light replaces the game's, its main shader gets smaller numbers to write, which our shaders turn back.
    /// The shader works out how sharp a highlight is as 2 ^ (q + S * (1 - q)), S = _Shininess, q from the texture. With 1 + K * (S - 1) in place of S that becomes 2 * (g / 2) ^ K at every point, whatever the texture says, so it can be undone without knowing the material.
    public static class Glossy
    {
        private const float K = 5 / 7f, Less = 0.75f; // S goes up to 8, so g up to 256 becomes 64 at most; and a shine of 1 there still fits
        private sealed class Kept { public Material Of; public float Sharp, Strong; }
        private static readonly Dictionary<int, Kept> _met = new Dictionary<int, Kept>(); private static readonly HashSet<int> _other = new HashSet<int>(); private static readonly List<int> _gone = new List<int>();
        private static readonly Dictionary<string, Vector2> _written = new Dictionary<string, Vector2>(); // by name: what we wrote. A copy the game makes of such a material must not be made smaller twice
        private static readonly int SharpId = Shader.PropertyToID("_Shininess"), StrongId = Shader.PropertyToID("_SpecInt"), GlobalId = Shader.PropertyToID("_PhoticGloss"); private static bool _on;
        /// TRIAL(T-130): tests only, the game's own way.
        public static bool Keep;
        public static int Count => _met.Count; public static bool Knows(Material m) => _met.ContainsKey(m.GetInstanceID()); public static bool On => _on;

        internal static void Install(Harmony h) => h.Patch(AccessTools.Method(typeof(mset.Sky), "ApplyFast"), postfix: new HarmonyMethod(typeof(Glossy), nameof(Lit)));
        // The game comes by here with everything it shows, also what rays never meet, such as the player's own hands.
        private static readonly List<Material> _all = new List<Material>();
        private static void Lit(Renderer target) { if (target == null) return; target.GetSharedMaterials(_all); foreach (var m in _all) Found(m); }

        public static bool Is(Material m) => m.shader != null && (m.shader.name == "MarmosetUBER" || m.shader.name.StartsWith("UWE/Marmoset", StringComparison.Ordinal)) && m.renderQueue < 3000 && m.HasProperty(SharpId) && m.HasProperty(StrongId);
        internal static void Found(Material m)
        {
            if (m == null) return; int id = m.GetInstanceID(); if (_met.ContainsKey(id) || _other.Contains(id)) return; if (!Is(m)) { if (_other.Count > 20000) _other.Clear(); _other.Add(id); return; }
            var k = new Kept { Of = m, Sharp = m.GetFloat(SharpId), Strong = m.GetFloat(StrongId) };
            if (_written.TryGetValue(Name(m), out var w) && w.x == k.Sharp && w.y == k.Strong) { k.Sharp = 1 + (k.Sharp - 1) / K; k.Strong /= Less; }
            _met[id] = k; if (_on) Write(k);
        }
        /// The game's own strength of a material's shine, also while we have changed it.
        internal static float Strength(Material m) => _met.TryGetValue(m.GetInstanceID(), out var k) ? k.Strong : m.GetFloat(StrongId);
        private static string Name(Material m) => m.name.Replace(" (Instance)", "");
        private static void Write(Kept k)
        {
            if (!_on) { k.Of.SetFloat(SharpId, k.Sharp); k.Of.SetFloat(StrongId, k.Strong); return; }
            var w = new Vector2(1 + (k.Sharp - 1) * K, k.Strong * Less); k.Of.SetFloat(SharpId, w.x); k.Of.SetFloat(StrongId, w.y); _written[Name(k.Of)] = new Vector2(k.Of.GetFloat(SharpId), k.Of.GetFloat(StrongId));
        }
        /// Just before the player's camera draws. "replaced": all of the game's light is replaced by ours in this picture, so nothing else reads these values.
        internal static void Set(bool replaced)
        {
            replaced &= !Keep; if (replaced == _on) return; _on = replaced; Shader.SetGlobalVector(GlobalId, _on ? new Vector4(K, Less, 0, 0) : Vector4.zero);
            _gone.Clear(); foreach (var p in _met) if (p.Value.Of == null) _gone.Add(p.Key); else Write(p.Value); foreach (int id in _gone) _met.Remove(id);
        }
    }
}
