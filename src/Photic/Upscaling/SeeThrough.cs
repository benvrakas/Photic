using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The HUD apart from the world: its color and how much of the world shows through it. One finished picture does not tell what in it is HUD, so the HUD is drawn onto black and onto white, by copies of its cameras.
    /// On black it is the HUD's own light, and the difference between both is what shows through. That holds for every way of mixing, also for parts that only add light.
    /// Frame generation lays it over the made pictures, so that the world behind the PDA, message bubbles and other see-through parts moves there too (native/PhoticUpscale/see_through.hlsl). HDR output lays it over the bright 3D picture.
    /// Unity draws all cameras with a picture of their own before those that draw to the screen. So the copies are done before the 3D picture is finished; a HUD camera sent onto the finished picture would come too early, and the HUD would be gone.
    internal static class SeeThrough
    {
        internal static readonly List<Camera> Hud = new List<Camera>(); private static readonly List<Camera> Copies = new List<Camera>(); private static Camera[] _all = new Camera[8];
        internal static RenderTexture Black { get; private set; } internal static RenderTexture White { get; private set; }
        private static readonly int ColorId = Shader.PropertyToID("_Color"), DiffuseId = Shader.PropertyToID("_Diffuse"), SpecularId = Shader.PropertyToID("_Specular"), OutputId = Shader.PropertyToID("_Output");
        /// This frame's HUD is drawn onto black and white.
        internal static bool On { get; private set; }

        internal static void Free() { foreach (var t in new[] { Black, White }) if (t != null) { t.Release(); Object.Destroy(t); } Black = White = null; }
        private static RenderTexture Make(string name) { var t = new RenderTexture(Screen.width, Screen.height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Photic HUD on " + name, filterMode = FilterMode.Point }; t.Create(); return t; }
        /// Before the cameras draw. "end" is the camera that finishes the 3D picture: whatever draws to the screen after it is HUD.
        internal static void Begin(Camera main, Camera end, GameObject owner, bool hdr)
        {
            PutBack(); if (!hdr && (!FrameGen.On || !FrameGen.Works || FrameGen.Nvidia)) return;
            if (_all.Length < Camera.allCamerasCount) _all = new Camera[Camera.allCamerasCount * 2]; int n = Camera.GetAllCameras(_all);
            for (int i = 0; i < n; i++) { var c = _all[i]; if (c != main && c != end && c.targetTexture == null && c.depth >= end.depth && c.targetDisplay == 0) Hud.Add(c); } System.Array.Clear(_all, 0, n); if (Hud.Count == 0) return;
            if (Black == null || Black.width != Screen.width || Black.height != Screen.height) { Free(); Black = Make("black"); White = Make("white"); }
            Hud.Sort((a, b) => a.depth.CompareTo(b.depth));
            for (int i = 0; i < Hud.Count * 2; i++)
            {
                if (i == Copies.Count) { var o = new GameObject("Photic HUD copy"); o.transform.parent = owner.transform; Copies.Add(o.AddComponent<Camera>()); Copies[i].enabled = false; }
                var c = Hud[i / 2]; var t = Copies[i]; bool white = i % 2 == 1; t.CopyFrom(c); t.targetTexture = white ? White : Black; t.allowMSAA = false; t.depthTextureMode = DepthTextureMode.None;
                if (i < 2) { t.clearFlags = CameraClearFlags.SolidColor; t.backgroundColor = white ? Color.white : Color.clear; } t.enabled = true;
            }
            On = true;
        }
        internal static void PutBack() { Hud.Clear(); foreach (var t in Copies) if (t != null) t.enabled = false; On = false; }
        /// Does nothing, but leaves both pictures readable for the plugin, which Unity knows nothing about.
        internal static void Ready(CommandBuffer c, ComputeShader marker, RenderTexture spare)
        {
            int k = marker.FindKernel("Shown"); c.SetComputeTextureParam(marker, k, ColorId, Black); c.SetComputeTextureParam(marker, k, DiffuseId, White); c.SetComputeTextureParam(marker, k, SpecularId, White); c.SetComputeTextureParam(marker, k, OutputId, spare); c.DispatchCompute(marker, k, 1, 1, 1);
        }
    }
}
