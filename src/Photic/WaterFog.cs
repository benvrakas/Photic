using System;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Water with its real colour and density at every point, lit by lamps, the sun and the traced light. See native/PhoticNative/volume.hlsl.
    /// Takes the place of the game's fog, sun shafts and lamp cones, for the player's own view only.
    public unsafe class WaterFog
    {
        [Flags] public enum Lit { Nothing = 0, Shadows = 1, Lamps = 2, Glow = 4, All = 7 }
        public bool On = true;
        public Lit With = Lit.All;
        public float LampStrength = 20, GlowStrength = 6;  // the game multiplies the sun in its fog by 70 as well
        public float Density = 1;                          // 1 = as the game
        public bool SeeThrough = true;                     // hand our fog to the game's see-through shaders
        internal readonly WaterMap Map = new WaterMap(); public string CompareMap() => Map.Compare(); public string WaterHere(Vector3 p) => Map.NameHere(p);
        public readonly FishSchools Schools = new FishSchools(); public readonly Floating Floats = new Floating();
        /// This frame's camera and the one the grid on the card was made for.
        internal struct Aimed { public Vector3 Eye; public Vector4 Depth, Move, X, Y, Z, LastX, LastY, LastZ; }
        private Aimed _aim; internal Aimed Aim_ => _aim;
        public bool Working => _working && On;
        public string State => $"map ready {Map.Ready}, worst {Map.WorstMs:0.00} ms in a frame, fog drawn {_drawn} times";

        private const int FitSize = 48; private int Wide = 160, High = 90, Deep = 128; // Volumetric Resolution
        private const float Near = 0.3f, Far = 300, Wider = 1.12f, FitAt = 60;
        private static readonly float[] LightCells = { 1.5f, 5, 16 };
        private RenderTexture _sumLight, _sumThrough, _fitLoss, _fitGlow, _lightHere;
        private IntPtr _sumLightPtr, _sumThroughPtr, _fitLossPtr, _fitGlowPtr, _lightHerePtr;
        private readonly Vector3[] _lightCorner = new Vector3[3]; private readonly bool[] _lightKnown = new bool[3];
        private Material _material; private bool _working; private int _packed; private uint _turn; private int _drawn;
        private readonly NativeRays.Volume* _params = (NativeRays.Volume*)Marshal.AllocHGlobal(sizeof(NativeRays.Volume));
        private readonly GCHandle[] _hold = new GCHandle[3];
        private static WaterFog _main;

        internal WaterFog() { _main = this; _material = new Material(Plugin.Shader<Shader>("VolumeFog.shader")) { hideFlags = HideFlags.HideAndDontSave }; }

        private readonly RenderTexture[][] _sets = new RenderTexture[3][]; private int _set = 1;
        private void Point() { _sumLightPtr = _sumLight.GetNativeTexturePtr(); _sumThroughPtr = _sumThrough.GetNativeTexturePtr(); _fitLossPtr = _fitLoss.GetNativeTexturePtr(); _fitGlowPtr = _fitGlow.GetNativeTexturePtr(); _lightHerePtr = _lightHere.GetNativeTexturePtr(); }
        internal void Restart() { _packed = 0; _working = false; for (int i = 0; i < 3; i++) _lightKnown[i] = false; }
        internal void Release()
        {
            PutBack(); Restart(); Rooms.Water(false); Schools.Release(); Floats.Release(); Plumes.PutBack(); Gas.PutBack(); EffectLight.PutBack(); NearFog.Release(); _beaming = false; DropBeams();
            foreach (var t in new[] { _sumLight, _sumThrough, _fitLoss, _fitGlow, _lightHere }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); }
            for (int i = 0; i < 3; i++) { if (i != _set && _sets[i] != null) foreach (var t in _sets[i]) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } _sets[i] = null; }
            _sumLight = _sumThrough = _fitLoss = _fitGlow = _lightHere = null; UnityEngine.Object.Destroy(_material); if (_main == this) _main = null;
        }
        private static RenderTexture Make(int w, int h, int d)
        {
            var t = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            if (d > 1) { t.dimension = TextureDimension.Tex3D; t.volumeDepth = d; }
            t.Create(); return t;
        }

        /// Fills in what the card needs for the next frame's fog. The result belongs to the camera of this frame. False when there is nothing to do.
        /// Call Packed once the plugin has it.
        private const float BareBeams = 0.4f; // how strong the beam of a light without a lamp is, against that of a lamp
        private float _nextLava, _lava; private bool _nearLava;
        internal bool Pack(Vector3 eye, ref NativeRays.Frame f)
        {
            Rooms.Water(On && Settings.RoomsOn.On); if (!On) { Restart(); return false; }
            Rooms.Learn(eye, Map); Map.Update(eye);
            var biomes = WaterBiomeManager.main; var water = biomes != null ? biomes.GetComponent<WaterscapeVolume>() : null;
            if (!Map.Ready || water == null) return false;
            // One set of textures for each resolution. They are kept, because materials that are out of use at the moment may still point to them, and an empty slot crashes the driver.
            int fine = Settings.FogFine.Int, wide = fine == 0 ? 112 : fine == 1 ? 160 : 240;
            if (wide != Wide) { _sets[_set] = new[] { _sumLight, _sumThrough, _fitLoss, _fitGlow, _lightHere }; _set = fine; var had = _sets[fine]; Wide = wide; High = wide * 9 / 16; Deep = fine == 0 ? 88 : fine == 1 ? 128 : 176; Restart(); _sumLight = had?[0]; if (had != null) { _sumThrough = had[1]; _fitLoss = had[2]; _fitGlow = had[3]; _lightHere = had[4]; Point(); } }
            if (_sumLight == null)
            {
                _sumLight = Make(Wide, High, Deep * 2); _sumThrough = Make(Wide, High, Deep); _fitLoss = Make(FitSize, FitSize * FitSize, 1); _fitGlow = Make(FitSize, FitSize * FitSize, 1); _lightHere = Make(Wide, High, Deep * 2); Point();
            }
            var at = _params; ref var v = ref *at;
            v.Across = (uint)Wide; v.Down = (uint)High; v.Deep = (uint)Deep; v.Turn = ++_turn;
            v.Depth = new Vector4(Near, Far, Wider, _packed > 0 && f.PrevEye.w > 0 ? 1 : 0);
            float air = Mathf.Lerp(1, water.aboveWaterDensityScale, (eye.y - water.aboveWaterMinHeight) / (water.aboveWaterMaxHeight - water.aboveWaterMinHeight));
            v.Fog = new Vector4(LampStrength * Settings.FogLamps, GlowStrength * Settings.FogGlow, water.scatteringPhase, air);
            var lamps = Illumination.Main.Lamps; at->Bare[0] = lamps.Bare0; at->Bare[1] = lamps.Bare1; *(float*)(at->Bare + 2) = BareBeams * Settings.FogBare;
            // Lava lights the water of its zones so far that everything there drowned in one bright veil (KI-90); the original has none. Changes over two seconds, so that a border is not seen.
            if (Time.unscaledTime >= _nextLava) { _nextLava = Time.unscaledTime + 0.5f; _nearLava = RegionFog.IsLava(Map.NameHere(eye)); }
            _lava = Mathf.MoveTowards(_lava, _nearLava ? 1 : 0, Time.unscaledDeltaTime * 0.5f); at->Rooms[14] = _lava * (1 - Settings.LavaAir);
            float night = Illumination.Main.Lamps.Night;
            Vector4 even = Shader.GetGlobalVector(ShaderPropertyID._UweTopAmbientColor); even *= Settings.Now(Settings.FogLight, night); v.Ambient = even; v.Clear = Clear;
            Vector4 sun = Shader.GetGlobalVector(ShaderPropertyID._UweFogLightColor); sun.w *= Settings.Now(Settings.FogSun, night) * Settings.Sun; float plain = sun.x * 0.2126f + sun.y * 0.7152f + sun.z * 0.0722f; sun = Vector4.Lerp(new Vector4(plain, plain, plain, sun.w), sun, Settings.WarmWater); v.Sun = sun;
            v.Tune = new Vector4(LightChange.Short(Settings.MemoryFog, 4), LightChange.Short(Settings.MemoryGrid, 4), Settings.Scatter, Settings.OwnGlow);
            v.Air = new Vector4(water.aboveWaterStartDistance, Density * Settings.Density * Settings.NormalThickness, water.sunAttenuation * Settings.SunDepth, (int)With | (LightChange.Short(Settings.MemoryFog, 4) >= Settings.MemoryFog - 0.01f ? 8 : 0) | (EffectLight.Wanted ? 16 : 0) | (Settings.WaterRate.On ? 32 : 0)); // 8: the light is steady, so the light grid may rest where the picture does not show it
            for (int i = 0; i < 3; i++)
            {
                var l = Map.Grids[i];
                Set(at->Water + i * 4, l.Corner, l.CellSize);
                float s = LightCells[i], half = WaterMap.Cells / 2 * s;
                var corner = new Vector3(Mathf.Floor(eye.x / s) * s - half, Mathf.Floor(eye.y / s) * s - half, Mathf.Floor(eye.z / s) * s - half);
                Set(at->Light + i * 4, corner, s);
                var by = (corner - _lightCorner[i]) / s;
                int* m = at->Moved + i * 4; m[0] = Mathf.RoundToInt(by.x); m[1] = Mathf.RoundToInt(by.y); m[2] = Mathf.RoundToInt(by.z); m[3] = _lightKnown[i] ? 0 : 1;
                _lightCorner[i] = corner; _lightKnown[i] = true;
                IntPtr* water3 = &_params->NewWater0; water3[i] = IntPtr.Zero;
                if (l.Fresh) { _hold[i] = GCHandle.Alloc(l.Data, GCHandleType.Pinned); water3[i] = _hold[i].AddrOfPinnedObject(); l.Fresh = false; }
            }
            v.Fit = new Vector4(FitSize, FitAt, 0, KickedUp.Fill(at->Clouds));
            v.SumLight = _sumLightPtr; v.SumThrough = _sumThroughPtr; v.FitLoss = _fitLossPtr; v.FitGlow = _fitGlowPtr; v.LightHere = _lightHerePtr; v.PointsOut = EffectLight.AnswerPtr; Silt.Fill(ref v, eye); Puffs.Fill(ref v, eye); Rooms.Fill(ref v, eye); EffectLight.Fill(ref v); _haze = Haze(eye); Shader.SetGlobalVector("_FarHaze", _haze); v.Other = new Vector4(Settings.OtherWater, Settings.DeepColor, _haze.x, _haze.y);
            f.Volume = _params;
            _packed++;
            return true;
        }
        /// The clearer water around the eye: metres to where its edge begins, how wide that is, how thick the water in it is against the usual. The first two metres of the slider bring it in, so that it does not jump at 0.
        private static Vector4 Clear => new Vector4(Settings.ClearSize, Settings.ClearEdge, Mathf.Lerp(1, Settings.ClearInside, Settings.ClearSize / 2), 0);
        private static void Set(float* to, Vector3 corner, float cell) { to[0] = corner.x; to[1] = corner.y; to[2] = corner.z; to[3] = cell; }
        /// For tests: our fog along the middle of the view, and what the table for see-through things makes of it.
        public string CompareTable(float x = 0.5f, float y = 0.5f)
        {
            if (!_working) return "no fog"; Color[] Get(RenderTexture t, int x, int y, int d) { var r = AsyncGPUReadback.Request(t, 0, x, 1, y, 1, 0, d); r.WaitForCompletion(); var c = new Color[d]; for (int i = 0; i < d; i++) { var h = r.GetData<ushort>(i); c[i] = new Color(Mathf.HalfToFloat(h[0]), Mathf.HalfToFloat(h[1]), Mathf.HalfToFloat(h[2]), Mathf.HalfToFloat(h[3])); } return c; }
            var light = Get(_sumLight, (int)(Wide * x), (int)(High * y), Deep * 2); var through = Get(_sumThrough, (int)(Wide * x), (int)(High * y), Deep); var dir = Watch.Camera.transform.forward; int n = FitSize; int C(float v) => Mathf.Clamp((int)((v * 0.5f + 0.5f) * n), 0, n - 1);
            int cx = C(dir.x), cy = C(dir.y), cz = C(dir.z); var loss = Get(_fitLoss, cx, cy * n + cz, 1)[0]; var glow = Get(_fitGlow, cx, cy * n + cz, 1)[0]; var s = new System.Text.StringBuilder($"table: loss {loss.r:0.0000} {loss.g:0.0000} {loss.b:0.0000}, clear {loss.a:0.0} m");
            foreach (float d in new[] { 3f, 6, 10, 15, 25, 40, 60, 100, 200 })
            {
                int z = Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(d / Near) / Mathf.Log(Far / Near) * Deep) - 1, 0, Deep - 1); float far = Near * Mathf.Pow(Far / Near, (z + 1f) / Deep); Color l = light[z], t = through[z];
                s.Append($"\n    {far:0.0} m: light ours"); for (int i = 0; i < 3; i++) s.Append($" {l[i]:0.0000}"); s.Append(", table"); for (int i = 0; i < 3; i++) s.Append($" {glow[i] / Mathf.Max(loss[i], 1e-6f) * (1 - Mathf.Exp(-loss[i] * Mathf.Max(0, far - loss.a))):0.0000}");
                s.Append("; left ours"); for (int i = 0; i < 3; i++) s.Append($" {t[i]:0.000}"); s.Append(", table"); for (int i = 0; i < 3; i++) s.Append($" {Mathf.Exp(-loss[i] * Mathf.Max(0, far - loss.a)):0.000}");
            }
            return s.ToString();
        }
        internal RenderTexture[] Writes => new[] { _sumLight, _sumThrough, _fitLoss, _fitGlow, _lightHere };
        /// The plugin has copied everything; new water no longer has to stay in place.
        internal void Packed() { for (int i = 0; i < 3; i++) if (_hold[i].IsAllocated) _hold[i].Free(); }

        /// The fog on the card belongs to the last frame's camera: tells the shader where that was, and where this one is.
        internal void Aim(Vector3 eye, Vector3 corner, Vector3 right, Vector3 down, Vector3 lastEye, Vector4 x, Vector4 y, Vector4 z, Vector4 nowX, Vector4 nowY, Vector4 nowZ)
        {
            _working = _packed > 1 && _sumLight != null;
            Floats.Tick(Working && Illumination.Main.Show != Illumination.View.Off, eye); NearFog.Tick(Working && SeeThrough && Illumination.Main.Show != Illumination.View.Off, eye, Sea.Above(eye), _fitLoss, _fitGlow); Plumes.Tick(Working && Illumination.Main.Show != Illumination.View.Off, eye);
            _aim = new Aimed { Eye = eye, Depth = new Vector4(Near, Far, Deep, Wider), Move = eye - lastEye, X = nowX, Y = nowY, Z = nowZ, LastX = x, LastY = y, LastZ = z };
            EffectLight.Tick(Working && Illumination.Main.Show != Illumination.View.Off, this); if (!_working) return;
            _material.SetTexture("_SumLight", _sumLight); _material.SetTexture("_SumThrough", _sumThrough);
            _material.SetVector("_VolumeDepth", new Vector4(Near, Far, Deep, Wider));
            _material.SetVector("_Corner", corner); _material.SetVector("_Right", right); _material.SetVector("_Down", down); _material.SetVector("_Move", eye - lastEye);
            _material.SetVector("_LastX", x); _material.SetVector("_LastY", y); _material.SetVector("_LastZ", z);
        }

        /// The haze that hides where the loaded world ends: the distance at which it starts, and how fast it thickens. At strength 1 it lets a fiftieth through at the edge, on top of what the water takes.
        /// Only for an eye under water: from above, the far sea would lose its depth. It comes in over the first metres down, or it would jump with every wave.
        private static Vector4 Haze(Vector3 eye)
        {
            float edge = ViewDistance.Edge, wide = Mathf.Clamp(Settings.FarHazeFrom, 1, edge), full = Settings.FarHaze * Mathf.SmoothStep(0, 1, Sea.Above(eye) / 3);
            return full > 0 ? new Vector4(edge - wide, 4 * full / (wide * wide * wide), 0, 0) : Vector4.zero;
        }
        private Vector4 _haze;
        /// For other shaders that want to look up our fog with WaterGrid.hlsl. False when there is none.
        private bool _beaming; private RenderTexture _beams, _beamsBy; // sunbeams of this frame, at half size: up to what is seen, and by distance. The sea is drawn after the fog and needs them too
        internal bool Lend(Material m)
        {
            if (!_working || !On || !SeeThrough) return false;
            m.SetTexture("_SeaBeams", _beaming ? _beams : (Texture)Texture2D.blackTexture); m.SetTexture("_SumLight", _sumLight); m.SetTexture("_SumThrough", _sumThrough); m.SetVector("_VolumeDepth", _aim.Depth); m.SetVector("_Move", _aim.Move); m.SetVector("_LastX", _aim.LastX); m.SetVector("_LastY", _aim.LastY); m.SetVector("_LastZ", _aim.LastZ);
            return true;
        }
        /// What Beams.hlsl needs, for the glass.
        internal void LendBeams(Material m)
        {
            bool rays = Sea.Net(out var net, out var at, out var far) && _beaming; m.SetTexture("_RippleMap", rays ? (Texture)net : NoNet); m.SetVector("_RippleAt", rays ? at : Vector4.zero); m.SetVector("_RippleFar", rays ? far : Vector4.zero);
            var lamps = Illumination.Main.Lamps; m.SetVector("_RippleSun", new Vector4(lamps.SunWet.x, lamps.SunWet.y, lamps.SunWet.z, lamps.SunFade.w));
        }
        private static Texture2DArray _noNet; internal static Texture2DArray NoNet { get { if (_noNet == null) { _noNet = new Texture2DArray(1, 1, 8, TextureFormat.RHalf, false) { name = "Photic no net" }; _noNet.Apply(false, true); } return _noNet; } }
        /// The same for a compute shader.
        internal bool Lend(ComputeShader c)
        {
            if (!_working || !On || !SeeThrough) return false;
            c.SetVector("_FarHaze", _haze); c.SetTexture(0, "_SumLight", _sumLight); c.SetTexture(0, "_SumThrough", _sumThrough); c.SetVector("_VolumeDepth", _aim.Depth); c.SetVector("_Move", _aim.Move); c.SetVector("_LastX", _aim.LastX); c.SetVector("_LastY", _aim.LastY); c.SetVector("_LastZ", _aim.LastZ);
            return true;
        }
        internal static bool TheirTables(out RenderTexture loss, out RenderTexture scatter, out RenderTexture glow) { loss = scatter = glow = null; var water = WaterBiomeManager.main; if (water == null || Theirs[0](water) == null) return false; loss = Theirs[0](water); scatter = Theirs[1](water); glow = Theirs[2](water); return true; }

        private void DropBeams() { if (_beamsBy != null) { _beamsBy.Release(); UnityEngine.Object.Destroy(_beamsBy); _beamsBy = null; } if (_beams != null) { _beams.Release(); UnityEngine.Object.Destroy(_beams); _beams = null; } }

        // ---- In place of the game's own ----
        private static bool Ours(Camera camera) => _main != null && _main.Working && Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off && camera == Watch.Camera;
        internal static void Install(Harmony h)
        {
            h.PatchAll(typeof(Apply)); h.PatchAll(typeof(ResetAfter)); h.PatchAll(typeof(ResetBefore)); Camera.onPreCull += NearFog.Others; Camera.onPreCull += EffectLight.Others; h.PatchAll(typeof(NoShafts)); h.PatchAll(typeof(NoCones)); h.PatchAll(typeof(NoHandCone));
        }

        // The game applies its fog with one full-screen draw, after solid things and the sky, before see-through things.
        // Other cameras (Cyclops hull cameras, map room, scanner pictures) keep the game's fog: our grid belongs to the player's view.
        /// Whether the game last said that the camera is inside a base or ship.
        public static bool Inside;
        [HarmonyPatch(typeof(WaterscapeVolume), nameof(WaterscapeVolume.RenderImage))]
        private static class Apply
        {
            private static bool Prefix(Camera camera, bool cameraInside, RenderTexture source, RenderTexture destination)
            {
                if (!Ours(camera)) return true;
                Inside = cameraInside; _main._material.SetFloat("_Inside", cameraInside && !Rooms.Known ? 1 : 0); _main._material.SetFloat("_RoomHaze", Rooms.HazeAbove); _main._material.SetTexture("_LightHere", _main._lightHere);
                // The original has no fog on the first metres. Ours has, but what glows keeps the brightness it has there.
                var gi = Illumination.Main; var glow = gi.GlowPicture; bool keep = glow != null; var clear = Clear;
                Shader.SetGlobalVector("_GlowZone", new Vector4(gi.Lamps.ClearHere, clear.x * (1 - clear.z), keep ? 1 : 0, 0));
                Shader.SetGlobalTexture("_Glow", keep ? glow : (Texture)Texture2D.blackTexture);
                // Sunbeams, at half size.
                Shader.SetGlobalFloat("_PhoticSteep", Sea.Steep);
                var m = _main._material; bool rays = Sea.Net(out var net, out var netAt, out var netFar) && Sea.Beams && gi.Lamps.SunDir.y < -0.05f;
                if (rays)
                {
                    var way = gi.Lamps.SunWet; m.SetTexture("_RippleMap", net); m.SetVector("_RippleAt", netAt); m.SetVector("_RippleFar", netFar); m.SetVector("_RippleSun", new Vector4(way.x, way.y, way.z, gi.Lamps.SunFade.w));
                    int w = source.width / 2, h = source.height / 2; if (_main._beams == null || _main._beams.width != w || _main._beams.height != h) { _main.DropBeams(); _main._beams = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Photic sunbeams" }; }
                    var raw = RenderTexture.GetTemporary(_main._beams.descriptor);
                    if (_main._beamsBy == null) _main._beamsBy = new RenderTexture(_main._beams.descriptor) { name = "Photic sunbeams by distance", filterMode = FilterMode.Bilinear };
                    UnityEngine.Graphics.Blit(null, raw, m, 1); UnityEngine.Graphics.Blit(raw, _main._beamsBy, m, 2); UnityEngine.Graphics.Blit(_main._beamsBy, _main._beams, m, 3);
                    RenderTexture.ReleaseTemporary(raw);
                }
                _main._beaming = rays;
                m.SetTexture("_BeamsBy", rays && _main._beamsBy != null ? _main._beamsBy : (Texture)Texture2D.blackTexture);
                UnityEngine.Graphics.Blit(source, destination, m, 0); // later blits of it draw the same
                _main.Floats.Draw(camera, destination, () =>
                {
                    var copy = RenderTexture.GetTemporary(source.width, source.height, 0, source.format, RenderTextureReadWrite.Linear); copy.filterMode = FilterMode.Bilinear;
                    if (destination != null) UnityEngine.Graphics.Blit(destination, copy); else UnityEngine.Graphics.Blit(source, copy, _main._material, 0);
                    return copy;
                }, _main._aim, _main._lightHere, _main._sumThrough);
                _main._drawn++;
                if (_main.SeeThrough) { _main.PointSeeThroughShadersAtOurs(); if (_swapped) NearFog.Make(camera, _main); }
                return false;
            }
        }

        // From here to the end of the frame the only readers of these globals are see-through and forward-drawn things: lighting has already run.
        // The game sets the matrix and the scale every frame, but the three textures and their size only once, and the sun's lighting reads
        // them too. So those must be put back. Above water the game's own values stay: there the shaders also mix in haze and the water line.
        private static readonly string[] Names = { "_UweExtinctionTexture", "_UweScatteringTexture", "_UweEmissiveTexture" };
        // Theirs are asked for afresh each time: the menu's water has tables of its own, which are gone once a world is loaded.
        private static readonly AccessTools.FieldRef<WaterBiomeManager, RenderTexture>[] Theirs = Array.ConvertAll(new[] { "extinctionTextureBlurred", "scatteringTextureBlurred", "emissiveTextureBlurred" }, n => AccessTools.FieldRefAccess<WaterBiomeManager, RenderTexture>(n));
        private static bool _swapped;
        private void PointSeeThroughShadersAtOurs()
        {
            var plane = Shader.GetGlobalVector(ShaderPropertyID._UweVsWaterPlane); if (_swapped || plane.w > 0) return;
            // Half in the water: from above, those shaders fog only what lies behind the surface; from below, everything, also a ship standing in the air.
            if (plane.w > -0.12f && Sea.Working) { plane.w = 0.001f; Shader.SetGlobalVector(ShaderPropertyID._UweVsWaterPlane, plane); return; }
            _swapped = true;
            // Their direction is in the camera's own space; the table is laid out in the world's.
            var table = Watch.Camera.cameraToWorldMatrix; table.SetColumn(3, new Vector4(0, 0, 0, 1));
            // Most shaders look up a direction, made settingsSampleDistance long. The sea surface seen from below looks up its own place in metres
            // instead. The table holds the same along a whole direction, so a long sample distance keeps both of them inside it.
            const float far = 150, reach = 0.45f / far; // directions land 0.45 from the middle of the table
            for (int r = 0; r < 3; r++) { for (int c = 0; c < 3; c++) table[r, c] *= reach; table[r, 3] = 0.5f; }
            Shader.SetGlobalFloat("settingsSampleDistance", far); // 0 in the game: it always looks at the camera's own position
            Shader.SetGlobalMatrix(ShaderPropertyID._UweCameraToVolumeMatrix, table);
            Shader.SetGlobalFloat("_UweVolumeTextureSlices", FitSize);
            Shader.SetGlobalFloat(ShaderPropertyID._UweExtinctionAndScatteringScale, 1);
            Shader.SetGlobalTexture(Names[0], _fitLoss); Shader.SetGlobalTexture(Names[1], Texture2D.blackTexture); Shader.SetGlobalTexture(Names[2], _fitGlow); // all light comes through the last one
        }
        private static void PutBack()
        {
            if (!_swapped) return;
            _swapped = false;
            var water = WaterBiomeManager.main; if (water != null && Theirs[0](water) != null) { for (int i = 0; i < 3; i++) Shader.SetGlobalTexture(Names[i], Theirs[i](water)); Shader.SetGlobalFloat("_UweVolumeTextureSlices", water.settingsTextureUpsampledSize); }
            Shader.SetGlobalFloat("settingsSampleDistance", 0);
        }
        // PostRender runs when the player's camera is done. PreRender is the safety net, should a camera ever stop halfway.
        [HarmonyPatch(typeof(WaterscapeVolume), nameof(WaterscapeVolume.PostRender))]
        private static class ResetAfter { private static void Postfix() { PutBack(); } }
        [HarmonyPatch(typeof(WaterscapeVolume), nameof(WaterscapeVolume.PreRender))]
        private static class ResetBefore { private static void Prefix() { PutBack(); } }

        // The game's beams stay only where we have none of our own: without our sea, or with God Rays off.
        [HarmonyPatch(typeof(WaterSunShaftsOnCamera), "OnRenderImage")]
        private static class NoShafts
        {
            private static bool Prefix(WaterSunShaftsOnCamera __instance, RenderTexture source, RenderTexture destination)
            {
                if (Sea.TheirBeams || !Ours(__instance.GetComponent<Camera>())) return true;
                UnityEngine.Graphics.Blit(source, destination); return false;
            }
        }
        // Lamps get real beams, so their painted cones go. LateUpdate switches them on again by itself.
        [HarmonyPatch(typeof(VFXVolumetricLight), nameof(VFXVolumetricLight.LateUpdate))]
        private static class NoCones { private static void Postfix(VFXVolumetricLight __instance) { if (__instance.volumRenderer != null && Ours(Watch.Camera)) __instance.volumRenderer.enabled = false; } }
        // The flashlight has a painted cone too, without that script.
        [HarmonyPatch(typeof(ToggleLights), "Update")]
        private static class NoHandCone { private static void Postfix(ToggleLights __instance) { if (__instance.lightsParent == null || !__instance.lightsParent.activeInHierarchy || __instance.GetComponentInParent<FlashLight>() == null) return; bool ours = Ours(Watch.Camera); foreach (Transform t in __instance.lightsParent.transform) if (t.TryGetComponent<MeshRenderer>(out var cone)) cone.enabled = !ours; } }
    }
}
