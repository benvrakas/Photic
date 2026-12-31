using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The water of moonpools and flooded rooms, with a surface of our own in place of the game's planes, and the light its ripples gather below it and on the walls above; the same light in caves where the sea lies calm (Calm.cs). TRIAL(T-138), decided by the test "pools".
    /// The materials of the game keep everything but their shader: Pool.shader has no pass that Unity draws by itself, and off gives them their own back.
    public static class Pools
    {
        internal const string Name = "Hidden/Photic/Pool"; private const float Far = 60; private const int Most = 6;
        private static readonly Dictionary<Material, Shader> _theirs = new Dictionary<Material, Shader>(); private static readonly List<Material> _skins = new List<Material>(); private static readonly List<Renderer> _near = new List<Renderer>();
        private static Shader _shader; private static Material _ours; private static CommandBuffer _draw; private static Camera _camera; private static readonly int Behind = Shader.PropertyToID("_PoolBehind"), Box = Shader.PropertyToID("_PoolBox"), At = Shader.PropertyToID("_PoolAt");
        public static bool On => Settings.PoolsOn.On; public static int Drawn { get; private set; }
        /// Height of the pool beside the eye, on which the rings of moving things run; none where the open sea is nearer.
        public static float? Level { get; private set; }
        public static string State => $"{Drawn} pools drawn, {_theirs.Count} materials taken over, rings {(Level.HasValue ? "at " + Level.Value.ToString("0.0") : "on the sea")}; sea calm map {(Calm.Working ? "on" : "off")}, {Calm.Ms:0.00} ms at most";

        internal static void Off()
        {
            if (_camera != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); _camera = null; Drawn = 0; Level = null; Shader.SetGlobalVector("_PoolSet", Look());
            foreach (var m in _theirs) if (m.Key != null) Wear(m.Key, m.Value); _theirs.Clear();
        }
        private static Vector4 Look() => new Vector4(Settings.PoolRipples, Time.time % 3600, _camera != null ? 1 : 0, Level.HasValue ? 1 : 0);
        private static void Wear(Material m, Shader s) { int queue = m.renderQueue; m.shader = s; m.renderQueue = queue; }
        internal static void Tick(Camera cam, Vector3 eye, Vector3 corner, Vector3 right, Vector3 down)
        {
            if (!On) { if (_camera != null) Off(); return; }
            if (_shader == null) { _shader = Plugin.Shader<Shader>("Pool.shader"); _ours = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave }; _draw = new CommandBuffer { name = "Photic pools" }; }
            if (_camera != cam) { if (_camera != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); _camera = cam; cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); }
            _draw.Clear(); Drawn = 0; _near.Clear(); Glass.Waters(_near); Level = null; float best = 15, sea = Sea.Working ? Sea.Level : Ocean.GetOceanLevel();
            for (int i = _near.Count - 1; i >= 0; i--)
            {
                var r = _near[i]; r.GetSharedMaterials(_skins); foreach (var m in _skins) if (m != null && m.shader != _shader && Glass.IsWater(m)) { _theirs[m] = m.shader; Wear(m, _shader); }
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.bounds.SqrDistance(eye) > Far * Far) { _near.RemoveAt(i); continue; }
                float away = Mathf.Sqrt(r.bounds.SqrDistance(eye)); if (away < best && Mathf.Abs(eye.y - r.bounds.center.y) < Mathf.Max(Mathf.Abs(eye.y - sea), 1)) { best = away; Level = r.bounds.center.y; }
                if (!r.isVisible) _near.RemoveAt(i);
            }
            Shader.SetGlobalVector("_PoolSet", Look()); bool calm = Calm.Working && Calm.Place.w > 0 && Sea.Working; if (_near.Count == 0 && !calm) return;
            _near.Sort((a, b) => a.bounds.SqrDistance(eye).CompareTo(b.bounds.SqrDistance(eye))); float net = Settings.PoolNet;
            _ours.SetVector("_PoolCorner", corner); _ours.SetVector("_PoolRight", new Vector4(right.x, right.y, right.z, 1f / cam.pixelWidth)); _ours.SetVector("_PoolDown", new Vector4(down.x, down.y, down.z, 1f / cam.pixelHeight)); _ours.SetVector("_PoolUse", new Vector4(Glass.Traced ? 1 : 0, Level.HasValue ? 1 : 0, 0, 0));
            if (net > 0)
            {
                _draw.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); if (calm) { _draw.SetGlobalVector(Box, new Vector4(eye.x, eye.z, 60, 60)); _draw.SetGlobalVector(At, new Vector4(sea, 1, net, 0)); _draw.DrawProcedural(Matrix4x4.identity, _ours, 1, MeshTopology.Triangles, 3); }
                for (int i = 0; i < _near.Count && i < Most; i++) { var b = _near[i].bounds; _draw.SetGlobalVector(Box, new Vector4(b.center.x, b.center.z, b.extents.x, b.extents.z)); _draw.SetGlobalVector(At, new Vector4(b.center.y, 0, net, 0)); _draw.DrawProcedural(Matrix4x4.identity, _ours, 1, MeshTopology.Triangles, 3); }
            }
            if (_near.Count == 0) return;
            _draw.GetTemporaryRT(Behind, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear); _draw.Blit(BuiltinRenderTextureType.CameraTarget, Behind); _draw.SetGlobalTexture(Behind, Behind); _draw.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            foreach (var r in _near) { r.GetSharedMaterials(_skins); for (int i = 0; i < _skins.Count; i++) if (_skins[i] != null && _skins[i].shader == _shader) { _draw.DrawRenderer(r, _ours, i, 0); Drawn++; } }
            _draw.ReleaseTemporaryRT(Behind);
        }
    }
}
