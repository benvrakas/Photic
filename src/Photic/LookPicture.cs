using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// The little pictures of the looks in the settings window: a painted bay under water, worked out from the preset's own numbers. Nothing of the game's is in them.
    internal static class LookPicture
    {
        private const int W = 120, H = 60; private static int _frame = -1; private static readonly Dictionary<string, Texture2D> Made = new Dictionary<string, Texture2D>();
        /// After a preset of this name was saved or deleted.
        internal static void Forget(string preset) { if (Made.TryGetValue(preset, out var t)) { Object.Destroy(t); Made.Remove(preset); } }
        internal static Texture2D Of(string preset)
        {
            if (Made.TryGetValue(preset, out var t)) return t; if (_frame == Time.frameCount) return Texture2D.blackTexture; _frame = Time.frameCount; // one in a frame: each takes some milliseconds
            Made[preset] = t = new Texture2D(W, H, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp }; t.SetPixels(Paint(Settings.ValuesOf(preset))); t.Apply(); return t;
        }
        private static Vector3 Rgb(float r, float g, float b) => new Vector3(r, g, b);
        private static float Grey(Vector3 c) => c.x * 0.3f + c.y * 0.59f + c.z * 0.11f;
        private static Vector3 Hue(float degrees) { var c = Color.HSVToRGB(Mathf.Repeat(degrees / 360, 1), 0.75f, 1); return Rgb(c.r, c.g, c.b); }
        private static Color[] Paint(System.Func<Setting, float> of)
        {
            var o = new Color[W * H]; bool night = of(Settings.Night) > 1.3f; float fog = of(Settings.FogOn) > 0.5f ? of(Settings.Density) * 4 * (1 - 0.4f * (1 - of(Settings.ClearInside)) * Mathf.Clamp01(of(Settings.ClearSize) / 20)) : 1.5f, rough = Mathf.Clamp01(of(Settings.Rain));
            float day = (night ? 0.3f : 1) * Mathf.Lerp(0.35f, 1, Mathf.Sqrt(Mathf.Clamp01(of(Settings.OpenWater)))) * Mathf.Lerp(0.5f, 1, Mathf.Clamp01(of(Settings.Sun))) * (1 - 0.5f * rough), deep = 0.7f + 0.45f * of(Settings.SunDepth), warm = Mathf.Clamp01((of(Settings.SunsetColor) - 0.35f) * 1.6f);
            float beams = of(Settings.RaysOn) > 0.5f && of(Settings.SeaOn) > 0.5f ? of(Settings.GodRays) * Settings.NormalBeams * (night ? 0.3f : 1) * (1 - 0.8f * rough) : 0.35f, net = of(Settings.CausticsOn) > 0.5f ? of(Settings.Caustics) : 0.4f, glow = of(Settings.GlowOn) > 0.5f ? Mathf.Sqrt(of(Settings.Glow)) : 0.5f, halo = 1 + 0.4f * (of(Settings.Bloom) - 1);
            for (int j = 0; j < H; j++) for (int i = 0; i < W; i++)
            {
                float x = i / (float)W * 2, y = (j + 0.5f) / H; // y: 0 at the ground
                Vector3 top = Vector3.Lerp(Vector3.Lerp(Rgb(0.16f, 0.66f, 0.74f), Rgb(0.95f, 0.6f, 0.32f), warm), Rgb(0.4f, 0.5f, 0.52f), rough), water = Vector3.Lerp(Rgb(0.02f, 0.16f, 0.3f), top, y * y * 0.9f + 0.08f) * (day * Mathf.Exp(-(1 - y) * deep));
                float slant = x + (1 - y) * 0.55f, beam = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(slant * 9 + Mathf.Sin(slant * 23)), 3) * beams * y * 0.4f * day; water += beam * Vector3.Lerp(Rgb(0.6f, 1, 0.95f), Rgb(1, 0.75f, 0.45f), warm);
                float far = 0.42f + 0.1f * Mathf.Sin(x * 3.1f + 1) + 0.05f * Mathf.Sin(x * 9), near = 0.2f + 0.08f * Mathf.Sin(x * 4 + 4) + 0.03f * Mathf.Sin(x * 13); var c = water;
                if (y < far) c = Vector3.Lerp(Rgb(0.1f, 0.2f, 0.2f) * day, water, 1 - Mathf.Exp(-0.55f * fog));
                if (y < near) { float light = 0.45f + 0.8f * net * Mathf.Pow(Mathf.Abs(Mathf.Sin(x * 26 + 5 * Mathf.Sin(y * 40))), 6); c = Vector3.Lerp(Rgb(0.5f, 0.46f, 0.34f) * (day * light * Mathf.Exp(-0.4f * deep)), water, 1 - Mathf.Exp(-0.13f * fog)); }
                foreach (var (gx, gy, color) in Lamps) { float d = (x - gx) * (x - gx) + (y - gy) * (y - gy); c += color * (glow * (Mathf.Exp(-d * 2500) + 0.3f * halo * Mathf.Exp(-d * 90 / Mathf.Max(0.2f, halo)))); }
                // The same order as in the game: exposure, colour, contrast, tints, edges.
                c *= of(Settings.Brightness) * 1.15f; c.x *= 1 + 0.25f * of(Settings.Warmth); c.z *= 1 - 0.25f * of(Settings.Warmth); float grey = Grey(c);
                c = Vector3.LerpUnclamped(Rgb(grey, grey, grey), c, of(Settings.Saturation) * (1 + 0.5f * of(Settings.Vibrance))); c = Rgb(Tone(c.x, of), Tone(c.y, of), Tone(c.z, of)); grey = Grey(c);
                c = Vector3.Lerp(c, Hue(of(Settings.DarkHue)) * (0.12f + grey), of(Settings.DarkTint) * 0.5f * (1 - Mathf.Clamp01(grey * 2))); c = Vector3.Lerp(c, Hue(of(Settings.LightHue)) * (grey * 1.2f), of(Settings.LightTint) * 0.6f * Mathf.Clamp01(grey * 2 - 0.4f));
                c *= 1 - of(Settings.Edges) * 0.75f * ((x - 1) * (x - 1) + (y - 0.5f) * (y - 0.5f) * 4) * 0.6f; float noise = of(Settings.Grain) * 0.3f * (Mathf.Repeat(Mathf.Sin(i * 12.99f + j * 78.23f) * 43758.5f, 1) - 0.5f);
                o[j * W + i] = new Color(Mathf.Clamp01(c.x + noise), Mathf.Clamp01(c.y + noise), Mathf.Clamp01(c.z + noise), 1);
            }
            return o;
        }
        private static readonly (float, float, Vector3)[] Lamps = { (0.32f, 0.2f, new Vector3(0.2f, 0.9f, 0.8f)), (0.5f, 0.12f, new Vector3(0.9f, 0.3f, 0.8f)), (1.42f, 0.16f, new Vector3(0.3f, 0.7f, 1)), (1.62f, 0.26f, new Vector3(1, 0.7f, 0.25f)) };
        private static float Tone(float v, System.Func<Setting, float> of) { v = Mathf.Max(0, v - of(Settings.Black)); v = Mathf.Pow(v, of(Settings.Gamma)); v = 0.35f * Mathf.Pow(v / 0.35f, of(Settings.Contrast)); v += of(Settings.Shadows) * 0.12f * Mathf.Exp(-v * 4); return Mathf.Max(v, 0.06f * Mathf.Max(0, -of(Settings.CurveToe))); }
    }
}
