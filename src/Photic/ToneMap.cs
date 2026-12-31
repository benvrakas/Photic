using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace Photic
{
    /// How strong light is fitted into what a screen can show. The game adds the bloom, cuts every colour off at 1 and only then multiplies by the exposure (2 under water).
    /// With its own dim lighting that hardly showed; with traced light, blue things and sunbeams turned white. Here bloom, exposure and a curve are one step, and nothing is cut off before it.
    public static class ToneMap
    {
        private static Material _material; private static ColorCorrection _of; private static int _done = -1;
        private static readonly AccessTools.FieldRef<ColorCorrection, float> GameExposure = AccessTools.FieldRefAccess<ColorCorrection, float>("exposure");
        private static readonly int CurveId = Shader.PropertyToID("_PhoticCurve"), HighlightsId = Shader.PropertyToID("_PhoticHighlights"), CustomId = Shader.PropertyToID("_PhoticCustom"), ExposureId = Shader.PropertyToID("_PhoticExposure"), BloomId = Shader.PropertyToID("_PhoticBloom"),
            BloomTexId = Shader.PropertyToID("_BloomTex"), GameBloomId = Shader.PropertyToID("_Bloom_Settings"), DirtTexId = Shader.PropertyToID("_Bloom_DirtTex"), DirtId = Shader.PropertyToID("_Bloom_DirtIntensity"),
            FlareId = Shader.PropertyToID("_PhoticFlare"), FlareTexId = Shader.PropertyToID("_FlareTex"), BlurId = Shader.PropertyToID("_PhoticBlur"), BlurTexId = Shader.PropertyToID("_DepthOfFieldTex"), BlurSizeId = Shader.PropertyToID("_DepthOfFieldCoCTex"), GameBlurId = Shader.PropertyToID("_DepthOfFieldParams");

        /// The original lighting keeps the game's own look.
        public static bool On => _material != null && Settings.ToneMapping > 0 && Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off;
        /// Whether this frame's picture went through the curve already.
        internal static bool Done => _done == Time.frameCount;
        public static int Frames { get; private set; } public static string Skipped = "never called";
        private static readonly HashSet<string> Others = new HashSet<string> { "DEPTH_OF_FIELD_COC_VIEW", "COLOR_GRADING", "COLOR_GRADING_LOG_VIEW", "CHROMATIC_ABERRATION", "DITHERING", "UNITY_COLORSPACE_GAMMA" };

        internal static void Install(Harmony h)
        {
            _material = new Material(Plugin.Shader<Shader>("Combine.shader")) { hideFlags = HideFlags.HideAndDontSave };
            h.Patch(AccessTools.Method(typeof(PostProcessingBehaviour), "OnRenderImage"), transpiler: new HarmonyMethod(typeof(ToneMap), nameof(OwnStep)));
            h.Patch(AccessTools.GetDeclaredMethods(typeof(DepthOfFieldComponent)).First(m => m.Name == "Prepare" && m.GetParameters().Length > 1), transpiler: new HarmonyMethod(typeof(ToneMap), nameof(KeepBlur)));
        }
        // The game's shader does not name its blurred pictures as properties, so they can be put into its material but not read back from it.
        private static Texture _blur, _blurSize;
        private static IEnumerable<CodeInstruction> KeepBlur(IEnumerable<CodeInstruction> code)
        {
            var theirs = AccessTools.Method(typeof(Material), nameof(Material.SetTexture), new[] { typeof(int), typeof(Texture) });
            foreach (var c in code) { if (c.Calls(theirs)) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(ToneMap), nameof(Keep)); } yield return c; }
        }
        private static void Keep(Material m, int id, Texture t) { m.SetTexture(id, t); if (id == BlurTexId) _blur = t; else if (id == BlurSizeId) _blurSize = t; }
        private static IEnumerable<CodeInstruction> OwnStep(IEnumerable<CodeInstruction> code)
        {
            var theirs = AccessTools.Method(typeof(UnityEngine.Graphics), "Blit", new[] { typeof(Texture), typeof(RenderTexture), typeof(Material), typeof(int) }); var ours = AccessTools.Method(typeof(ToneMap), nameof(Combine)); int n = 0;
            foreach (var c in code) { if (c.Calls(theirs)) { c.opcode = OpCodes.Call; c.operand = ours; n++; } yield return c; }
            if (n == 0) Plugin.Log.LogWarning("The game's bloom step was not found, so tone mapping works on a picture that is already cut off.");
        }

        internal static void Curve(Material m) { m.SetFloat(CurveId, On ? (float)Settings.ToneMapping : 0); m.SetFloat(HighlightsId, Settings.Highlights); m.SetVector(CustomId, new Vector4(Settings.CurveToe, Settings.CurveStart, Settings.CurveWhite, Settings.CurveColor)); }

        private static void Combine(Texture from, RenderTexture to, Material game, int pass)
        {
            // Its own colour grading and the like are left to the game: then the curve comes after it. Other switches may be on (corners), but the game's shader was built without them.
            bool dirt = game.IsKeywordEnabled("BLOOM_LENS_DIRT"), simple = On && pass == 0 && !game.shaderKeywords.Any(Others.Contains); var cam = Watch.Camera;
            if (simple && (_of == null || _of.gameObject != cam?.gameObject)) _of = cam != null ? cam.GetComponent<ColorCorrection>() : null;
            if (!simple || _of == null || !_of.enabled) { Skipped = $"on {On}, pass {pass}, switches {string.Join(" ", game.shaderKeywords)}, colour step {(_of == null ? "missing" : _of.enabled ? "on" : "off")}"; UnityEngine.Graphics.Blit(from, to, game, pass); return; }
            Curve(_material); float exposure = 2 * GameExposure(_of) * Dither.Exposure(_of); _material.SetFloat(ExposureId, exposure); // the game's own last step doubles
            bool below = cam.transform.position.y < Ocean.GetOceanLevel(); var flares = Flares.Draw(from, exposure, below); _material.SetFloat(FlareId, flares != null ? 1 : 0); if (flares != null) _material.SetTexture(FlareTexId, flares);
            bool bloom = dirt || game.IsKeywordEnabled("BLOOM"); Vector4 b = bloom ? game.GetVector(GameBloomId) : Vector4.zero; if (bloom) _material.SetTexture(BloomTexId, game.GetTexture(BloomTexId)); if (dirt) { var ours = Flares.Dirt((below ? Settings.DirtBelow : Settings.DirtAbove).Int, from.width, from.height); _material.SetTexture(DirtTexId, ours != null ? ours : game.GetTexture(DirtTexId)); }
            bool blur = game.IsKeywordEnabled("DEPTH_OF_FIELD") && _blur != null && _blurSize != null; _material.SetFloat(BlurId, blur ? game.GetVector(GameBlurId).z : 0); if (blur) { _material.SetTexture(BlurTexId, _blur); _material.SetTexture(BlurSizeId, _blurSize); }
            _material.SetVector(BloomId, new Vector4(b.x, b.y, dirt ? game.GetFloat(DirtId) : 0, 0));
            if (Upscaler.Hdr && to != null) HdrOutput.Curve(from, to, _material); else UnityEngine.Graphics.Blit(from, to, _material, 0); if (flares != null) RenderTexture.ReleaseTemporary(flares); _done = Time.frameCount; Frames++;
        }
    }
}
