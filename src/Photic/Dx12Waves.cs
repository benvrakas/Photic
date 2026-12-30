using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The game's wave shaders exist only for DirectX 11 and OpenGL. This swaps in our own versions.
    public static class Dx12Waves
    {
        private static readonly AccessTools.FieldRef<WaterDisplacementGenerator, FFT512x512> Fft =
            AccessTools.FieldRefAccess<WaterDisplacementGenerator, FFT512x512>("fft");
        private static readonly AccessTools.FieldRef<FFT512x512, ComputeShader> FftShader =
            AccessTools.FieldRefAccess<FFT512x512, ComputeShader>("computeShader");

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(WaterDisplacementGenerator), nameof(WaterDisplacementGenerator.Create)),
                postfix: new HarmonyMethod(typeof(Dx12Waves), nameof(Replace)));
            Plugin.Log.LogInfo("DirectX 12 wave shaders ready");
        }

        public static void Replace(WaterDisplacementGenerator __instance)
        {
            __instance.updateSpectrumShader = Plugin.Shader<ComputeShader>("OceanSpectrum.compute");
            FftShader(Fft(__instance)) = Plugin.Shader<ComputeShader>("OceanFFT.compute");
        }
    }
}
