using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// A world drawn small picks blurrier versions of its textures. When DLSS enlarges it afterwards, that blur would stay. So while it does, every
    /// texture of the 3D world is told to use the version that fits the full size. HUD and menus are never touched.
    internal static class TextureSharpness
    {
        private struct Known { public Texture On; public float Was; }
        private static readonly Dictionary<int, Known> _known = new Dictionary<int, Known>(); private static readonly List<int> _ids = new List<int>(), _gone = new List<int>();
        /// Negative is sharper. 0: as the game has it.
        public static float Bias { get; private set; }

        /// Called once for every material the ray tracer meets, which is everything solid around the player.
        internal static void Found(Material m)
        {
            _ids.Clear(); m.GetTexturePropertyNameIDs(_ids);
            foreach (int id in _ids) Found(m.GetTexture(id));
        }
        internal static void Found(Texture t)
        {
            if (t == null || t is RenderTexture) return; int key = t.GetInstanceID(); if (_known.ContainsKey(key)) return;
            var k = new Known { On = t, Was = t.mipMapBias }; _known[key] = k; if (Bias != 0) t.mipMapBias = k.Was + Bias;
        }
        internal static void Set(float bias)
        {
            if (Mathf.Abs(bias - Bias) < 0.001f) return;
            Bias = bias; _gone.Clear();
            foreach (var k in _known) if (k.Value.On == null) _gone.Add(k.Key); else k.Value.On.mipMapBias = k.Value.Was + bias;
            foreach (int id in _gone) _known.Remove(id);
        }
    }
}
