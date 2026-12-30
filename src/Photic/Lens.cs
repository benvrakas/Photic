using HarmonyLib;
using UnityEngine.PostProcessing;

namespace Photic
{
    /// The game's own bloom and lens dirt, with a strength the player can set. Its screen space reflections and
    /// its darkening of corners are off while ours are on: they run later and would lie on top.
    internal static class Lens
    {
        private static readonly AccessTools.FieldRef<PostProcessingProfile> Now = AccessTools.StaticFieldRefAccess<PostProcessingProfile>(AccessTools.Field(typeof(UwePostProcessingManager), "currentProfile"));
        private static PostProcessingProfile _normal;
        private static int _settings = -1; private static bool _traced, _lit, _smooth, _upscaled;
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(UwePostProcessingManager), "ApplySettingsToProfile"), postfix: new HarmonyMethod(typeof(Lens), nameof(After)));
        }
        private static void After(UwePostProcessingManager __instance) { _normal = __instance.defaultProfile; if (Now() != null) _smooth = Now().antialiasing.enabled; Apply(); }
        internal static bool KeepScreenSpace; // tests, to compare
        internal static string State => $"the game's screen space reflections: quality {UwePostProcessingManager.GetSsrQuality()}, {(Now() != null && Now().screenSpaceReflection.enabled ? "ON" : "off")}, corner darkening: quality {UwePostProcessingManager.GetAoQuality()}, {(Now() != null && Now().ambientOcclusion.enabled ? "ON" : "off")}";
        internal static void Tick() { bool traced = Illumination.Main != null && Illumination.Main.AllLight, lit = Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off; if (_settings != Settings.Version || traced != _traced || lit != _lit || Upscaler.Working != _upscaled) { _settings = Settings.Version; _traced = traced; _lit = lit; Apply(); } }
        private static void Apply()
        {
            var p = Now(); if (p == null || _normal == null) return;
            var s = p.bloom.settings; var n = _normal.bloom.settings;
            s.bloom.intensity = n.bloom.intensity * Settings.Bloom;
            s.lensDirt.intensity = UwePostProcessingManager.GetBloomLensDirtEnabled() ? n.lensDirt.intensity * Settings.LensDirt : 0;
            p.bloom.settings = s;
            if (Upscaler.Working != _upscaled) { _upscaled = Upscaler.Working; if (_upscaled) _smooth = p.antialiasing.enabled; else p.antialiasing.enabled = _smooth; }
            if (_upscaled) p.antialiasing.enabled = false; // DLSS smooths edges itself
            p.screenSpaceReflection.enabled = (!_traced || KeepScreenSpace) && UwePostProcessingManager.GetSsrQuality() > 0;
            p.ambientOcclusion.enabled = (!_lit || KeepScreenSpace) && UwePostProcessingManager.GetAoQuality() > 0;
        }
    }
}
