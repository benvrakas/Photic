using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace Photic
{
    /// Replaces the game's dither, which is far too strong in the dark and shows its 64-pixel tile there. Ours runs together with the
    /// game's last colour step, just before the picture is rounded to 8 bits. Only our own setting decides: the game's Dithering option is about the game's.
    /// For HDR the picture is rounded later, to 10 bits (native/PhoticUpscale/hdr.hlsl), and once more to 8 for screenshots (HdrOutput.End).
    public static class Dither
    {
        public enum Kind { Ours, Game, Off }
        public static Kind Use = Kind.Ours;

        private static Material _material;
        private static readonly Texture2D[] Noise = new Texture2D[64];
        private static int _next;
        private static readonly int GradeId = Shader.PropertyToID("_PhoticGrade"), TintId = Shader.PropertyToID("_PhoticTint"), DarkId = Shader.PropertyToID("_PhoticDark"), LightId = Shader.PropertyToID("_PhoticLight"), FilmId = Shader.PropertyToID("_PhoticFilm"), OnId = Shader.PropertyToID("_PhoticDither"), NoiseId = Shader.PropertyToID("_PhoticNoise"), AtId = Shader.PropertyToID("_PhoticNoiseAt");

        internal static void Install(Harmony harmony)
        {
            _material = new Material(Plugin.Shader<Shader>("Dither.shader")) { hideFlags = HideFlags.HideAndDontSave };
            for (int i = 0; i < 64; i++) if ((Noise[i] = Resources.Load<Texture2D>("Bluenoise64/LDR_LLL1_" + i)) == null) { Plugin.Log.LogWarning("The game's noise pictures are missing, so its own dither stays on."); return; }
            harmony.Patch(AccessTools.PropertyGetter(typeof(DitheringComponent), "active"), postfix: new HarmonyMethod(typeof(Dither), nameof(GameDither)));
            harmony.Patch(AccessTools.Method(typeof(ColorCorrection), "OnRenderImage"), prefix: new HarmonyMethod(typeof(Dither), nameof(LastStep)));
        }

        internal static bool Wanted => Use == Kind.Ours && Settings.DitherOn.On;
        /// New noise for this frame.
        internal static void Give(Material m) { _next = (_next + 1) & 63; m.SetTexture(NoiseId, Noise[_next]); m.SetVector(AtId, new Vector4(Random.Range(0, 64), Random.Range(0, 64), Random.Range(0, 64), Random.Range(0, 64))); }
        private static void GameDither(ref bool __result) { if (Use != Kind.Game) __result = false; }

        private static float _adapt = 1; private static int _adaptedAt = -1;
        /// The player's brightness, and what they want of the brightening with depth.
        internal static float Exposure(ColorCorrection of)
        {
            if (_adaptedAt == Time.frameCount) return _adapt * Settings.Brightness; _adaptedAt = Time.frameCount;
            // The game brightens the picture with depth, except inside. This takes part of that out again, or adds more.
            float depth = -Watch.Camera.transform.position.y; bool sees = of.adjustWithDepth && depth > 0 && Player.main != null && !Player.main.IsInsideWalkable();
            float want = sees ? Mathf.Exp(depth * of.depthAdjustment * (Settings.Adapt - 1)) : 1;
            _adapt = Settings.Adapt == 1 ? 1 : Mathf.MoveTowards(_adapt, want, Time.unscaledDeltaTime * 2); return _adapt * Settings.Brightness;
        }
        private static float Grey(Vector4 c) => c.x * 0.2126f + c.y * 0.7152f + c.z * 0.0722f;
        // Red, green and blue as the player set them, warmer or colder and more magenta or green, at the same brightness.
        private static Vector4 White(float w)
        {
            float t = Settings.Warmth, g = Settings.Tint; var c = new Vector4(Mathf.Exp(0.35f * t + 0.12f * g), Mathf.Exp(0.05f * t - 0.18f * g), Mathf.Exp(-0.45f * t + 0.12f * g)); c /= Grey(c);
            return new Vector4(c.x * Settings.Red, c.y * Settings.Green, c.z * Settings.Blue, w);
        }
        private static Vector4 Hue(float degrees, float amount) { Vector4 c = Color.HSVToRGB(Mathf.Repeat(degrees / 360, 1), 0.75f, 1).linear; c /= Grey(c); return Vector4.Lerp(Vector4.one, c, amount * 0.6f); }
        private static bool LastStep(ColorCorrection __instance, RenderTexture source, RenderTexture destination, Material ___material, float ___exposure)
        {
            if (Upscaler.Later(__instance)) return true;
            // If the picture went through our tone curve, exposure is in it already; the game's step doubles, so a half leaves it alone. Else the curve comes here (bloom off, or an effect of the game that we leave to it).
            bool done = ToneMap.Done, late = ToneMap.On && !done; ___material.SetFloat(ShaderPropertyID._Exposure, done ? 0.5f : ___exposure * Exposure(__instance));
            bool noise = Wanted;
            bool graded = Settings.Contrast != 1 || Settings.Gamma != 1 || Settings.Black != 0 || Settings.Edges != 0 || Settings.Saturation != 1 || Settings.Red != 1 || Settings.Green != 1 || Settings.Blue != 1
                || Settings.Warmth != 0 || Settings.Tint != 0 || Settings.Vibrance != 0 || Settings.Shadows != 0 || Settings.DarkTint > 0 || Settings.LightTint > 0 || Settings.Grain > 0 || Settings.Sharpen > 0;
            if (!late && !Upscaler.Hdr && (Use != Kind.Ours || !(noise || graded))) return true;
            if (late) ToneMap.Curve(_material); else _material.SetFloat("_PhoticCurve", 0); HdrOutput.Last(_material, late, done);
            _material.SetVector(GradeId, new Vector4(Settings.Contrast, Settings.Saturation, Settings.Black, Settings.Edges));
            _material.SetVector(TintId, White(Settings.Gamma));
            var dark = Hue(Settings.DarkHue, Settings.DarkTint); dark.w = Settings.Shadows * 0.9f; _material.SetVector(DarkId, dark); var light = Hue(Settings.LightHue, Settings.LightTint); light.w = Settings.Vibrance; _material.SetVector(LightId, light);
            _material.SetVector(FilmId, new Vector4(Settings.Grain, Settings.Sharpen, 0, 0));
            _material.SetFloat(OnId, noise ? Settings.DitherOn.Int : 0);
            var smooth = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            UnityEngine.Graphics.Blit(source, smooth, ___material);
            Give(_material);
            UnityEngine.Graphics.Blit(smooth, destination, _material);
            RenderTexture.ReleaseTemporary(smooth);
            return false;
        }
    }
}
