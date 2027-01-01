using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Wet surfaces that dry: the band that waves leave on bases, rocks and beaches, vehicles that came up out of the water, and everything under the open sky when it rains. TRIAL(T-89)
    /// Wet.compute keeps how high the sea reached lately around the player, and for a few points in the box around each vehicle how long they have been out of the water. Wet.shader then changes the game's own surface data
    /// (colour, shine, normals) before any light is worked out, so all light, rays and mirror images see the same. WetGlass.shader puts drops and streams on the outside of panes, over the finished picture of them. The game has no wetness at all, so off means that nothing is touched.
    public static class Wet
    {
        internal const int Most = 4; private const int N = 256, Cells = 64; private const float Metre = 0.4f, Usual = 30; // seconds it takes to dry at a setting of 1
        private class Craft { public Transform T; public Vector3 Lo, Hi; public List<Renderer> Skins = new List<Renderer>(); public float Looked = -9, Until; public bool New = true; public readonly HashSet<int> Panes = new HashSet<int>(); public Vector3 PaneLo, PaneHi; public float Tall = 1.5f, PaneTall, Soaked; public string Each = ""; }
        private static readonly AccessTools.FieldRef<WorldForcesManager, List<WorldForces>> All = AccessTools.FieldRefAccess<WorldForcesManager, List<WorldForces>>("m_AllForces");
        private static readonly Dictionary<WorldForces, bool> _kinds = new Dictionary<WorldForces, bool>(); private static readonly List<WorldForces> _near = new List<WorldForces>(); private static readonly Craft[] _crafts = new Craft[Most]; private static float _looked = -9;
        private static ComputeShader _shader; private static Material _material; private static ComputeBuffer _ages; private static readonly RenderTexture[] _reach = new RenderTexture[2]; private static int _at; private static bool _known; private static Vector2Int _middle;
        private static CommandBuffer _work, _draw; private static Camera _camera; private static bool _idle = true; private static float _rain, _soil, _pools; // how soaked hulls and walls are, sand and rock, and how full puddles are
        private static readonly int Who = Shader.PropertyToID("_WetWho"), Colour = Shader.PropertyToID("_WetColor"), Shine = Shader.PropertyToID("_WetShine"), Normal = Shader.PropertyToID("_WetNormal"), Number = Shader.PropertyToID("_WetNumber");
        private static readonly RenderTargetIdentifier[] Targets = { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer1, BuiltinRenderTextureType.GBuffer2 };
        private static readonly Matrix4x4[] _out = new Matrix4x4[Most], _into = new Matrix4x4[Most + 1]; private static readonly Vector4[] _low = new Vector4[Most + 1], _high = new Vector4[Most + 1], _boxLow = new Vector4[Most], _boxHigh = new Vector4[Most];
        private static Material _pane; private static CommandBuffer _panes; private static Texture3D _noise; private static RenderTexture _drops, _small, _after; private static readonly List<Glass.Outer> _outer = new List<Glass.Outer>(); private static readonly RenderTargetIdentifier[] _onPane = new RenderTargetIdentifier[2]; private static readonly int Behind = Shader.PropertyToID("_WetBehind"), OnPane = Shader.PropertyToID("_WetPane"); private const float PaneFar = 30;
        private static float _peak, _over; // panes: how soaked they were when the rain ended, and seconds since, at a setting of 1
        /// How soaked the open world is from rain, 0 to 1. Tests set it to skip the wait.
        public static float Rained { get => _rain; set { _rain = _soil = _pools = _peak = value; _over = 0; foreach (var c in _crafts) if (c != null) c.Soaked = value; } }
        /// For tests: panes with water on them in the last picture.
        public static int Panes { get; private set; }
        /// For tests: what is being done.
        public static string State { get { int n = 0, skins = 0; foreach (var c in _crafts) if (c != null) { n++; if (Time.time < c.Until) skins += c.Skins.Count; } return _idle ? "nothing to do" : $"{n} vehicles near, {skins} parts drawn into the mask, rain {_rain:0.00}, map {(_known ? "known" : "none")}, ground {_soil:0.00}, puddles {_pools:0.00}, {Panes} wet panes, roofs {(Roofs.Known ? "known" : "none")}"; } }
        /// For tests: main thread, last picture.
        public static float Ms { get; private set; }

        internal static void Off() { if (_camera != null && _draw != null) { _camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, _draw); _camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _panes); } WetWindow.Off(); _camera = null; Panes = 0; _known = false; _idle = true; }

        /// Just before the camera draws. corner, right, down: from picture to world, as in Illumination.
        internal static void Tick(Camera cam, Vector4 eye, Vector4 corner, Vector4 right, Vector4 down)
        {
            if (!Settings.WetOn.On || Settings.WetStrength <= 0) { if (_camera != null) Off(); return; }
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); if (_material == null) Begin(); if (!_drops.IsCreated()) { _drops.Create(); var c = new CommandBuffer(); c.SetRenderTarget(_drops); c.DrawProcedural(Matrix4x4.identity, _material, 2, MeshTopology.Triangles, 3); c.GenerateMips(_drops); UnityEngine.Graphics.ExecuteCommandBuffer(c); c.Release(); } // painted once, and again when the card lost it
            if (cam != _camera) { Off(); _camera = cam; cam.AddCommandBuffer(CameraEvent.BeforeLighting, _draw); cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _panes); _after = Glass.Where; }
            if (_after != Glass.Where) { _after = Glass.Where; cam.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _panes); cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _panes); } // the drops lie on the finished pane, so they come after everything of Glass.cs
            _draw.Clear(); _panes.Clear(); Panes = 0; var p = Player.main; float level = Sea.Working ? Sea.Level : Ocean.GetOceanLevel(), above = eye.y - level, dt = Mathf.Min(Time.deltaTime, 0.1f) / Mathf.Max(Settings.WetTime, 0.02f);
            float falls = Sea.Working ? Weather.Rain : 0, fell = falls > 0.02f ? Mathf.Min(Time.deltaTime, 0.1f) * (0.3f + falls) : 0; _rain = Mathf.Clamp01(_rain + (fell > 0 ? fell / 10 : -dt / Usual)); _soil = Mathf.Clamp01(_soil + (fell > 0 ? fell / 12 : -dt / (Usual * 5))); _pools = Mathf.Clamp01(_pools + (fell > 0 ? fell / 45 : -dt / (Usual * 8))); // the ground stays wet for minutes
            if (fell > 0) { _peak = _rain; _over = 0; } else _over += dt;
            bool sea = p == null || p.displaySurfaceWater, near = sea && above > -12 && above < 150; bool rained = _rain > 0 || _soil > 0; _idle = !near && !rained || above < -12; if (_idle) { _known = false; return; }
            float usual = Sea.Working ? 0.03f + 0.45f * Weather.Waves * Sea.NormalHeight : 0.12f; Look(eye, level); Water(eye, level, usual, dt, near && above < 60); if (rained) Roofs.Tick(eye, level);

            for (int i = 0; i <= Most; i++) { _low[i] = _high[i] = Vector4.zero; _into[i] = Matrix4x4.identity; }
            NativeRays.Time(_draw, NativeRays.Part.Wet, false); bool mask = false; var seat_ = Glass.Inside != null ? Glass.Inside.transform : p == null ? null : p.GetVehicle() != null ? p.GetVehicle().transform : p.GetCurrentSub() != null ? p.GetCurrentSub().transform : null;
            for (int i = 0; i < Most; i++)
            {
                var c = _crafts[i]; if (c == null || c.T == null) continue; var top = c.T.TransformPoint(new Vector3((c.Lo.x + c.Hi.x) / 2, c.Hi.y, (c.Lo.z + c.Hi.z) / 2)); c.Soaked = Mathf.Clamp01(c.Soaked + (fell > 0 && Roofs.Open(top) ? fell / 10 : -dt / Drop.Clear(c.Tall))); // its windows, by whether rain reaches it
                _into[i] = c.T.worldToLocalMatrix; _low[i] = c.Lo; _high[i] = c.Hi;
                Vector3 middle = c.T.TransformPoint((c.Lo + c.Hi) / 2); float half = Vector3.Scale(c.Hi - c.Lo, c.T.lossyScale).magnitude / 2; if (middle.y - half < level + usual * 2) c.Until = Time.time + Usual * 1.05f * Settings.WetTime;
                if (seat_ == c.T && Within(c, eye)) { _into[Most] = _into[i]; _low[Most] = c.Lo; _low[Most].w = 1; _high[Most] = c.Hi; continue; }
                if (Time.time > c.Until && _rain <= 0 || middle.y + half < level - 0.5f) continue;
                if (Time.time - c.Looked > 2 || Time.time < c.Looked) Skins(c);
                foreach (var r in c.Skins)
                {
                    if (r == null || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) continue; if (!mask) { mask = true; _draw.GetTemporaryRT(Who, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.R8, RenderTextureReadWrite.Linear); _draw.SetRenderTarget(Who); _draw.ClearRenderTarget(false, true, Color.clear); }
                    r.GetSharedMaterials(_shared); _draw.SetGlobalFloat(Number, i + 1); for (int k = 0; k < _shared.Count; k++) if (_shared[k] != null && _shared[k].renderQueue < 2500) _draw.DrawRenderer(r, _material, k, 1);
                }
            }
            if (p != null && p.currentEscapePod != null) { _into[Most] = p.currentEscapePod.transform.worldToLocalMatrix; _low[Most] = new Vector4(-3.5f, -3.5f, -3.5f, 1); _high[Most] = new Vector4(3.5f, 3.5f, 3.5f, 0); }
            if (!mask) _draw.SetGlobalTexture(Who, Texture2D.blackTexture);

            // What the player steers, and which way it faces.
            Ride.Tick(); var steered = seat_ != null ? Ride.Craft : null;
            var mine = steered != null ? Array.Find(_crafts, c => c != null && c.T == steered) : null; float clear = Drop.Clear(mine != null ? mine.Tall : 1.5f), metre = 0.5f;
            if (mine != null && mine.PaneTall > 0) metre = 0.5f * Mathf.Clamp(((mine.PaneHi.z - steered.InverseTransformPoint(eye).z) + (mine.PaneHi.x - mine.PaneLo.x) / 2) / 2 * steered.lossyScale.x, 0.6f, 1.6f); // half a radian on a pane as far away as this one is in front and beside, but near enough that single drops can be seen
            bool own = WetWindow.Tick(cam.transform.position, mine != null && (mine.Soaked > 0.2f || Time.time < mine.Until - (Usual - clear) * Settings.WetTime), mine != null && falls > 0.02f && Roofs.Open(steered.TransformPoint(new Vector3(0, mine.Hi.y, 0))) ? falls : 0, clear * Settings.WetTime, metre, mine != null && mine.PaneTall > 0 ? mine.PaneLo : -Vector3.one, mine != null && mine.PaneTall > 0 ? mine.PaneHi : Vector3.one);
            Lend(_material, eye, level, usual, near, falls); var m = _material; m.SetVector("_WetCorner", new Vector4(corner.x, corner.y, corner.z, usual)); m.SetVector("_WetRight", new Vector4(right.x, right.y, right.z, 1f / cam.pixelWidth)); m.SetVector("_WetDown", down);
            // The surfaces can't be read while they are written, so they are copied.
            _draw.GetTemporaryRT(Colour, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); _draw.Blit(BuiltinRenderTextureType.GBuffer0, Colour);
            _draw.GetTemporaryRT(Shine, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); _draw.Blit(BuiltinRenderTextureType.GBuffer1, Shine);
            _draw.GetTemporaryRT(Normal, cam.pixelWidth, cam.pixelHeight, 0, FilterMode.Point, RenderTextureFormat.ARGB2101010, RenderTextureReadWrite.Linear); _draw.Blit(BuiltinRenderTextureType.GBuffer2, Normal);
            _draw.SetRenderTarget(Targets, BuiltinRenderTextureType.CameraTarget); _draw.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 3);
            _draw.ReleaseTemporaryRT(Colour); _draw.ReleaseTemporaryRT(Shine); _draw.ReleaseTemporaryRT(Normal); if (mask) _draw.ReleaseTemporaryRT(Who); NativeRays.Time(_draw, NativeRays.Part.Wet, true);
            OnGlass(cam, eye, level, usual, near, falls, seat_, own ? steered : null);
            Ms = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }
        private static void Lend(Material m, Vector4 eye, float level, float usual, bool near, float falls)
        {
            bool rained = _rain > 0 || _soil > 0; m.SetVector("_WetEye", new Vector4(eye.x, eye.y, eye.z, 1f / _camera.pixelHeight)); m.SetVector("_WetCorner", new Vector4(0, 0, 0, usual)); m.SetVector("_WetSea", new Vector4(level, _known ? 1 / (N * Metre) : 0, Settings.WetStrength, near ? 1 : 0));
            m.SetVector("_WetRain", new Vector4(_rain, falls > 0.02f ? falls : 0, rained ? 1 / (Roofs.N * Roofs.Metre) : 0, Time.time % 1000)); m.SetVector("_WetGround", new Vector4(_soil, _pools, 1f / Roofs.N, Settings.WetGround.On ? 1 : 0));
            m.SetMatrixArray("_WetInto", _into); m.SetVectorArray("_WetLow", _low); m.SetVectorArray("_WetHigh", _high); m.SetBuffer("_WetAges", _ages); m.SetTexture("_WetReach", _reach[_at]); m.SetTexture("_WetDrops", _drops); m.SetTexture("_WetNoise", _noise);
        }
        // Drops and streams on the outside of panes. Only near ones that can be wet: in rain, by the waves, or on a vehicle that has not dried yet.
        private static void OnGlass(Camera cam, Vector4 eye, float level, float usual, bool near, float falls, Transform seat, Transform steered)
        {
            Glass.Outside(_outer, eye, PaneFar); if (_outer.Count == 0) return; bool begun = false; var home = Player.main != null && Player.main.GetCurrentSub() != null ? Player.main.GetCurrentSub().GetComponent<Base>() : null; var shine = Glass.Shine;
            foreach (var o in _outer)
            {
                int who = -1; if (o.Craft != null) { for (int i = 0; i < Most; i++) if (_crafts[i] != null && _crafts[i].T != null && (_crafts[i].T == o.Craft || o.Craft.IsChildOf(_crafts[i].T))) who = i; if (who < 0) continue; Learn(_crafts[who], o); }
                float clear = Drop.Clear(who >= 0 ? _crafts[who].Tall : o.On.bounds.size.y), soaked = who >= 0 ? _crafts[who].Soaked : Mathf.Clamp01(_peak - _over / clear);
                if (soaked <= 0 && (who >= 0 ? Time.time > _crafts[who].Until : !near || o.On.bounds.min.y > level + usual * 4 + 1.5f)) continue; bool within = o.Craft != null ? seat != null && (seat == o.Craft || o.Craft.IsChildOf(seat)) : home != null && home == o.Home;
                if (!begun)
                {
                    begun = true; Lend(_pane, eye, level, usual, near, falls); NativeRays.Time(_panes, NativeRays.Part.WetGlass, false); if (steered != null) WetWindow.Draw(_panes, _pane, cam.pixelWidth, cam.pixelHeight); else { _panes.SetGlobalTexture(WetWindow.View, Texture2D.blackTexture); _pane.SetTexture("_WetTrack", Texture2D.blackTexture); }
                    int w = Mathf.Max(cam.pixelWidth / 2, 1), h = Mathf.Max(cam.pixelHeight / 2, 1); if (_small == null || _small.width != w || _small.height != h) { if (_small != null) { _small.Release(); UnityEngine.Object.Destroy(_small); } _small = new RenderTexture(w, h, 0, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear) { name = "Photic, seen through drops", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave }; _small.Create(); }
                    _panes.Blit(BuiltinRenderTextureType.CameraTarget, _small); _panes.GenerateMips(_small); _panes.SetGlobalTexture(Behind, _small);
                    if (shine != null) { _onPane[0] = BuiltinRenderTextureType.CameraTarget; _onPane[1] = shine; _panes.SetRenderTarget(_onPane, BuiltinRenderTextureType.CameraTarget); } else _panes.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                }
                Panes++; _panes.SetGlobalVector(OnPane, new Vector4(who, o.Craft == null || within ? 1 : 0, within ? 1 : 0, steered != null && o.Craft != null && (o.Craft == steered || o.Craft.IsChildOf(steered)) ? 1 : 0)); _panes.SetGlobalVector("_WetOut", o.Out); _panes.SetGlobalVector("_WetGlass", new Vector4(soaked, Usual / clear, 0, 0)); foreach (int part in o.Parts) _panes.DrawRenderer(o.On, _pane, part, 0);
            }
            if (begun) { NativeRays.Time(_panes, NativeRays.Part.WetGlass, true); if (steered != null) WetWindow.Done(_panes); }
        }
        // The tallest pane of a vehicle, from its shape: how long water runs over it, and how far away it is. Only the glass counts: lamps and the whole hull can be in the same shape.
        private static void Learn(Craft c, Glass.Outer o)
        {
            var r = o.On; if (!c.Panes.Add(r.GetInstanceID())) return; var mesh = r is SkinnedMeshRenderer s ? s.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh; if (mesh == null) return; var to = c.T.worldToLocalMatrix * r.transform.localToWorldMatrix;
            foreach (int part in o.Parts)
            {
                if (part >= mesh.subMeshCount) continue; var b = mesh.GetSubMesh(part).bounds; Vector3 lo = Vector3.one * 1e6f, hi = -lo;
                for (int i = 0; i < 8; i++) { var p = to.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1))); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
                float tall = (hi.y - lo.y) * Mathf.Abs(c.T.lossyScale.y); c.Each += $" {r.name}[{part}] {tall:0.00}"; if (tall > c.PaneTall) { c.PaneTall = tall; c.Tall = tall; c.PaneLo = lo; c.PaneHi = hi; }
            }
        }
        /// For tests: the boxes and panes of the vehicles nearby, against the eye.
        public static string Sizes(Vector3 eye) => string.Join("; ", Array.FindAll(_crafts, c => c != null && c.T != null).Select(c => $"{c.T.name}: shapes {c.Lo:0.00} to {c.Hi:0.00}, panes{c.Each}, tallest {c.PaneLo:0.00} to {c.PaneHi:0.00}, {c.Tall:0.00} m high, clear after {Drop.Clear(c.Tall):0.0} s, eye {c.T.InverseTransformPoint(eye):0.00}, soaked {c.Soaked:0.00}"));
        private static void Begin()
        {
            _pane = new Material(Plugin.Shader<Shader>("WetGlass.shader")) { hideFlags = HideFlags.HideAndDontSave }; _panes = new CommandBuffer { name = "Photic wet glass" };
            const int fine = 64; var chance = new System.Random(5); var grains = new byte[fine * fine * fine]; chance.NextBytes(grains); _noise = new Texture3D(fine, fine, fine, TextureFormat.R8, false) { name = "Photic, chance numbers", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave }; _noise.SetPixelData(grains, 0); _noise.Apply(false, true); // for Lump in Wet.hlsl
            _drops = new RenderTexture(1024, 1024, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "Photic, drops of water", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            _shader = Plugin.Shader<ComputeShader>("Wet.compute"); _material = new Material(Plugin.Shader<Shader>("Wet.shader")) { hideFlags = HideFlags.HideAndDontSave }; _work = new CommandBuffer { name = "Photic, where water was" }; _draw = new CommandBuffer { name = "Photic wet surfaces" };
            _ages = new ComputeBuffer(Most * Cells, 4); var dry = new float[Most * Cells]; for (int i = 0; i < dry.Length; i++) dry[i] = 60; _ages.SetData(dry);
            for (int i = 0; i < 2; i++) { _reach[i] = new RenderTexture(N, N, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "Photic, how high the sea reached", enableRandomWrite = true, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear }; _reach[i].Create(); }
        }
        private static bool Within(Craft c, Vector3 at) { var l = c.T.InverseTransformPoint(at); return l.x > c.Lo.x && l.y > c.Lo.y && l.z > c.Lo.z && l.x < c.Hi.x && l.y < c.Hi.y && l.z < c.Hi.z; }

        // ---- Where water was ----
        private static void Water(Vector3 eye, float level, float usual, float dt, bool near)
        {
            if (!near) { _known = false; return; }
            var c = _work; c.Clear(); bool waves = Sea.Working && Sea.Shift != null; var middle = new Vector2Int(Mathf.FloorToInt(eye.x / Metre), Mathf.FloorToInt(eye.z / Metre)); var was = _known ? _middle : new Vector2Int(1 << 28, 1 << 28); var set = new Vector4(Metre, dt, usual, waves ? 1 : 0); _known = waves;
            if (waves)
            {
                c.SetComputeVectorParam(_shader, "_SeaSizes", Sea.Sizes); c.SetComputeTextureParam(_shader, 0, "_SeaShift", Sea.Shift); c.SetComputeTextureParam(_shader, 0, "_Calm", Calm.Map); c.SetComputeVectorParam(_shader, "_CalmAt", Calm.Place); c.SetComputeTextureParam(_shader, 0, "_Wake", Wakes.Working ? Wakes.Water : (Texture)Texture2D.blackTexture); c.SetComputeVectorParam(_shader, "_WakeAt", Wakes.Place); c.SetComputeVectorParam(_shader, "_FrothAt", Wakes.Drift);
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
                _crafts[Array.IndexOf(_crafts, null)] = new Craft { T = t, Lo = lo - more, Hi = hi + more, Soaked = Roofs.Open(t.TransformPoint(new Vector3((lo.x + hi.x) / 2, hi.y, (lo.z + hi.z) / 2))) ? _rain : 0 };
            }
        }
        private static readonly List<Material> _shared = new List<Material>(); private static readonly List<Renderer> _all = new List<Renderer>();
        private static void Skins(Craft c)
        {
            c.Looked = Time.time; c.Skins.Clear(); c.T.GetComponentsInChildren(false, _all);
            foreach (var r in _all) if ((r is MeshRenderer || r is SkinnedMeshRenderer) && r.enabled && !RayScene.IsIndoors(r)) { r.GetSharedMaterials(_shared); if (_shared.Exists(m => m != null && m.renderQueue < 2500)) c.Skins.Add(r); }
        }

        /// For Roofs.cs: the boxes of the vehicles nearby and of the lifepod, where no rain falls.
        internal static void Boxes(Vector3 eye, float level, Matrix4x4[] into, Vector4[] low, Vector4[] high)
        {
            Look(eye, level); for (int i = 0; i < Most; i++) { var c = _crafts[i]; if (c == null || c.T == null) { low[i].w = 0; continue; } into[i] = c.T.worldToLocalMatrix; low[i] = new Vector4(c.Lo.x, c.Lo.y, c.Lo.z, 1); high[i] = c.Hi; }
            var pod = EscapePod.main; low[Most].w = 0; if (pod != null) { into[Most] = pod.transform.worldToLocalMatrix; low[Most] = new Vector4(-3.5f, -3.5f, -3.5f, 1); high[Most] = new Vector4(3.5f, 3.5f, 3.5f, 0); }
        }
    }
}
