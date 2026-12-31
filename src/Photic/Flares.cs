using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Photic
{
    /// Flares in the lens, in several styles for above and below water, and dirt on it from our own formulas or the player's pictures (Flare.shader). ToneMap lays both over the picture.
    /// The game has a flare only for the sun of its last scene, which is left alone, and one picture of dirt, which stays as a choice and is used from the game itself.
    public static class Flares
    {
        private class Style
        {
            public float Streak, Reach, Star, StarReach, Ghosts, Opening, Split, Halo, Ring, Colour; public int Rays; public float Turn; public Color StreakTint = Color.white, StarTint = Color.white, GhostTint = Color.white;
        }
        public static readonly string[] Names = { "Off", "Natural", "Anamorphic", "Science Fiction", "Vintage", "Star" }, Dirts = { "Original", "Worn", "Smudges", "Scratches", "Drops", "Salt", "Your Own" };
        private static readonly Style[] Styles =
        {
            null,
            new Style { Star = 0.7f, StarReach = 0.74f, Rays = 6, Turn = 17, Ghosts = 0.045f, Opening = 0.016f, Split = 0.02f, Halo = 0.02f, Ring = 0.42f, Colour = 0.45f, StarTint = new Color(1, 0.97f, 0.92f), GhostTint = new Color(0.8f, 1, 0.95f) },
            new Style { Streak = 3, Reach = 0.93f, Star = 0.25f, StarReach = 0.6f, Rays = 4, Turn = 45, Ghosts = 0.09f, Opening = 0.02f, Split = 0.03f, Colour = 0.8f, StreakTint = new Color(0.22f, 0.5f, 1.35f), GhostTint = new Color(0.45f, 0.75f, 1.4f) },
            new Style { Streak = 1.5f, Reach = 0.88f, Star = 0.7f, StarReach = 0.78f, Rays = 6, Turn = 30, Ghosts = 0.3f, Opening = 0.026f, Split = 0.04f, Halo = 0.22f, Ring = 0.45f, Colour = 1, StreakTint = new Color(0.35f, 0.75f, 1.2f), GhostTint = new Color(1, 1, 1.1f) },
            new Style { Star = 0.35f, StarReach = 0.7f, Rays = 8, Turn = 8, Ghosts = 0.22f, Opening = 0.034f, Split = 0.03f, Halo = 0.25f, Ring = 0.38f, Colour = 0.75f, StarTint = new Color(1.1f, 0.85f, 0.55f), GhostTint = new Color(1.35f, 0.85f, 0.4f) },
            new Style { Star = 2.2f, StarReach = 0.88f, Rays = 6, Turn = 0, Ghosts = 0.03f, Opening = 0.016f, Split = 0.02f, Colour = 0.4f },
        };
        private static readonly int Set = Shader.PropertyToID("_Set"), Go = Shader.PropertyToID("_Go"), Wide = Shader.PropertyToID("_Wide"), Before = Shader.PropertyToID("_Before"), Add = Shader.PropertyToID("_Add"), StreakId = Shader.PropertyToID("_Streak"), StarId = Shader.PropertyToID("_Star"), Spots = Shader.PropertyToID("_Spots"),
            GhostId = Shader.PropertyToID("_Ghost"), GhostTint = Shader.PropertyToID("_GhostTint"), HaloId = Shader.PropertyToID("_Halo"), StreakTint = Shader.PropertyToID("_StreakTint"), StarTint = Shader.PropertyToID("_StarTint"), Aspect = Shader.PropertyToID("_Aspect");
        private static Material _m; private static RenderTexture _points; private static bool _fresh; private static int _style; private static bool _below; private static float _shown; private static int _last = -1;
        public static string State => $"flares: {Names[_style]} {(_below ? "below" : "above")} water, {_shown:0.00}; dirt: {Dirts[_dirtIs < 0 ? 0 : _dirtIs]}";

        private static RenderTexture Rt(int w, int h) { var r = RenderTexture.GetTemporary(Mathf.Max(w, 1), Mathf.Max(h, 1), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); r.filterMode = FilterMode.Bilinear; r.wrapMode = TextureWrapMode.Clamp; return r; }
        private static void Clear(RenderTexture r) { var was = RenderTexture.active; RenderTexture.active = r; GL.Clear(false, true, Color.clear); RenderTexture.active = was; }
        private static readonly RenderTexture[] _down = new RenderTexture[4], _long = new RenderTexture[7];

        /// The flares of this picture, in units of the finished picture before its curve, or null. Whoever asks gives them back with RenderTexture.ReleaseTemporary.
        internal static RenderTexture Draw(Texture from, float exposure, bool below)
        {
            int want = (below ? Settings.FlareBelow : Settings.FlareAbove).Int; float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            // Another style, or through the surface: out softly, then in.
            if (_last < Time.frameCount - 5) { _style = want; _below = below; _shown = want > 0 ? 1 : 0; _fresh = true; } _last = Time.frameCount;
            if (want != _style || below != _below) { _shown -= dt / 0.2f; if (_shown <= 0) { _shown = 0; _style = want; _below = below; } } else _shown = Mathf.Min(1, _shown + dt / 0.3f);
            float strength = _below ? Settings.FlareStrengthBelow : Settings.FlareStrength, length = _below ? Settings.FlareLengthBelow : Settings.FlareLength, color = _below ? Settings.FlareColorBelow : Settings.FlareColor, least = _below ? Settings.FlareFromBelow : Settings.FlareFrom;
            var s = Styles[_style]; float all = _shown * _shown * (3 - 2 * _shown) * strength; if (s == null || all <= 0.001f) { _fresh = true; return null; }
            if (_m == null) _m = new Material(Plugin.Shader<Shader>("Flare.shader")) { hideFlags = HideFlags.HideAndDontSave }; int w = from.width / 4, h = from.height / 4; float aspect = (float)from.width / from.height; _m.SetFloat(Aspect, aspect);
            if (_points == null || _points.width != w / 2 || _points.height != h / 2) { if (_points != null) RenderTexture.ReleaseTemporary(_points); _points = Rt(w / 2, h / 2); _fresh = true; }
            Color Tint(Color c, float share) => Color.LerpUnclamped(Color.white, c, share);

            // What is bright, and of that what stands out from its surroundings.
            _m.SetVector(Set, new Vector4(least, exposure)); var bright = Rt(w, h); UnityEngine.Graphics.Blit(from, bright, _m, 0); RenderTexture at = bright; for (int i = 0; i < 4; i++) { _down[i] = Rt(at.width / 2, at.height / 2); UnityEngine.Graphics.Blit(at, _down[i], _m, 1); at = _down[i]; }
            var points = Rt(w / 2, h / 2); _m.SetTexture(Wide, _down[3]); _m.SetTexture(Before, _points); _m.SetVector(Set, new Vector4(0, 0, _fresh ? 1 : 1 - Mathf.Exp(-dt / 0.04f))); UnityEngine.Graphics.Blit(_down[0], points, _m, 2); RenderTexture.ReleaseTemporary(_points); _points = points; _fresh = false;
            RenderTexture.ReleaseTemporary(bright); foreach (var r in _down) RenderTexture.ReleaseTemporary(r);

            RenderTexture streak = null, star = null, spots = null;
            if (s.Streak > 0)
            {
                at = _points; for (int i = 0; i < _long.Length; i++) { _long[i] = Rt(at.width / 2, at.height); UnityEngine.Graphics.Blit(at, _long[i], _m, 3); at = _long[i]; }
                _m.SetVector(Set, new Vector4(Mathf.Clamp(1 - (1 - s.Reach) / Mathf.Max(length, 0.1f), 0, 0.985f), 0)); for (int i = _long.Length - 2; i >= -1; i--) { var fine = i < 0 ? _points : _long[i]; var up = Rt(fine.width, fine.height); _m.SetTexture(Wide, at); UnityEngine.Graphics.Blit(fine, up, _m, 4); if (at != _long[_long.Length - 1]) RenderTexture.ReleaseTemporary(at); at = up; }
                foreach (var r in _long) RenderTexture.ReleaseTemporary(r); streak = at;
            }
            if (s.Star > 0)
            {
                star = Rt(w / 2, h / 2); Clear(star); float keep = Mathf.Pow(s.StarReach, 1 / Mathf.Max(length, 0.1f)) , size = h / 2 / 180f; // as long on every screen
                for (int i = 0; i < s.Rays; i++)
                {
                    float a = (s.Turn + i * 360f / s.Rays) * Mathf.Deg2Rad; var go = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * size; var half = Rt(w / 2, h / 2); _m.SetFloat(Add, 0); _m.SetVector(Go, new Vector4(go.x, go.y, keep, 1)); UnityEngine.Graphics.Blit(_points, half, _m, 5);
                    _m.SetFloat(Add, 1); _m.SetVector(Go, new Vector4(go.x * 8, go.y * 8, Mathf.Pow(keep, 8), 1)); UnityEngine.Graphics.Blit(half, star, _m, 5); RenderTexture.ReleaseTemporary(half);
                }
            }
            if (s.Ghosts > 0 || s.Halo > 0) { spots = Rt(w / 2, h / 2); _m.SetVector(Set, new Vector4(s.Opening, 0)); UnityEngine.Graphics.Blit(_points, spots, _m, 6); }

            var sum = Rt(w, h); _m.SetTexture(StreakId, streak != null ? (Texture)streak : Texture2D.blackTexture); _m.SetTexture(StarId, star != null ? (Texture)star : Texture2D.blackTexture); _m.SetTexture(Spots, spots != null ? (Texture)spots : Texture2D.blackTexture);
            _m.SetVector(StreakTint, Tint(s.StreakTint, color) * (s.Streak * all)); _m.SetVector(StarTint, Tint(s.StarTint, color) * (s.Star * all)); var g = s.GhostTint; g.a = Mathf.Clamp01(s.Colour * color); _m.SetVector(GhostTint, g); _m.SetVector(GhostId, new Vector4(s.Ghosts * all, 0, s.Split * color)); _m.SetVector(HaloId, new Vector4(s.Halo * all, s.Ring, 0.35f, s.Split * 1.6f * color));
            _m.SetVector(Set, new Vector4(0, 0, 0, 1.5f * Mathf.Max(1, strength))); UnityEngine.Graphics.Blit(_points, sum, _m, 7); foreach (var r in new[] { streak, star, spots }) if (r != null) RenderTexture.ReleaseTemporary(r); return sum;
        }

        // ---- Dirt ----
        private static RenderTexture _dirt; private static Texture2D _own; private static int _dirtIs = -1, _ownIs = -1, _dirtWide; private static float _mix;
        /// The folder for the player's own pictures of dirt: bright is dirty, black is clean.
        public static string Folder => Path.Combine(Settings.Folder, "lens dirt");
        public static string[] Pictures { get { try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray() : new string[0]; } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return new string[0]; } } }
        /// Ours instead of the game's picture, or null for the game's.
        internal static Texture Dirt(int kind, int width, int height)
        {
            if (kind <= 0) { _dirtIs = 0; return null; }
            if (kind == 6)
            {
                int n = Settings.DirtPicture.Int; if (_ownIs != n) { _ownIs = n; if (_own != null) UnityEngine.Object.Destroy(_own); _own = null; try { Directory.CreateDirectory(Folder); var all = Pictures; if (all.Length > 0) { _own = new Texture2D(2, 2, TextureFormat.RGB24, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; if (!_own.LoadImage(File.ReadAllBytes(all[Mathf.Clamp(n, 1, all.Length) - 1]), true)) { UnityEngine.Object.Destroy(_own); _own = null; } } } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning("Lens dirt: " + e.Message); } }
                _dirtIs = 6; return _own != null ? (Texture)_own : Texture2D.blackTexture;
            }
            _ownIs = -1; if (_dirt != null && _dirtIs == kind && _dirtWide == width && _dirt.IsCreated()) return _dirt;
            if (_dirt == null || _dirtWide != width) { if (_dirt != null) _dirt.Release(); _dirt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { useMipMap = true, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; _dirtWide = width; }
            if (_m == null) _m = new Material(Plugin.Shader<Shader>("Flare.shader")) { hideFlags = HideFlags.HideAndDontSave }; _m.SetFloat(Aspect, (float)width / height); _m.SetVector(Set, new Vector4(kind, 0)); UnityEngine.Graphics.Blit(Texture2D.blackTexture, _dirt, _m, 8); _dirtIs = kind; return _dirt;
        }
    }
}
