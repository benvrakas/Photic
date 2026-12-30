using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Wet surfaces that dry: the band that waves leave on bases, rocks and beaches, vehicles that came up out of the water, and everything under the open sky when it rains. TRIAL(T-89)
    /// Wet.compute keeps how high the sea reached lately around the player, and for a few points in the box around each vehicle how long they have been out of the water. Wet.shader then changes the game's own surface data
    /// (colour, shine, normals) before any light is worked out, so all light, rays and mirror images see the same. The game has no wetness at all, so off means that nothing is touched.
    public static class Wet
    {
        private const int N = 256, Most = 4, Cells = 64, R = 128, RoofsPerFrame = 128; private const float Metre = 0.4f, RoofMetre = 0.5f, Usual = 30; // seconds it takes to dry at a setting of 1
        private class Craft { public Transform T; public Vector3 Lo, Hi; public List<Renderer> Skins = new List<Renderer>(); public float Looked = -9, Until; public bool New = true; }
        private static readonly AccessTools.FieldRef<WorldForcesManager, List<WorldForces>> All = AccessTools.FieldRefAccess<WorldForcesManager, List<WorldForces>>("m_AllForces");
        private static readonly Dictionary<WorldForces, bool> _kinds = new Dictionary<WorldForces, bool>(); private static readonly List<WorldForces> _near = new List<WorldForces>(); private static readonly Craft[] _crafts = new Craft[Most]; private static float _looked = -9;
        private static ComputeShader _shader; private static Material _material; private static ComputeBuffer _ages; private static readonly RenderTexture[] _reach = new RenderTexture[2]; private static int _at; private static bool _known; private static Vector2Int _middle;
        private static CommandBuffer _work, _draw; private static Camera _camera; private static bool _idle = true; private static float _rain;
        private static readonly int Who = Shader.PropertyToID("_WetWho"), Shine = Shader.PropertyToID("_WetShine"), Normal = Shader.PropertyToID("_WetNormal"), Number = Shader.PropertyToID("_WetNumber");
        private static readonly RenderTargetIdentifier[] Targets = { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer1, BuiltinRenderTextureType.GBuffer2 };
        private static readonly Matrix4x4[] _out = new Matrix4x4[Most], _into = new Matrix4x4[Most + 1]; private static readonly Vector4[] _low = new Vector4[Most + 1], _high = new Vector4[Most + 1], _boxLow = new Vector4[Most], _boxHigh = new Vector4[Most];
        /// How soaked the open world is from rain, 0 to 1. Tests set it to skip the wait.
        public static float Rained { get => _rain; set => _rain = value; }
        /// For tests: what is being done.
        public static string State { get { int n = 0, skins = 0; foreach (var c in _crafts) if (c != null) { n++; if (Time.time < c.Until) skins += c.Skins.Count; } return _idle ? "nothing to do" : $"{n} vehicles near, {skins} parts drawn into the mask, rain {_rain:0.00}, map {(_known ? "known" : "none")}, roofs {(_roofs ? "known" : "none")}"; } }
        public static float WorstMs { get; private set; }

        internal static void Off() { if (_camera != null && _draw != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, _draw); _camera = null; _known = _roofs = false; _idle = true; }

        /// Just before the camera draws. corner, right, down: from picture to world, as in Illumination.
        internal static void Tick(Camera cam, Vector4 eye, Vector4 corner, Vector4 right, Vector4 down)
        {
            if (!Settings.WetOn.On || Settings.WetStrength <= 0) { if (_camera != null) Off(); return; }
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); if (_material == null) Begin();
            if (cam != _camera) { Off(); _camera = cam; cam.AddCommandBuffer(CameraEvent.BeforeLighting, _draw); }
            _draw.Clear(); var p = Player.main; float level = Sea.Working ? Sea.Level : Ocean.GetOceanLevel(), above = eye.y - level, dt = Mathf.Min(Time.deltaTime, 0.1f) / Mathf.Max(Settings.WetTime, 0.02f);
            float falls = Sea.Working ? Weather.Rain : 0; _rain = Mathf.Clamp01(_rain + (falls > 0.02f ? Mathf.Min(Time.deltaTime, 0.1f) * (0.3f + falls) / 10 : -dt / Usual));
            bool sea = p == null || p.displaySurfaceWater, near = sea && above > -12 && above < 150; _idle = !near && _rain <= 0 || above < -12; if (_idle) { _known = false; return; }
            float usual = Sea.Working ? 0.03f + 0.45f * Weather.Waves * Sea.NormalHeight : 0.12f; Look(eye, level); Water(eye, level, usual, dt, near && above < 60); if (_rain > 0) Roofs(eye); else _roofs = false;

            for (int i = 0; i <= Most; i++) { _low[i] = _high[i] = Vector4.zero; _into[i] = Matrix4x4.identity; }
            NativeRays.Time(_draw, NativeRays.Part.Wet, false); bool mask = false;
            for (int i = 0; i < Most; i++)
            {
                var c = _crafts[i]; if (c == null || c.T == null) continue; _into[i] = c.T.worldToLocalMatrix; _low[i] = c.Lo; _high[i] = c.Hi; var seat = p == null ? null : p.GetVehicle() != null ? p.GetVehicle().transform : p.GetCurrentSub() != null ? p.GetCurrentSub().transform : null;
                if (seat == c.T && Within(c, eye)) { _into[Most] = _into[i]; _low[Most] = c.Lo; _low[Most].w = 1; _high[Most] = c.Hi; continue; }
                Vector3 middle = c.T.TransformPoint((c.Lo + c.Hi) / 2); float half = Vector3.Scale(c.Hi - c.Lo, c.T.lossyScale).magnitude / 2; if (middle.y - half < level + usual * 2) c.Until = Time.time + Usual * 1.05f * Settings.WetTime; if (Time.time > c.Until && _rain <= 0 || middle.y + half < level - 0.5f) continue;
                if (Time.time - c.Looked > 2 || Time.time < c.Looked) Skins(c);
                foreach (var r in c.Skins)
                {
                    if (r == null || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) continue; if (!mask) { mask = true; _draw.GetTemporaryRT(Who, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.R8, RenderTextureReadWrite.Linear); _draw.SetRenderTarget(Who); _draw.ClearRenderTarget(false, true, Color.clear); }
                    r.GetSharedMaterials(_shared); _draw.SetGlobalFloat(Number, i + 1); for (int k = 0; k < _shared.Count; k++) if (_shared[k] != null && _shared[k].renderQueue < 2500) _draw.DrawRenderer(r, _material, k, 1);
                }
            }
            if (p != null && p.currentEscapePod != null) { _into[Most] = p.currentEscapePod.transform.worldToLocalMatrix; _low[Most] = new Vector4(-3.5f, -3.5f, -3.5f, 1); _high[Most] = new Vector4(3.5f, 3.5f, 3.5f, 0); }
            if (!mask) _draw.SetGlobalTexture(Who, Texture2D.blackTexture);

            var m = _material; m.SetVector("_WetEye", new Vector4(eye.x, eye.y, eye.z, 1f / cam.pixelHeight)); m.SetVector("_WetCorner", new Vector4(corner.x, corner.y, corner.z, usual)); m.SetVector("_WetRight", new Vector4(right.x, right.y, right.z, 1f / cam.pixelWidth)); m.SetVector("_WetDown", down);
            m.SetVector("_WetSea", new Vector4(level, _known ? 1 / (N * Metre) : 0, Settings.WetStrength, near ? 1 : 0)); m.SetVector("_WetRain", new Vector4(_rain, falls > 0.02f ? 1 : 0, _roofs ? 1 / (R * RoofMetre) : 0, Time.time % 1000));
            m.SetMatrixArray("_WetInto", _into); m.SetVectorArray("_WetLow", _low); m.SetVectorArray("_WetHigh", _high); m.SetBuffer("_WetAges", _ages); m.SetTexture("_WetReach", _reach[_at]); m.SetTexture("_WetRoof", _roof);
            // The surfaces can't be read while they are written, so shine and normals are copied. The colour is only multiplied.
            _draw.GetTemporaryRT(Shine, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); _draw.Blit(BuiltinRenderTextureType.GBuffer1, Shine);
            _draw.GetTemporaryRT(Normal, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.ARGB2101010, RenderTextureReadWrite.Linear); _draw.Blit(BuiltinRenderTextureType.GBuffer2, Normal);
            _draw.SetRenderTarget(Targets, BuiltinRenderTextureType.CameraTarget); _draw.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 3);
            _draw.ReleaseTemporaryRT(Shine); _draw.ReleaseTemporaryRT(Normal); if (mask) _draw.ReleaseTemporaryRT(Who); NativeRays.Time(_draw, NativeRays.Part.Wet, true);
            WorstMs = Mathf.Max(WorstMs * 0.995f, (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        }
        private static void Begin()
        {
            _shader = Plugin.Shader<ComputeShader>("Wet.compute"); _material = new Material(Plugin.Shader<Shader>("Wet.shader")) { hideFlags = HideFlags.HideAndDontSave }; _work = new CommandBuffer { name = "Photic, where water was" }; _draw = new CommandBuffer { name = "Photic wet surfaces" };
            _ages = new ComputeBuffer(Most * Cells, 4); var dry = new float[Most * Cells]; for (int i = 0; i < dry.Length; i++) dry[i] = 60; _ages.SetData(dry);
            for (int i = 0; i < 2; i++) { _reach[i] = new RenderTexture(N, N, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "Photic, how high the sea reached", enableRandomWrite = true, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear }; _reach[i].Create(); }
            _roof = new Texture2D(R, R, TextureFormat.RFloat, false, true) { name = "Photic roofs", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; _roof.SetPixelData(_tops, 0); _roof.Apply(false);
        }
        private static bool Within(Craft c, Vector3 at) { var l = c.T.InverseTransformPoint(at); return l.x > c.Lo.x && l.y > c.Lo.y && l.z > c.Lo.z && l.x < c.Hi.x && l.y < c.Hi.y && l.z < c.Hi.z; }

        // ---- Where water was ----
        private static void Water(Vector3 eye, float level, float usual, float dt, bool near)
        {
            if (!near) { _known = false; return; }
            var c = _work; c.Clear(); bool waves = Sea.Working && Sea.Shift != null; var middle = new Vector2Int(Mathf.FloorToInt(eye.x / Metre), Mathf.FloorToInt(eye.z / Metre)); var was = _known ? _middle : new Vector2Int(1 << 28, 1 << 28); var set = new Vector4(Metre, dt, usual, waves ? 1 : 0); _known = waves;
            if (waves)
            {
                c.SetComputeVectorParam(_shader, "_SeaSizes", Sea.Sizes); c.SetComputeTextureParam(_shader, 0, "_SeaShift", Sea.Shift); c.SetComputeTextureParam(_shader, 0, "_Wake", Wakes.Working ? Wakes.Water : (Texture)Texture2D.blackTexture); c.SetComputeVectorParam(_shader, "_WakeAt", Wakes.Place); c.SetComputeVectorParam(_shader, "_FrothAt", Wakes.Drift);
                c.SetComputeIntParams(_shader, "_Window", middle.x, middle.y, was.x, was.y); c.SetComputeVectorParam(_shader, "_Set", set); c.SetComputeTextureParam(_shader, 0, "_In", _reach[_at]); _at = 1 - _at; c.SetComputeTextureParam(_shader, 0, "_Out", _reach[_at]); c.DispatchCompute(_shader, 0, N / 8, N / 8, 1); _middle = middle;
            }
            for (int i = 0; i < Most; i++)
            {
                var o = _crafts[i]; bool there = o != null && o.T != null; _out[i] = there ? o.T.localToWorldMatrix : Matrix4x4.identity; _boxLow[i] = there ? new Vector4(o.Lo.x, o.Lo.y, o.Lo.z, 1) : Vector4.zero; _boxHigh[i] = there ? new Vector4(o.Hi.x, o.Hi.y, o.Hi.z, o.New ? 1 : 0) : Vector4.zero; if (there) o.New = false;
            }
            c.SetComputeVectorParam(_shader, "_Set", set); c.SetComputeVectorParam(_shader, "_Level", new Vector4(level, 1 / (N * Metre), eye.x, eye.z)); c.SetComputeMatrixArrayParam(_shader, "_CraftOut", _out); c.SetComputeVectorArrayParam(_shader, "_CraftLow", _boxLow); c.SetComputeVectorArrayParam(_shader, "_CraftHigh", _boxHigh);
            c.SetComputeTextureParam(_shader, 1, "_In", _reach[_at]); c.SetComputeBufferParam(_shader, 1, "_Ages", _ages); c.DispatchCompute(_shader, 1, Most, 1, 1); UnityEngine.Graphics.ExecuteCommandBuffer(c);
        }
        // The four nearest vehicles. Each keeps its place in the list as long as it is near.
        private static void Look(Vector3 eye, float level)
        {
            if (Time.unscaledTime - _looked < 0.5f && Time.unscaledTime >= _looked) return; _looked = Time.unscaledTime; _near.Clear(); if (_kinds.Count > 2000) _kinds.Clear();
            var all = WorldForcesManager.Instance != null ? All(WorldForcesManager.Instance) : null; if (all == null) return;
            foreach (var f in all)
            {
                if (f == null || f.useRigidbody == null) continue; if (!_kinds.TryGetValue(f, out bool craft)) { var sub = f.GetComponentInParent<SubRoot>(); _kinds[f] = craft = f.GetComponent<Vehicle>() != null || sub != null && sub.isCyclops && sub.worldForces == f; }
                if (craft && f.gameObject.activeInHierarchy && Mathf.Abs(f.transform.position.y - level) < 60 && (f.transform.position - eye).sqrMagnitude < 150 * 150) _near.Add(f);
            }
            _near.Sort((a, b) => (a.transform.position - eye).sqrMagnitude.CompareTo((b.transform.position - eye).sqrMagnitude)); if (_near.Count > Most) _near.RemoveRange(Most, _near.Count - Most);
            for (int i = 0; i < Most; i++) if (_crafts[i] != null && !_near.Exists(f => f.useRigidbody.transform == _crafts[i].T)) _crafts[i] = null;
            foreach (var f in _near)
            {
                var t = f.useRigidbody.transform; if (Array.Exists(_crafts, c => c != null && c.T == t) || !Wakes.Box(f.useRigidbody, out var lo, out var hi)) continue; var more = new Vector3(0.3f / Mathf.Abs(t.lossyScale.x), 0.3f / Mathf.Abs(t.lossyScale.y), 0.3f / Mathf.Abs(t.lossyScale.z)); // some of the hull stands out of the shapes that collide
                _crafts[Array.IndexOf(_crafts, null)] = new Craft { T = t, Lo = lo - more, Hi = hi + more };
            }
        }
        private static readonly List<Material> _shared = new List<Material>(); private static readonly List<Renderer> _all = new List<Renderer>();
        private static void Skins(Craft c)
        {
            c.Looked = Time.time; c.Skins.Clear(); c.T.GetComponentsInChildren(false, _all);
            foreach (var r in _all) if ((r is MeshRenderer || r is SkinnedMeshRenderer) && r.enabled && !RayScene.IsIndoors(r)) { r.GetSharedMaterials(_shared); if (_shared.Exists(m => m != null && m.renderQueue < 2500)) c.Skins.Add(r); }
        }

        // ---- What keeps the rain off ----
        // The highest solid thing at every place, 64 m around the player, asked of the game's own collision shapes a few places a frame while anything is wet from rain.
        private static Texture2D _roof; private static readonly float[] _tops = Fill(); private static readonly Vector2Int[] _whose = new Vector2Int[R * R]; private static bool _roofs; private static int _next; private static NativeArray<RaycastCommand> _rays; private static NativeArray<RaycastHit> _hits;
        private const float Unknown = 1e4f; // counts as covered until it is known
        private static float[] Fill() { var a = new float[R * R]; for (int i = 0; i < a.Length; i++) a[i] = Unknown; return a; }
        private static void Roofs(Vector3 eye)
        {
            if (!_rays.IsCreated) { _rays = new NativeArray<RaycastCommand>(RoofsPerFrame, Allocator.Persistent); _hits = new NativeArray<RaycastHit>(RoofsPerFrame, Allocator.Persistent); }
            var corner = new Vector2Int(Mathf.FloorToInt(eye.x / RoofMetre) - R / 2, Mathf.FloorToInt(eye.z / RoofMetre) - R / 2); float top = eye.y + 60; int mask = 1 << LayerID.Default | 1 << LayerID.TerrainCollider;
            Vector2Int Cell(int i) { int x = i & (R - 1), y = i / R; return new Vector2Int(corner.x + ((x - corner.x) & (R - 1)), corner.y + ((y - corner.y) & (R - 1))); }
            for (int n = 0; n < RoofsPerFrame; n++) { var c = Cell((_next + n * 129) & (R * R - 1)); _rays[n] = new RaycastCommand(new Vector3((c.x + 0.5f) * RoofMetre, top, (c.y + 0.5f) * RoofMetre), Vector3.down, 160, mask); }
            bool was = Physics.queriesHitTriggers; Physics.queriesHitTriggers = false; RaycastCommand.ScheduleBatch(_rays, _hits, 16).Complete(); Physics.queriesHitTriggers = was;
            for (int n = 0; n < RoofsPerFrame; n++)
            {
                int i = (_next + n * 129) & (R * R - 1); var c = Cell(i); var hit = _hits[n]; var body = hit.collider != null ? hit.collider.attachedRigidbody : null; bool moves = body != null && !body.isKinematic;
                if (!moves) _tops[i] = hit.collider != null ? hit.point.y : -Unknown; else if (_whose[i] != c) _tops[i] = -Unknown; _whose[i] = c; // what drives or swims by is no roof
            }
            _next = (_next + RoofsPerFrame * 129) & (R * R - 1); _roof.SetPixelData(_tops, 0); _roof.Apply(false); _roofs = true;
        }
    }
}
