using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The game writes the shine of a surface in two ways. Its main shader multiplies the shine colour by the strength of the highlight, and Illumination.shader takes that out again.
    /// Its shaders for ground and grass write the plain colour, and the ground even writes its opacity where the gloss belongs. Taken for the first kind, a dull blade of grass becomes a white mirror: red grass looked pink.
    /// The picture doesn't say which kind wrote it, so while our light is on, the second kind writes no shine at all. The game never shows a reflection on it either.
    public static class RawShine
    {
        private sealed class Kept { public Material Of; public Color Side, Cap; public bool HasSide, HasCap; }
        private static readonly Dictionary<int, Kept> _met = new Dictionary<int, Kept>(); private static readonly HashSet<int> _other = new HashSet<int>(); private static bool _off;
        private static readonly int SideId = Shader.PropertyToID("_SpecColor"), CapId = Shader.PropertyToID("_CapSpecColor");
        public static int Count => _met.Count; public static bool Off => _off;

        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(VoxelandGrassBuilder), nameof(VoxelandGrassBuilder.CreateUnityMeshes)), postfix: new HarmonyMethod(typeof(RawShine), nameof(Grass)));
            h.Patch(AccessTools.Method(typeof(VoxelandVisualMeshSimplifier), "BuildLayerObjects", new[] { typeof(IVoxelandChunk2), typeof(IVoxelandChunkInfo), typeof(bool), typeof(int), typeof(TerrainPoolManager) }), postfix: new HarmonyMethod(typeof(RawShine), nameof(Layers)) { priority = Priority.Last });
        }
        private static void Grass(IVoxelandChunk2 chunk) { foreach (var r in chunk.grassRenders) if (r != null) Found(r.sharedMaterial); }
        private static void Layers(IVoxelandChunk2 chunk) { foreach (var r in chunk.hiRenders) if (r != null) Found(r.sharedMaterial); }
        /// Whether a material writes its shine the plain way.
        public static bool Is(Material m) => m.shader != null && (m.shader.name.StartsWith("UWE/", StringComparison.Ordinal) && !m.shader.name.StartsWith("UWE/Marmoset", StringComparison.Ordinal) || Relief.Is(m)) && (m.HasProperty(SideId) || m.HasProperty(CapId));
        /// Every material that gets onto the screen may come by here. Cheap for one that already did.
        internal static void Found(Material m)
        {
            if (m == null) return; int id = m.GetInstanceID(); if (_met.ContainsKey(id) || _other.Contains(id)) return; if (!Is(m)) { _other.Add(id); return; }
            var k = new Kept { Of = m, HasSide = m.HasProperty(SideId), HasCap = m.HasProperty(CapId) }; if (k.HasSide) k.Side = m.GetColor(SideId); if (k.HasCap) k.Cap = m.GetColor(CapId); _met[id] = k; if (_off) Write(k, true);
        }
        /// A copy of a material that we may have changed already gets the game's own shine back first.
        internal static void Copied(Material from, Material to)
        {
            if (_met.TryGetValue(from.GetInstanceID(), out var k)) { if (k.HasSide) to.SetColor(SideId, k.Side); if (k.HasCap) to.SetColor(CapId, k.Cap); }
        }
        private static void Write(Kept k, bool off)
        {
            if (k.Of == null) return; if (k.HasSide) k.Of.SetColor(SideId, off ? Color.clear : k.Side); if (k.HasCap) k.Of.SetColor(CapId, off ? Color.clear : k.Cap);
        }
        internal static void Tick()
        {
            bool off = Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off; if (off == _off) return; _off = off; foreach (var k in _met.Values) Write(k, off);
        }
    }
}
