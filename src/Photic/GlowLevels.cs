using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Glow that was judged by eye gives as much light by day and at night as glow-rule.txt says, in shares of the strongest glow the game gives the thing, whichever time of day that is.
    /// The game often lets things shine by day to stand in for sunlight, and hardly at night. What gives light at night also looks lit: its own surface is raised to that value, and never made darker than in the game.
    /// Whatever is not in the list keeps the game's values.
    /// Glow of which less than half is real is painted on (KI-91): in the dark it would show as if lit, because the game draws it whatever light there is. So the surface glows only as much as it gives light, and the rest becomes part of its colour,
    /// in a copy of its texture: it needs light like everything else, and in daylight it looks as in the game.
    internal static class GlowLevels
    {
        // The game's own values. Parts: the glow picture by day and at night, the thing's own colour by day and at night. Sig: for shaders that keep glow with the shine, y by day and w at night.
        private class Held { public Material On; public Vector4 Parts, Sig, ShownParts, ShownSig; public Texture Main; public Texture2D Painted; }
        private static readonly Dictionary<int, Held> _held = new Dictionary<int, Held>(); private static readonly List<int> _gone = new List<int>(); private static bool _traced;
        private static readonly int Day = Shader.PropertyToID("_GlowStrength"), Night = Shader.PropertyToID("_GlowStrengthNight"), OwnDay = Shader.PropertyToID("_EmissionLM"), OwnNight = Shader.PropertyToID("_EmissionLMNight"), SigStr = Shader.PropertyToID("_SIGstr"), MainTex = Shader.PropertyToID("_MainTex");

        /// The glow of a material as the rays should see it. both: it also glows in its own colour. crystal: shares for ion crystals, which have one value only.
        internal static void Get(Material m, out Vector4 parts, out Vector4 sig, out Vector2 crystal, out bool both)
        {
            int id = m.GetInstanceID(); bool judged = GlowStrengths.Level(m.name.Replace(" (Instance)", ""), out var level), known = _held.TryGetValue(id, out var h);
            if (!known && m.HasProperty(MainTex) && m.GetTexture(MainTex) is Texture2D worn && _from.TryGetValue(worn.GetInstanceID(), out var first)) h = new Held { On = m, Parts = first.Parts, Sig = first.Sig, Main = first.Main }; // the game copied a material that has our texture
            else if (!known)
            {
                float day = m.HasProperty(Day) ? m.GetFloat(Day) : 0; var own = Replaced.OwnColour(m);
                h = new Held { On = m, Parts = new Vector4(day, m.HasProperty(Night) ? m.GetFloat(Night) : day, own.x, own.y), Sig = m.HasProperty(SigStr) ? m.GetVector(SigStr) : Vector4.zero }; if (m.HasProperty(MainTex)) h.Main = m.GetTexture(MainTex); h.ShownParts = h.Parts; h.ShownSig = h.Sig;
            }
            parts = h.Parts; sig = h.Sig; crystal = Vector2.one; both = Mathf.Max(parts.z, parts.w) >= 0.05f;
            if (!judged) { if (known) { h.ShownParts = h.Parts; h.ShownSig = h.Sig; h.Painted = null; Put(h); _held.Remove(id); } return; }
            float back = Settings.GlowPainted; Vector2 At(float d, float n) { float most = Mathf.Max(d, n); return new Vector2(Mathf.Lerp(level.x * most, d, back), Mathf.Lerp(level.y * most, n, back)); }
            Vector4 p = new Vector4(Mathf.Max(parts.x, 0), Mathf.Max(parts.y, 0), parts.z, parts.w); float allDay = p.x + p.z, allNight = p.y + p.w, strongest = Mathf.Max(allDay, allNight);
            if (strongest > 0) { var to = At(allDay, allNight) / strongest; var of = allDay >= allNight ? new Vector2(p.x, p.z) : new Vector2(p.y, p.w); parts = new Vector4(of.x * to.x, of.x * to.y, of.y * to.x, of.y * to.y); }
            var s = At(sig.y, sig.w); sig.y = s.x; sig.w = s.y; crystal = At(1, 1);
            bool painted = Mathf.Max(level.x, level.y) < 0.5f && m.renderQueue < 2500 && !(m.HasProperty("_EnableSimpleGlass") && m.GetFloat("_EnableSimpleGlass") > 0);
            h.ShownParts = painted ? parts : Vector4.Max(h.Parts, parts); h.ShownSig = painted ? sig : Vector4.Max(h.Sig, sig); h.Painted = painted ? Paint(h) : null; _held[id] = h; Put(h);
        }
        /// Called once for every material the ray tracer meets, before it reads the textures.
        internal static void Found(Material m) { if (GlowStrengths.Level(m.name.Replace(" (Instance)", ""), out _)) Get(m, out _, out _, out _, out _); }
        // The game's own values, for whoever asks whether something glows at all.
        internal static Vector4 Sig(Material m) => _held.TryGetValue(m.GetInstanceID(), out var h) ? h.Sig : m.GetVector(SigStr);
        internal static float Strongest(Material m) => _held.TryGetValue(m.GetInstanceID(), out var h) ? Mathf.Max(h.Parts.x, h.Parts.y) : Mathf.Max(m.GetFloat(Day), m.HasProperty(Night) ? m.GetFloat(Night) : 0);

        // ---- Painted glow ----
        private static readonly Dictionary<string, Texture2D> _painted = new Dictionary<string, Texture2D>(); private static readonly Dictionary<int, Held> _from = new Dictionary<int, Held>(); private static Material _brush;
        private const float Daylight = 0.6f; // light on a surface in the sun in the open Shallows, where painted glow looks as in the game
        private static float Noon(float day, float night) => day * 0.78f + night * 0.22f; // the game never gets nearer to its day values
        private static Texture2D Paint(Held h)
        {
            var m = h.On; bool sig = h.Sig != Vector4.zero; var glow = sig ? m.GetTexture("_SIGMap") : m.IsKeywordEnabled("MARMO_EMISSION") && m.HasProperty("_Illum") ? m.GetTexture("_Illum") : null; if (glow == null || !(h.Main is Texture2D main)) return null;
            float Rest(float day, float night, float realDay, float realNight) => Mathf.Max(0, Noon(day, night) - Noon(realDay, realNight)) / Daylight;
            float picture = sig ? 0 : Rest(h.Parts.x, h.Parts.y, h.ShownParts.x, h.ShownParts.y), own = sig ? Rest(h.Sig.y, h.Sig.w, h.ShownSig.y, h.ShownSig.w) : Rest(h.Parts.z, h.Parts.w, h.ShownParts.z, h.ShownParts.w); if (Mathf.Max(picture, own) < 0.001f) return null;
            string key = $"{main.GetInstanceID()} {glow.GetInstanceID()} {picture:0.000} {own:0.000}"; if (_painted.TryGetValue(key, out var map) && map != null) return map;
            if (_brush == null) _brush = new Material(Plugin.Shader<Shader>("Painted.shader")) { hideFlags = HideFlags.HideAndDontSave };
            Vector4 tint = sig || !m.HasProperty("_Color") ? Color.white : m.GetColor("_Color").linear, by = sig ? Color.white : m.GetColor("_GlowColor").linear; tint.w = sig ? 1 : 0; by *= picture; by.w = own; var place = new Vector4(1, 1, 0, 0);
            if (!sig) { Vector2 a = m.GetTextureScale(MainTex), b = m.GetTextureOffset(MainTex), c = m.GetTextureScale("_Illum"), d = m.GetTextureOffset("_Illum"); if (a.x != 0 && a.y != 0) place = new Vector4(c.x / a.x, c.y / a.y, d.x - b.x * c.x / a.x, d.y - b.y * c.y / a.y); }
            _brush.SetTexture("_Glow", glow); _brush.SetVector("_Tint", tint); _brush.SetVector("_Paint", by); _brush.SetVector("_Place", place);
            var big = new RenderTexture(main.width, main.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { useMipMap = true, autoGenerateMips = false }; big.Create(); UnityEngine.Graphics.Blit(main, big, _brush); big.GenerateMips();
            map = new Texture2D(main.width, main.height, TextureFormat.RGBA32, true, false) { name = "Photic " + main.name, wrapModeU = main.wrapModeU, wrapModeV = main.wrapModeV, filterMode = main.filterMode, anisoLevel = main.anisoLevel, mipMapBias = main.mipMapBias - TextureSharpness.Bias, hideFlags = HideFlags.HideAndDontSave };
            map.Apply(false, true); UnityEngine.Graphics.CopyTexture(big, map); big.Release(); UnityEngine.Object.Destroy(big); TextureSharpness.Found(map); _from[map.GetInstanceID()] = h; return _painted[key] = map;
        }

        private static void Put(Held h)
        {
            var m = h.On; var p = _traced ? h.ShownParts : h.Parts; void F(int id, float v) { if (m.HasProperty(id) && m.GetFloat(id) != v) m.SetFloat(id, v); }
            F(Day, p.x); F(Night, p.y); if (Mathf.Max(h.Parts.z, h.Parts.w) > 0) { F(OwnDay, p.z); F(OwnNight, p.w); }
            if (h.Sig != Vector4.zero) m.SetVector(SigStr, _traced ? h.ShownSig : h.Sig);
            var map = _traced && h.Painted != null ? h.Painted : h.Main; if (map != null && m.GetTexture(MainTex) != map) m.SetTexture(MainTex, map);
        }
        /// With the original picture everything looks as the game made it.
        internal static void Set(bool traced)
        {
            if (traced == _traced) return; _traced = traced; _gone.Clear(); foreach (var h in _held) if (h.Value.On == null) _gone.Add(h.Key); else Put(h.Value);
            foreach (int id in _gone) _held.Remove(id);
        }
        internal static bool Holds(Material m) => _held.ContainsKey(m.GetInstanceID());
    }
}
