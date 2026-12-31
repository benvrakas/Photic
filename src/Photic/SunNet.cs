using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Without rays the game's own sun lamp lights the world. Its moving picture of the light under the waves is the same at every depth and knows nothing of our waves, so ours takes its place here (SunNet.shader).
    public static class SunNet
    {
        /// The light comes from voxels (Lighting Mode "Voxel"): no ray is traced, and the game's lamps stay on.
        public static bool NoRays => Settings.ModeHere == 2;
        private static readonly int Amount = Shader.PropertyToID("_UweCausticsAmount"), Mask = Shader.PropertyToID("_SunMask");
        public static RenderTexture Proof, ProofParts; // for "voxel-effects:deep"
        private static Material _material; private static CommandBuffer _before, _draw, _keep; private static Camera _camera; private static Light _sun; private static RenderTexture _mask;

        /// Once per frame, before the camera draws. on: our net was worked out this frame.
        internal static void Tick(Camera cam, Light sun, bool on, RenderTexture net, Vector4 at, Vector4 far, Vector4 deep, float level)
        {
            var gi = Illumination.Main; on &= NoRays && gi != null && !gi.AllLight && cam != null && sun != null && sun.isActiveAndEnabled && net != null && at.z > 0; if (!on) { Stop(); return; }
            if (_material == null) { _material = new Material(Plugin.Shader<Shader>("SunNet.shader")) { hideFlags = HideFlags.HideAndDontSave }; _before = new CommandBuffer { name = "Photic sun, without the game's net" }; _draw = new CommandBuffer { name = "Photic net of sunlight" }; _keep = new CommandBuffer { name = "Photic sun, its shadows" }; }
            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (_camera != cam || _sun != sun || _mask == null || _mask.width != w || _mask.height != h)
            {
                Stop(); _mask = new RenderTexture(w, h, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear) { name = "Photic sun, shadows", filterMode = FilterMode.Point }; _mask.Create();
                _keep.Clear(); _keep.Blit(BuiltinRenderTextureType.CurrentActive, _mask, _material, 1); _camera = cam; _sun = sun; cam.AddCommandBuffer(CameraEvent.BeforeLighting, _before); cam.AddCommandBuffer(CameraEvent.AfterLighting, _draw); sun.AddCommandBuffer(LightEvent.AfterScreenspaceMask, _keep); Camera.onPreCull += Aim;
            }
            // A lamp without shadows makes no mask, so it starts out as light everywhere.
            Vector4 theirs = Shader.GetGlobalVector(Amount); _before.Clear(); _before.SetGlobalVector(Amount, Vector4.zero); var was = RenderTexture.active; UnityEngine.Graphics.SetRenderTarget(_mask); GL.Clear(false, true, Color.white); RenderTexture.active = was;
            _material.SetVector("_NetAt", at); _material.SetVector("_NetFar", far); _material.SetVector("_NetDeep", deep); _material.SetTexture("_Net", net); _material.SetTexture(Mask, _mask); _level = level;
            _draw.Clear(); _draw.SetGlobalVector(Amount, theirs); /* see-through things keep the game's */ _draw.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); _draw.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 3);
            if (Proof != null) { _draw.SetRenderTarget(Proof); _draw.ClearRenderTarget(false, true, Color.clear); _draw.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 3); _draw.SetRenderTarget(ProofParts); _draw.ClearRenderTarget(false, true, Color.clear); _draw.DrawProcedural(Matrix4x4.identity, _material, 2, MeshTopology.Triangles, 3); }
        }
        // The camera moves after the sea has been worked out.
        private static float _level;
        private static void Aim(Camera cam)
        {
            if (cam != _camera || Illumination.Main == null) return; float level = _level; int w = cam.pixelWidth; var gi = Illumination.Main;
            var p = cam.projectionMatrix; var t = cam.transform; Vector3 x = t.right, y = t.up, eye = t.position, right = x * (2 / p.m00); var l = gi.Lamps; // Unity draws this camera upside down in memory, so the first row is the bottom of the picture
            _material.SetVector("_NetEye", new Vector4(eye.x, eye.y, eye.z, level)); _material.SetVector("_NetCorner", t.forward + x * ((p.m02 - 1) / p.m00) + y * ((p.m12 - 1) / p.m11)); _material.SetVector("_NetRight", new Vector4(right.x, right.y, right.z, 2 / p.m00 / w)); _material.SetVector("_NetDown", y * (2 / p.m11));
            _material.SetVector("_NetWet", l.SunWet); _material.SetVector("_NetSun", new Vector4(l.SunDir.x, l.SunDir.y, l.SunDir.z, l.CastDepth)); _material.SetVector("_NetColor", new Vector4(l.SunColor.x, l.SunColor.y, l.SunColor.z, l.Water.w)); _material.SetVector("_NetFade", l.SunFade);
        }
        internal static void Stop()
        {
            Camera.onPreCull -= Aim; if (_camera != null) { _camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, _before); _camera.RemoveCommandBuffer(CameraEvent.AfterLighting, _draw); } if (_sun != null) _sun.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, _keep);
            _camera = null; _sun = null; if (_mask != null) { _mask.Release(); UnityEngine.Object.Destroy(_mask); _mask = null; }
        }
    }
}
