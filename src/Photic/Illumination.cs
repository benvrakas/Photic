using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Adds traced light to the game's picture: right after the game has lit its surfaces, and before it draws the water fog.
    public class Illumination : MonoBehaviour
    {
        public enum View { Off, On, OnlyTracedLight, OnlyReflections }
        public static Illumination Main { get; private set; }

        private View _show = View.Off;
        public View Show { get => _show; set { _show = value; Adjust(); } }
        public int Bounces = 4;            // longest light path with path tracing
        private bool _voxels; // nothing is traced
        public static bool VoxelsBefore; private const float Indoors = 0.15f; // TRIAL(T-131): the game's even light instead of what the rays through the voxels find of water and sky
        private void Adjust()
        {
            bool off = _show == View.Off; Replaced.Set(!off); GlowLevels.Set(!off && Settings.GlowOn.On);
            bool old = _voxels && VoxelsBefore; Ambient.Set(off ? 1 : old ? Indoors : 0, off ? 1 : old ? Settings.OpenWater : 0, off || _voxels ? 1 : 0);
        }
        public float GlowBoost = 25f;      // how strongly glowing textures light things. The game's own values only had to look right on screen.
        public int Rays = 1;               // per half-size pixel
        public bool Check;                 // for tests: output measurements instead of light
        public float Brightest = 60;       // most that a single ray may add; lower is less grainy but too dark
        public int Test;                   // switches parts off for tests, see gi.hlsl
        public int HoldFrame = -1;         // for tests: every picture gets the same random numbers, those of this one
        /// Slow, nearly correct light to compare with: whole light paths, added up for as long as the camera stands still.
        public bool Reference { get => _reference; set { _reference = value && !_voxels; _framesSeen = 0; ReferencePictures = 0; } }
        public int ReferencePictures { get; private set; }
        private bool _reference;
        [Flags] public enum Sources { Glow = 1, Lamps = 2, Sun = 4, All = 7 }
        public Sources From = Sources.All; // for tests: which kinds of light count

        public RayScene Scene { get; private set; }
        public RenderTexture Surface { get; private set; } // the surfaces the current light belongs to: last frame's
        public RenderTexture Light { get; private set; }
        public RenderTexture Shine { get; private set; }   // reflected light; a = gloss
        public RayLamps Lamps { get; } = new RayLamps();
        public WaterFog Fog { get; private set; }
        public string LampInfo => $"{Lamps.Count} lamps ({Lamps.LeftOut} left out), sun {Lamps.SunColor} towards {Lamps.SunDir}, water takes {Lamps.Water.ToString("0.000")} per metre after the first {Lamps.ClearWater:0.0} m, night {Lamps.Night:0.00}, sun {Lamps.SunFade.ToString("0.000")}, colour with depth {Lamps.CastDepth:0.000}";

        private const CameraEvent When = CameraEvent.AfterLighting;
        private Material _material;
        private CommandBuffer _commands;
        private Camera _camera;
        private readonly RenderTexture[] _surfaces = new RenderTexture[2];
        private readonly IntPtr[] _surfacePtrs = new IntPtr[2];
        private IntPtr _lightPtr, _shinePtr;
        private RenderTexture _glow;
        private CommandBuffer _keep;                   // with path tracing: saves what glows by itself, before the game adds its lamps
        private static readonly int Glowing = Shader.PropertyToID("_PhoticGlowing");
        public RenderTexture GlowPicture { get; private set; } // what glows by itself; the fog needs it later in the frame. Null when it does not belong to this frame
        // Asking for a texture's pointer makes the main thread wait, and there is only one image per biome.
        private readonly System.Collections.Generic.Dictionary<int, IntPtr> _skies = new System.Collections.Generic.Dictionary<int, IntPtr>();
        private IntPtr Pointer(Texture t)
        {
            if (t == null) return IntPtr.Zero;
            if (!_skies.TryGetValue(t.GetInstanceID(), out var at)) _skies[t.GetInstanceID()] = at = t.GetNativeTexturePtr();
            return at;
        }
        private CommandBuffer _rays, _light; internal static bool Reorder;
        /// What is traced belongs to the frame it is shown in, and not to the one before.
        public static bool InFrame { get; private set; }
        private uint _frame;
        private int _recorded, _drawnIn = -1;          // which of the two surfaces is the newest, and the frame it belongs to
        private int _framesSeen;                       // surfaces recorded in a row, up to 2
        private View3D _last;                          // the camera of the newest surfaces
        private View3D _still;                         // where the reference started

        private struct View3D
        {
            public Vector4 Eye, Corner, Right, Down;   // from picture to world
            public Vector4 X, Y, Z;                    // from world to picture
            // Unity draws this camera upside down in memory, so the first row is the bottom of the picture.
            public View3D(Camera cam)
            {
                var p = cam.projectionMatrix; var t = cam.transform;
                Vector3 x = t.right, y = t.up, z = t.forward;
                Eye = t.position; Z = z;
                Corner = z + x * ((p.m02 - 1) / p.m00) + y * ((p.m12 - 1) / p.m11); Right = x * (2 / p.m00); Down = y * (2 / p.m11);
                X = x * (p.m00 / 2); X.w = (1 - p.m02) / 2;
                Y = y * (p.m11 / 2); Y.w = (1 - p.m12) / 2;
            }
        }

        // Far from the world's centre a camera at rest still trembles by a fraction of a millimetre, from rounding.
        private static bool Same(in View3D a, in View3D b) => (a.Eye - b.Eye).sqrMagnitude < 1e-5f && (a.Corner - b.Corner).sqrMagnitude + (a.Right - b.Right).sqrMagnitude + (a.Down - b.Down).sqrMagnitude < 1e-6f;

        public static Illumination Create()
        {
            if (Main != null) return Main;
            if (!NativeRays.Connect()) return null;
            var scene = RayScene.Create();
            Main = scene.gameObject.AddComponent<Illumination>();
            Main.Scene = scene;
            scene.AfterUpdate += Main.Prepare;
            if (NativeRays.Rays) Main.Show = View.On; else Main.Lighting = Mode.Voxel;
            return Main;
        }

        private void Awake()
        {
            _material = new Material(Plugin.Shader<Shader>("Illumination.shader")) { hideFlags = HideFlags.HideAndDontSave };
            _commands = new CommandBuffer { name = "Photic light" };
            _rays = new CommandBuffer { name = "Photic rays" }; _light = new CommandBuffer { name = "Photic light, of this frame" };
            _keep = new CommandBuffer { name = "Photic glow" };
            Fog = new WaterFog();
        }
        private void OnDisable() { Detach(); Wet.Off(); }

        /// The choices a player gets.
        public enum Mode { Original, PathTraced, Voxel }
        public Mode Lighting
        {
            get => _show == View.Off ? Mode.Original : _voxels ? Mode.Voxel : Mode.PathTraced;
            set
            {
                bool voxels = value == Mode.Voxel || value != Mode.Original && !NativeRays.Rays; _voxels = voxels; if (voxels) _reference = false;
                _framesSeen = 0; Show = value == Mode.Original ? View.Off : View.On; Adjust();
            }
        }
        /// All light comes from whole traced paths, the sun and every lamp with their shadows. The game's own lamps, highlights and even light are left out of the picture.
        public bool AllLight => _show != View.Off && !_voxels;
        internal int Picture => (int)_frame;
        public static string OtherReflections => Lens.State;
        public static bool KeepScreenSpace { set { Lens.KeepScreenSpace = value; Settings.Version++; } }
        private int _settings = -1;
        /// Set by the player's menu. Tests leave this off and set things themselves.
        public bool FollowSettings;
        private void Update()
        {
            if (Plugin.OnOff != null && !SettingsMenu.Typing && Plugin.OnOff.Value.IsDown()) { Settings.Off = !Settings.Off; ErrorMessage.AddMessage(Settings.Off ? "Photic is off" : "Photic is on"); }
            Ambient.Tick(1.5); Shader.SetGlobalFloat("_PhoticDense", Settings.Dense); Lens.Tick(); RawShine.Tick(); StandIns.Tick(); Afloat.Tick(); KickedUp.Tick();
            if (!FollowSettings || _settings == Settings.Version) return;
            _settings = Settings.Version; Upscaler.Follow();
            if (Lighting != (Mode)Settings.ModeHere) Lighting = (Mode)Settings.ModeHere; GlowLevels.Set(_show != View.Off && Settings.GlowOn.On);
            Bounces = Settings.Bounces.Int; Rays = Settings.Rays.Int; FullSize = Settings.RaySize.Int == 2; _third = Settings.RaySize.Int == 0; Brightest = Settings.Brightest; GlowBoost = Settings.GlowOn.On ? Settings.Glow * Settings.NormalGlow : 0;
            Fog.On = Settings.FogOn.On; Fog.SeeThrough = Settings.SeeThrough.On;
            Fog.With = WaterFog.Lit.Lamps | WaterFog.Lit.Glow | (Settings.SunShadows.On ? WaterFog.Lit.Shadows : 0);
            Adjust();
        }
        private void OnDestroy() { NativeRays.Forget(); Release(); Fog.Release(); Destroy(_material); if (Main == this) { Main = null; Ambient.Set(1, 1, 1); Ambient.Tick(0); Ambient.Tick(double.MaxValue); } }

        private void Detach() { if (_camera != null) { foreach (var c in new[] { _commands, _rays, _light }) _camera.RemoveCommandBuffer(When, c); _camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, _keep); } _camera = null; }
        /// For DLSS ray reconstruction: surface colour, shine colour, normal with roughness, distance of reflected things. Filled when HasGuides.
        internal readonly RenderTexture[] Guides = new RenderTexture[4]; public bool HasGuides { get; private set; } private readonly RenderTargetIdentifier[] _guideIds = new RenderTargetIdentifier[4];
        /// A ray for every pixel instead of one for every four.
        public bool FullSize; private bool _third; private const int ThirdFrom = 1080; // lines of the picture from which a third of them still shows every shape
        /// Ray reconstruction gets all of the grain, unsmoothed, but not the points far brighter than usual for their place: those are what the sparkle limit takes out elsewhere, and with them a base looked 18 % brighter (test "upscaled-base"). What is usual comes from this many frames.
        private const float RawMemory = 24;
        public RenderTexture Guide(int i) => Guides[i];
        private void FreeGuides() { HasGuides = false; for (int i = 0; i < 4; i++) if (Guides[i] != null) { Guides[i].Release(); Destroy(Guides[i]); Guides[i] = null; } }
        private void Release()
        {
            foreach (var t in new[] { _surfaces[0], _surfaces[1], Light, Shine, _glow }) if (t != null) { t.Release(); Destroy(t); }
            FreeGuides(); Surface = Light = Shine = _glow = GlowPicture = null; Sea.Forget(); Glass.Forget();
        }

        // Runs just before the player's camera draws. Lines up the commands that record this frame's surfaces and add the light that was
        // traced for the last frame's. Then packs up tracing for the new surfaces, which starts with the next frame (see NativeRays.Submit).
        private unsafe void Prepare(Camera cam)
        {
            if (_drawnIn == Time.frameCount && cam == _camera) return; // a second picture in one frame uses the same commands again
            _drawnIn = Time.frameCount;
            _commands.Clear(); _rays.Clear(); _light.Clear(); _keep.Clear(); GlowPicture = null; var now = new View3D(cam);
            Heavens.Paint(cam, now.Eye, now.Corner, now.Right, now.Down, now.X, now.Y, now.Z); Relief.Tick(cam); AirFog.Tick(cam, now.Eye, now.Corner, now.Right, now.Down, now.X, now.Y, now.Z);
            if (!isActiveAndEnabled || Show == View.Off || cam.actualRenderingPath != RenderingPath.DeferredShading) { _framesSeen = 0; Fog.Restart(); EffectLight.PutBack(); NearFog.PutBack(); Glass.Forget(); EyeShine.Off(); Wet.Off(); Pools.Off(); Replaced.Lamps(cam, false, null, true); return; }
            if (cam != _camera) { Detach(); _camera = cam; cam.AddCommandBuffer(When, _commands); cam.AddCommandBuffer(CameraEvent.BeforeLighting, _keep); _framesSeen = 0; Reorder = true; }
            Wet.Tick(cam, now.Eye, now.Corner, now.Right, now.Down); Pools.Tick(cam, now.Eye, now.Corner, now.Right, now.Down);
            // Rays from this frame's surfaces for this frame's picture. Without that, everything traced belongs to the last frame and is looked up through its camera.
            InFrame = NativeRays.InFrame && !Check; if (InFrame) NativeRays.Flush(); // the scene as it is now, before the rays

            int w = cam.pixelWidth, h = cam.pixelHeight;
            // Ray reconstruction wants a ray for every pixel, and its grain untouched. Otherwise one ray stands for four pixels unless the player asks for more.
            bool raw = Upscaler.Rebuilds && Show == View.On && !_reference && !Check; int step = raw || FullSize ? 1 : _third && h >= ThirdFrom && !_reference && !Check ? 3 : 2; _commands.SetGlobalFloat("_PhoticStep", step); _commands.SetGlobalVector("_PhoticSize", new Vector4(w / step, h / step, w, h)); _commands.SetGlobalFloat("_PhoticMatte", Settings.Matte); _commands.SetGlobalFloat("_PhoticSparkle", _reference || Check ? 0 : (float)Settings.Sparkle); _commands.SetGlobalFloat("_PhoticRaw", raw ? 1 : 0); HasGuides = false;
            if (Light == null || Light.width != w / step || Light.height != h / step)
            {
                Release();
                for (int i = 0; i < 2; i++)
                {
                    _surfaces[i] = new RenderTexture(w / step, h / step, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                    _surfaces[i].Create(); _surfacePtrs[i] = _surfaces[i].GetNativeTexturePtr();
                }
                Light = new RenderTexture(w / step, h / step, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Point };
                Light.Create(); _lightPtr = Light.GetNativeTexturePtr();
                Shine = new RenderTexture(Light.descriptor) { filterMode = FilterMode.Point };
                Shine.Create(); _shinePtr = Shine.GetNativeTexturePtr();
                _framesSeen = 0;
            }

            if (_reference && (_framesSeen == 0 || !Same(now, _still))) { ReferencePictures = 0; _framesSeen = 0; _still = now; }
            if (_reference) now = _still;
            // Once the camera stands still, the reference keeps using one recording of the surfaces, or swaying plants would blur it.
            bool hold = _reference && _framesSeen > 1;
            int lit = _recorded;                                       // the light belongs to these
            if (!hold) _recorded = 1 - _recorded;
            if (InFrame) lit = _recorded;
            var seen = InFrame ? now : _last; var c = InFrame ? _light : _commands;
            Surface = _surfaces[lit];

            if (!hold)
            {
                _commands.SetRenderTarget(_surfaces[_recorded]);
                _commands.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 3);
            }
            bool replaced = false;
            NativeRays.Time(c, NativeRays.Part.LightDrawing, false);
            if (_framesSeen > 0 && !Check)
            {
                c.SetGlobalTexture("_PhoticSurface", Surface);
                c.SetGlobalTexture("_PhoticLight", Light);
                c.SetGlobalTexture("_PhoticShine", Shine);
                c.SetGlobalFloat("_PhoticShineOn", _voxels ? 0 : 1);
                c.SetGlobalVector("_PhoticSize", new Vector4(w / step, h / step, w, h));
                c.SetGlobalFloat("_PhoticLate", InFrame ? 0 : 1);
                c.SetGlobalVector("_PhoticEye", now.Eye - seen.Eye);
                c.SetGlobalVector("_PhoticCorner", now.Corner);
                c.SetGlobalVector("_PhoticRight", now.Right);
                c.SetGlobalVector("_PhoticDown", now.Down);
                c.SetGlobalVector("_PhoticX", seen.X);
                c.SetGlobalVector("_PhoticY", seen.Y);
                c.SetGlobalVector("_PhoticZ", seen.Z);
                if (raw)
                {
                    if (Guides[0] == null || Guides[0].width != w || Guides[0].height != h)
                    {
                        FreeGuides(); var formats = new[] { RenderTextureFormat.ARGB32, RenderTextureFormat.ARGB32, RenderTextureFormat.ARGBHalf, RenderTextureFormat.RHalf };
                        for (int i = 0; i < 4; i++) { Guides[i] = new RenderTexture(w, h, 0, formats[i], RenderTextureReadWrite.Linear) { name = "Photic guide " + i, filterMode = FilterMode.Point }; Guides[i].Create(); _guideIds[i] = Guides[i]; }
                    }
                    c.SetRenderTarget(_guideIds, _guideIds[0]); c.DrawProcedural(Matrix4x4.identity, _material, 5, MeshTopology.Triangles, 3); HasGuides = true;
                }
                bool paths = replaced = AllLight && Show == View.On;
                if (paths)
                {
                    // The game's lamps draw into the same picture as the glow, so it has to be copied first.
                    if (_glow == null || _glow.width != w || _glow.height != h)
                    {
                        if (_glow != null) { _glow.Release(); Destroy(_glow); }
                        _glow = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point }; _glow.Create();
                    }
                    _keep.Blit(BuiltinRenderTextureType.CameraTarget, _glow);
                    c.SetGlobalTexture(Glowing, _glow); GlowPicture = _glow;
                }
                c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                c.DrawProcedural(Matrix4x4.identity, _material, paths ? 4 : (int)Show, MeshTopology.Triangles, 3);
            }
            Wildlife.Tick(now.Eye); if (_framesSeen > 0 && Show == View.On && !Check) Glitter.Draw(c, cam, Lamps, replaced);
            NativeRays.Time(c, NativeRays.Part.LightDrawing, true);

            Fog.Aim(now.Eye, now.Corner, now.Right, now.Down, seen.Eye, seen.X, seen.Y, seen.Z, now.X, now.Y, now.Z);
            Lamps.Whole = AllLight || _reference; Lamps.Update(now.Eye, Fog.On ? Fog.Map : null); if (Show == View.On && !Check) EyeShine.Draw(cam, Fog, Lamps, now.Eye, now.Corner, now.Right, now.Down, now.X, now.Y, now.Z); else EyeShine.Off(); LightChange.Tick(Lamps, now.Eye);
            Replaced.Lamps(cam, replaced, Lamps.WithShadows, Sea.TheirBeams); // the game's sun shafts read its shadow map
            fixed (NativeRays.Lamp* lamps = Lamps.Lamps)
            {
                var f = new NativeRays.Frame
                {
                    Width = (uint)Light.width, Height = (uint)Light.height, Index = HoldFrame >= 0 ? (uint)HoldFrame : _frame, Trace = _reference ? 3u : _voxels ? 2u : 4u, Bounces = _reference ? ReferencePictures : Bounces,
                    Rays = _reference ? 2 : Rays, GlowBoost = (From & Sources.Glow) != 0 ? GlowBoost : 0, Brightest = Brightest, Check = Check ? 1 : 0,
                    Eye = now.Eye, Corner = now.Corner, Right = now.Right, Down = now.Down,
                    PrevEye = _last.Eye, PrevX = _last.X, PrevY = _last.Y, PrevZ = _last.Z,
                    Water = Lamps.Water, SunDir = Lamps.SunDir, SunColor = Lamps.SunColor, SunFade = Lamps.SunFade, SunWet = Lamps.SunWet, Optics = new Vector4(Settings.Dense, 1 / Settings.Dense, _voxels ? 0 : Settings.Skin, Settings.SkinDeep), Panes = new Vector4(1 / Settings.Pane(Settings.BendCraft), 1 / Settings.Pane(Settings.BendBase), 1 / Settings.Pane(Settings.BendIn), Settings.Pane(Settings.BendIn)), Lamps = lamps,
                    Surface = _surfacePtrs[_recorded],
                    Memory = new Vector4(LightChange.Short(raw ? RawMemory : Settings.MemoryLight), LightChange.Short(raw ? Mathf.Min(RawMemory, 3) : Settings.MemoryDirect), LightChange.Short(raw ? RawMemory : Settings.MemoryShine), LightChange.Short(Settings.MemoryCache, 2)),
                    Strength = new Vector4(Settings.Bounced, Settings.Direct, Settings.Reflections, Settings.Least * Settings.NormalLeast),
                    Reach = new Vector4(Settings.RayDistance, Settings.BounceDistance, 0.045f * Settings.SunSoft * Mathf.Clamp(0.5f + 0.5f * Weather.Waves, 0.6f, 1.8f), RayScene.FadePictures), Waves = new Vector4(0, Settings.Leaves, 0.5f / step, raw ? 1 : 0),
                    TriangleBudget = (uint)Mathf.Max(1, raw ? 0 : Settings.Smoothing.Int) // stands for the number of smoothing steps here
                };
                f.Eye.w = Lamps.CastDepth; f.Right.w = Lamps.ClearWater; f.Down.w = Lamps.Night;
                f.SunColor.w = (Relief.Active ? 128 : 0) | (Relief.Varied ? 32768 : 0) | (Settings.BendRate.Int == 2 ? 512 : 0) | (Settings.Sparkle > 0 ? 1024 : 0) | (Settings.BendPlants.On ? 0 : 2048) | (Settings.BendNet.On ? 0 : 4096) | (Settings.Thrown.On ? 0 : 8192) | (_voxels ? 4194304 : 0) | Test | (raw || Settings.Smoothing.Int == 0 ? 4 : 0);
                f.Shine = _shinePtr;
                Ambient.Around(now.Eye, out var around, out var next, out var strength);
                strength *= Settings.Now(Settings.OpenWater, Lamps.Night); f.Sky = strength; Lamps.SkyShares = strength; f.SkyCube = Pointer(around); f.SkyCube2 = Pointer(next);
                f.Sky.w = _voxels ? 0 : 1;
                // Above water our own sky takes the place of those images. In a ship room, where the sea is switched off, it does not.
                Texture dome = Heavens.Working && Heavens.Painter.DomeReady && Lamps.SunFade.w > -1000 ? Heavens.Painter.Dome : null;
                if (dome != null) { f.SkyMap = Heavens.DomeAt; Color all = Heavens.Average; f.Air = new Vector4(Settings.Now(Settings.OpenWater, Lamps.Night), all.r * 0.03f, all.g * 0.07f, all.b * 0.09f); }
                if (_voxels && VoxelsBefore) f.Sky.x = f.Sky.y = f.Air.x = 0; // TRIAL(T-131)
                if ((From & Sources.Lamps) == 0) f.SunDir.w = 0;
                if ((From & Sources.Sun) == 0) f.SunColor.x = f.SunColor.y = f.SunColor.z = 0;
                f.PrevEye.w = _framesSeen > 0 && !Check ? 1 : 0;
                bool fog = !Check && Fog.Pack(now.Eye, ref f); f.Placed = Fog.Schools.Fill(now.Eye, Lamps.Night, out int placed); f.PlacedCount = (ulong)placed;
                var sea = Sea.Place(cam, Light.width, Light.height, !Check && !_reference, ref f);
                var glass = Glass.Place(cam, Light.width, Light.height, !Check && !_reference && AllLight && Settings.GlassOn.On, Fog, ref f);
                Scene.Trace(ref f, Light, _lightPtr, _surfaces[_recorded], Shine, fog ? Fog.Writes : null, sea, glass, dome, InFrame ? _rays : null);
                // Where the sea and the glass are has to be drawn before the rays, and all of it before the light is used.
                if (Reorder) { Reorder = false; foreach (var late in new[] { _rays, _light }) { cam.RemoveCommandBuffer(When, late); cam.AddCommandBuffer(When, late); } }
                Fog.Packed();
                if (_reference) ReferencePictures++;
            }
            _last = now; _frame++;
            _framesSeen = Math.Min(2, _framesSeen + 1);
        }
    }
}
