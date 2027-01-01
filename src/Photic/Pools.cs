using System.Collections.Generic;
using HarmonyLib;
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
        // The game makes some planes of water only while it runs and keeps them out of every search (WaterPlane: the cave of the mountain island, flooded rooms of the Aurora, both alien moonpools), so each is noted when it is made.
        private static readonly List<Renderer> _made = new List<Renderer>();
        internal static void Install(Harmony h) => h.Patch(AccessTools.Method(typeof(WaterPlane), "CreateGeometry"), postfix: new HarmonyMethod(typeof(Pools), nameof(Made)));
        private static void Made(WaterPlane __instance) { var r = __instance.GetComponent<MeshRenderer>(); if (r != null && !_made.Contains(r)) _made.Add(r); }
        /// Shows them to Glass.cs in every round of its search.
        internal static void Show() { _made.RemoveAll(r => r == null); foreach (var r in _made) Glass.Look(r); }
        /// For tests.
        public static IEnumerable<Renderer> Planes { get { foreach (var r in _made) if (r != null) yield return r; } }
        // In the caves and rooms that have such a plane the game's doors put the sea away.
        private static bool SeaShown => Player.main == null || Player.main.displaySurfaceWater;
        private static float SeaLevel => Sea.Working ? Sea.Level : Ocean.GetOceanLevel();
        /// While the sea is shown it fills the same place as a plane at its level, and both would flicker through each other.
        internal static bool Covered(Renderer r) => On && SeaShown && _made.Contains(r) && Mathf.Abs(r.bounds.center.y - SeaLevel) < 1.5f;
        // The other way round in a moonpool or a flooded room at sea level: there our calm surface is to be seen, so the sea leaves its place out (Sea.shader).
        private const int Holes = 8; private static readonly Vector4[] _holes = new Vector4[2 * Holes]; private static int _holed;
        private static void Hole(Renderer r)
        {
            var f = r.GetComponent<MeshFilter>(); if (_holed == Holes || f == null || f.sharedMesh == null) return; var b = f.sharedMesh.bounds; var at = r.transform.TransformPoint(b.center);
            Vector3 x = r.transform.TransformVector(b.extents.x, 0, 0), y = r.transform.TransformVector(0, b.extents.y, 0), z = r.transform.TransformVector(0, 0, b.extents.z); float Flat(Vector3 v) => v.x * v.x + v.z * v.z;
            if (Flat(x) < Flat(y)) (x, y) = (y, x); if (Flat(z) < Flat(y)) (z, y) = (y, z); if (Flat(x) < 0.01f || Flat(z) < 0.01f) return;
            x /= Flat(x); z /= Flat(z); _holes[2 * _holed] = new Vector4(at.x, at.z, 0, 0); _holes[2 * _holed++ + 1] = new Vector4(x.x, x.z, z.x, z.z);
        }
        private static void Cut() { Shader.SetGlobalVectorArray("_PoolHole", _holes); Shader.SetGlobalInt("_PoolHoles", _holed); }
        public static string State => $"{_holed} holes in the sea, {_made.Count} planes made by the game's script, " + $"{Drawn} pools drawn, {_theirs.Count} materials taken over, rings {(Level.HasValue ? "at " + Level.Value.ToString("0.0") : "on the sea")}; sea calm map {(Calm.Working ? "on" : "off")}, {Calm.Ms:0.00} ms at most";

        internal static void Off()
        {
            if (_camera != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); _camera = null; Drawn = 0; Level = null; _holed = 0; Cut(); Shader.SetGlobalVector("_PoolSet", Look());
            foreach (var m in _theirs) if (m.Key != null) Wear(m.Key, m.Value); _theirs.Clear();
        }
        private static Vector4 Look() => new Vector4(Settings.PoolRipples, Time.time % 3600, _camera != null ? 1 : 0, Level.HasValue ? 1 : 0);
        private static void Wear(Material m, Shader s) { int queue = m.renderQueue; m.shader = s; m.renderQueue = queue; }
        internal static void Tick(Camera cam, Vector3 eye, Vector3 corner, Vector3 right, Vector3 down)
        {
            if (!On) { if (_camera != null) Off(); return; }
            if (_shader == null) { _shader = Plugin.Shader<Shader>("Pool.shader"); _ours = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave }; _draw = new CommandBuffer { name = "Photic pools" }; }
            if (_camera != cam) { if (_camera != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); _camera = cam; cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _draw); }
            _draw.Clear(); Drawn = 0; _near.Clear(); Glass.Waters(_near); Level = null; _holed = 0; bool shown = SeaShown; float best = 15, sea = SeaLevel, off = shown ? Mathf.Max(Mathf.Abs(eye.y - sea), 1) : float.MaxValue;
            for (int i = _near.Count - 1; i >= 0; i--)
            {
                var r = _near[i]; r.GetSharedMaterials(_skins); foreach (var m in _skins) if (m != null && m.shader != _shader && Glass.IsWater(m)) { _theirs[m] = m.shader; Wear(m, _shader); }
                bool made = _made.Contains(r); if (!r.enabled || !r.gameObject.activeInHierarchy || !made && r.bounds.SqrDistance(eye) > Far * Far || Covered(r)) { _near.RemoveAt(i); continue; }
                float away = Mathf.Sqrt(r.bounds.SqrDistance(eye)); if (away < best && Mathf.Abs(eye.y - r.bounds.center.y) < off) { best = away; Level = r.bounds.center.y; }
                if (shown && !made && Mathf.Abs(r.bounds.center.y - sea) < 3) Hole(r);
                if (!r.isVisible) _near.RemoveAt(i);
            }
            Cut();
            Shader.SetGlobalVector("_PoolSet", Look()); bool calm = shown && Calm.Working && Calm.Place.w > 0 && Sea.Working; if (_near.Count == 0 && !calm) return;
            _near.Sort((a, b) => a.bounds.SqrDistance(eye).CompareTo(b.bounds.SqrDistance(eye))); float net = Settings.PoolNet;
            _ours.SetVector("_PoolCorner", corner); _ours.SetVector("_PoolRight", new Vector4(right.x, right.y, right.z, 1f / cam.pixelWidth)); _ours.SetVector("_PoolDown", new Vector4(down.x, down.y, down.z, 1f / cam.pixelHeight)); _ours.SetVector("_PoolUse", new Vector4(Glass.Traced ? 1 : 0, Level.HasValue ? 1 : 0, 0, 0));
            if (net > 0)
            {
                _draw.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); if (calm) { _draw.SetGlobalVector(Box, new Vector4(eye.x, eye.z, 60, 60)); _draw.SetGlobalVector(At, new Vector4(sea, 1, net, 0)); _draw.DrawProcedural(Matrix4x4.identity, _ours, 1, MeshTopology.Triangles, 3); }
                for (int i = 0; i < _near.Count && i < Most; i++) { var b = _near[i].bounds; _draw.SetGlobalVector(Box, new Vector4(b.center.x, b.center.z, b.extents.x, b.extents.z)); _draw.SetGlobalVector(At, new Vector4(b.center.y, 0, net, 0)); _draw.DrawProcedural(Matrix4x4.identity, _ours, 1, MeshTopology.Triangles, 3); }
            }
            if (_near.Count == 0) return;
            _draw.GetTemporaryRT(Behind, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear); _draw.Blit(BuiltinRenderTextureType.CameraTarget, Behind); _draw.SetGlobalTexture(Behind, Behind); _draw.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            foreach (var r in _near) { r.GetSharedMaterials(_skins); for (int i = 0; i < _skins.Count; i++) if (_skins[i] != null && _skins[i].shader == _shader) { _draw.SetGlobalFloat("_PoolBody", _made.Contains(r) ? 0.35f : _skins[i].name.IndexOf("MoonPool", System.StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1); _draw.DrawRenderer(r, _ours, i, 0); Drawn++; } }
            _draw.ReleaseTemporaryRT(Behind);
        }
    }
}
