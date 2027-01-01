using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;
using UnityEngine.Rendering;

namespace Photic
{
    /// Draws the 3D world small, enlarges it with DLSS, and leaves everything after that (screen effects, HUD) at full size.
    ///
    /// The game's screen effects all sit on the main camera, and Unity gives them all the size of that camera. So:
    ///  1. The main camera draws into a small texture. Effects that belong to the world (water fog, sun shafts, glass) run there as usual.
    ///  2. Effects that come after enlarging are skipped there, but remembered in order. Switching them on and off stays the game's business.
    ///  3. A camera of ours, which draws nothing itself, comes right after it and before the HUD's: it enlarges the picture and runs the remembered effects on it.
    /// Between frames the main camera is a normal full-size one, so the rest of the game notices nothing.
    [DefaultExecutionOrder(31000)]
    public class Upscaler : MonoBehaviour
    {
        // In the order the game has them, everything from here on wants the finished, full-size picture.
        private static readonly string[] LateEffects =
        {
            "LensWater", "UnityEngine.PostProcessing.PostProcessingBehaviour", "ColorCorrection", "RadiationsScreenFX", "MapRoomCameraScreenFX",
            "TeleportScreenFX", "WarpScreenFX", "MesmerizedScreenFX", "CyclopsSmokeScreenFX", "TelepathyScreenFX", "EndSequenceWarpScreenFX",
            "RadialBlurScreenFX", "DamageScreenFX", "ExplosionScreenFX", "SonarScreenFX", "SonarVision", "NightVision"
        };
        private struct Late { public MonoBehaviour Effect; public Action<RenderTexture, RenderTexture> Run; }
        public enum With { Stretch, Dlss, Fsr }
        /// The built-in FSR 3 even if AMD's signed files are there. For the test that compares the two.
        public static bool OwnFsr;

        public static Upscaler Main { get; private set; }
        /// Share of the width and height that is drawn. 1 with DLSS: only smooths edges.
        public float Scale = 1; public With Method = With.Dlss; public bool On, Rebuild; public float Sharpness;
        /// Ray reconstruction is on: the light has to keep its grain, and has to bring guides along.
        public static bool Rebuilds => Rebuilding && Main._drawing && !OnlyLight;
        /// TRIAL(T-174) Ray reconstruction cleans only the traced light, at the size it is traced at; DLSS enlarges the picture.
        public const bool HalfSize = false; // the one line: true makes it the normal way, once the user has seen it
        public static bool OnlyLight = HalfSize, Enlarge = HalfSize, Calm = true; internal static bool CleansLight => Rebuilding && Main._drawing && OnlyLight;
        /// The same for the menu, which asks outside of the drawing.
        public static bool Rebuilding => Main != null && Main.On && Main.Rebuild && Main.Method == With.Dlss && Dlss.CanRebuild;
        private bool Smart => Method == With.Dlss ? Dlss.Works : Method == With.Fsr && Dlss.FsrWorks;
        public static bool Working => Main != null && Main._small != null;
        /// What enlarging costs on the card. Nothing while it does not run: the plugin keeps its last number.
        public static float Ms => Working && Main.Smart && Main.On && Settings.Upscaling.Int != 0 ? (float)Dlss.GetStats().GpuMs : 0;
        public string State => !Working ? "off" : $"{_small.width}x{_small.height} to {_large.width}x{_large.height}, {(!Smart ? "stretched" : Method == With.Dlss ? (_job.Rebuild != 0 ? "DLSS ray reconstruction" : "DLSS") : "FSR")}, {_late.Count} effects at full size";

        private Camera _main, _end; private Material _prepare; private CommandBuffer _commands, _copy;
        private RenderTexture _small, _depth, _motion, _large; private Dlss.Job _job; private RenderTexture _guide;
        private readonly List<Late> _late = new List<Late>(); private readonly Dictionary<MonoBehaviour, Late> _runners = new Dictionary<MonoBehaviour, Late>();
        private bool _drawing, _replaying, _inWboit, _reset = true; private int _index; private Vector2 _jitter; private Vector3 _lastEye; private Quaternion _lastLook;
        public RenderTexture DepthPicture => _depth; public RenderTexture MotionPicture => _motion;
        /// For tests: keeps the picture still, or turns its small shifts around.
        public float ExtraSharp; public static bool InMenu; // TRIAL(T-9)
        public bool NoJitter; public Vector2 JitterSign = -Vector2.one; public uint Model = 11; // K

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string name, int priority = Priority.Normal) => new HarmonyMethod(typeof(Upscaler), name) { priority = priority };
            foreach (var name in LateEffects)
            {
                var method = AccessTools.TypeByName(name)?.GetMethod("OnRenderImage", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method == null) Plugin.Log.LogWarning("no such screen effect: " + name); else h.Patch(method, prefix: Mine(nameof(SkipLate), Priority.First));
            }
            // The post effects ask the camera for the picture size. While they run late, that must be the full size.
            h.Patch(AccessTools.PropertyGetter(typeof(PostProcessingContext), "width"), postfix: Mine(nameof(FullWidth)));
            h.Patch(AccessTools.PropertyGetter(typeof(PostProcessingContext), "height"), postfix: Mine(nameof(FullHeight)));
            // Glass and other see-through things draw into two extra textures that must match the small picture. The HUD uses the same function, so only change it here.
            h.Patch(AccessTools.Method(typeof(WBOIT), "InitRenderTargets"), prefix: Mine(nameof(WboitBegin)), finalizer: Mine(nameof(WboitEnd)));
            h.Patch(AccessTools.Method(typeof(GraphicsUtil), nameof(GraphicsUtil.GetScreenSize)), postfix: Mine(nameof(ScreenSize)));
            h.Patch(AccessTools.Method(typeof(MotionBlurComponent), nameof(MotionBlurComponent.PopulateCommandBuffer)), prefix: Mine(nameof(BlurLater)));
            foreach (var get in typeof(TerrainPoolManager).GetMethods()) if (get.Name == nameof(TerrainPoolManager.Get)) h.Patch(get, postfix: Mine(nameof(TerrainMoves)));
        }

        /// Upscaling "Auto": the finest step that holds the target frame rate. Every change makes new pictures, which takes a moment, so it is slow to change its mind.
        /// Whether a finer step would still be fast enough can only be found out by trying (with a frame rate limit there is nothing to measure). A try that fails is not repeated soon, and each time later.
        public static class Auto
        {
            public static int Step { get; private set; } = 2; // 1 = Native to 4 = Performance, as in the setting
            private static float _time, _calm, _good, _wait = 20, _tried, _before; private static int _frames; private static bool _trying, _lowered;
            internal static void Begin() { if (_time == 0 && _calm == 0 && _good == 0) return; _time = _calm = _good = _before = 0; _frames = 0; _wait = 20; _trying = _lowered = false; Step = 2; }
            /// Every frame.
            internal static void Tick()
            {
                if (Settings.Upscaling.Int != 5) return; float ms = Time.unscaledDeltaTime;
                if (Time.timeScale == 0 || WaitScreen.IsWaiting || Player.main == null || ms > 0.25f) { _time = 0; _frames = 0; _calm = 4; return; } // menus, loading and hitches say nothing
                if (_calm > 0) { _calm -= ms; return; }
                _time += ms; _frames++; if (_time < 3) return; float rate = _frames / _time, wanted = Settings.TargetRate; float span = _time; _time = 0; _frames = 0;
                if (_lowered) { _lowered = false; if (rate < _before * 1.04f && Step > 1) { Go(Step - 1, rate, "a lower resolution did not help, so the graphics card is not what holds it up"); _good = -120; return; } }
                if (rate < wanted * 0.94f)
                {
                    _good = Mathf.Min(_good, 0); if (_trying) { _trying = false; _wait = Mathf.Min(_wait * 2, 600); }
                    if (_good < 0) { _good += span; return; } if (Step < 4) { _before = rate; _lowered = true; Go(Step + 1, rate, "too slow"); } return;
                }
                if (_trying && Time.unscaledTime - _tried > 12) { _trying = false; _wait = 20; } // the finer step holds
                _good += span; if (Step > 1 && _good > (rate > wanted * 1.45f ? 6 : _wait)) { _good = 0; _trying = true; _tried = Time.unscaledTime; Go(Step - 1, rate, "there may be room"); }
            }
            private static void Go(int step, float rate, string why) { Plugin.Log.LogInfo($"upscaling, auto: {Names[Step]} to {Names[step]} at {rate:0} fps ({why})"); Step = step; _calm = 2; Follow(); }
            internal static readonly string[] Names = { "Off", "Native", "Quality", "Balanced", "Performance" };
        }
        private static readonly float[] Scales = { 1, 1, 1 / 1.5f, 0.58f, 0.5f };
        /// Takes over the player's choice. DLSS itself starts the first time it is asked for.
        internal static void Follow()
        {
            if (Main != null && Main._change > 0) return; // asked again when that is done
            int at = Settings.Upscaling.Int; if (at == 5) at = Auto.Step; else Auto.Begin(); bool more = Settings.FrameGeneration.On; if (at == 0 && !more && !HdrOutput.On && Main == null) return;
            if (more && !FrameGen.Start()) more = false; if (more) FrameGen.Follow(Settings.FrameGeneration.Int);
            var with = at == 0 ? With.Stretch : Settings.UpscalingMethod.Int == 0 && Dlss.Start() ? With.Dlss : With.Fsr; // without an RTX card, FSR takes over by itself
            if (with == With.Fsr && !Dlss.StartFsr()) { Settings.Upscaling.Value = 0; ErrorMessage.AddMessage("Upscaling: FSR does not start on this PC."); return; }
            Create(); Main.Method = with; Main.Scale = Scales[at]; Main.Rebuild = at > 0 && Settings.Rebuild.On && Settings.ModeHere != 2 && with == With.Dlss && Dlss.StartRebuild(); FrameGen.On = more; Main.On = at > 0 || more || HdrOutput.On; // frame generation and HDR need the picture without HUD, which only the split has
        }

        public static Upscaler Create()
        {
            if (Main == null) { var o = new GameObject("Photic upscaler"); DontDestroyOnLoad(o); Main = o.AddComponent<Upscaler>(); }
            return Main;
        }
        private void Awake()
        {
            _prepare = new Material(Plugin.Shader<Shader>("UpscalePrepare.shader")) { hideFlags = HideFlags.HideAndDontSave };
            _commands = new CommandBuffer { name = "Photic upscaling" }; _copy = new CommandBuffer { name = "Photic depth and motion" };
            _end = gameObject.AddComponent<Camera>(); _end.cullingMask = 0; _end.clearFlags = CameraClearFlags.Nothing; _end.allowHDR = _end.allowMSAA = false; _end.useOcclusionCulling = false; _end.renderingPath = RenderingPath.Forward; _end.enabled = false;
        }
        private void OnEnable() { Application.onBeforeRender += Begin; Camera.onPreCull += Before; }
        private void OnDisable() { Application.onBeforeRender -= Begin; Camera.onPreCull -= Before; Stop(); }
        private void OnDestroy() { Stop(); FrameGen.Free(); SeeThrough.Free(); HdrOutput.Free(); Destroy(_prepare); if (Main == this) Main = null; }

        private void Stop()
        {
            HdrOutput.PutBack(); SeeThrough.PutBack();
            if (_main != null) { _main.targetTexture = null; _main.ResetProjectionMatrix(); _main.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _copy); }
            TextureSharpness.Set(0); _main = null; _drawing = false; _late.Clear(); _runners.Clear(); _end.enabled = false; _reset = true;
            foreach (var t in new[] { _small, _depth, _motion, _large }) if (t != null) { t.Release(); Destroy(t); }
            _small = _depth = _motion = _large = _guide = null;
        }
        private static RenderTexture Make(string name, int w, int h, RenderTextureFormat format, int depth = 0, bool write = false)
        {
            var t = new RenderTexture(w, h, depth, format, RenderTextureReadWrite.Linear) { name = name, enableRandomWrite = write, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            t.Create(); return t;
        }
        private static float Halton(int i, int b) { float f = 1, r = 0; for (; i > 0; i /= b) { f /= b; r += f * (i % b); } return r; }

        // After the game has finished moving everything, before any camera draws.
        private int _change; // pictures until NVIDIA's part starts again with the other network; until then the picture is only stretched
        private void Begin()
        {
            if (_change > 0) { if (--_change == 0) { Dlss.ChangeNetwork(); _reset = true; Follow(); } } else if (Rebuilding && Dlss.WrongNetwork) { Dlss.StopForNetwork(); _change = 20; }
            HdrOutput.Tick(); FrameGen.Tick(); Auto.Tick(); if (_drawing) Finish(false);           // the last picture was never finished: our camera did not get its turn
            // The scene behind the main menu goes the same way as the world: upscaling, smooth edges, screen effects at full size, HDR. The buttons have a camera of their own, which comes later, like the HUD's.
            var cam = Watch.Menu ? (InMenu ? Watch.Camera : null) : Player.main != null ? MainCamera.camera : null;
            if (!On || cam == null || !cam.isActiveAndEnabled) { if (_small != null || _main != null) Stop(); return; }
            if (cam != _main) { Stop(); _main = cam; }
            else if (cam.targetTexture != null) { Stop(); return; }   // someone else is taking a picture
            int W = Screen.width, H = Screen.height, w = Mathf.Max(64, Mathf.RoundToInt(W * Scale)) & ~1, h = Mathf.Max(64, Mathf.RoundToInt(H * Scale)) & ~1; // even, because our light is drawn at half size
            if (_small == null || _small.width != w || _small.height != h || _large.width != W || _large.height != H)
            {
                Stop(); _main = cam;
                _small = Make("Photic small", w, h, RenderTextureFormat.ARGBHalf, 24); _depth = Make("Photic depth", w, h, RenderTextureFormat.RFloat); _motion = Make("Photic motion", w, h, RenderTextureFormat.RGHalf);
                _depth.filterMode = FilterMode.Point; _large = Make("Photic large", W, H, RenderTextureFormat.ARGBHalf, 0, true);
                _job = new Dlss.Job { Color = _small.GetNativeTexturePtr(), Depth = _depth.GetNativeTexturePtr(), Motion = _motion.GetNativeTexturePtr(), Output = _large.GetNativeTexturePtr() };
                _copy.Clear();
                _copy.SetRenderTarget(_depth); _copy.DrawProcedural(Matrix4x4.identity, _prepare, 0, MeshTopology.Triangles, 3);
                _copy.SetRenderTarget(_motion); _copy.DrawProcedural(Matrix4x4.identity, _prepare, 1, MeshTopology.Triangles, 3);
                cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, _copy);
            }
            TextureSharpness.Set(Smart ? Mathf.Log(Scale, 2) + ExtraSharp : 0);
            cam.targetTexture = _small; cam.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            _end.depth = cam.depth + 0.5f; _end.enabled = true; HdrOutput.Begin(cam, _end, gameObject); if (!HdrOutput.Frame) SeeThrough.Begin(cam, _end, gameObject, false);
            // Jitter: shift the picture by part of a pixel, differently each frame, so that DLSS sees more detail over time.
            int phases = Mathf.Max(Rebuild && !OnlyLight ? 32 : 8, Mathf.CeilToInt(8 / (Scale * Scale))), i = _index++ % (OnlyLight && Calm ? phases | 1 : phases) + 1; // TRIAL(T-174) odd, so that every shift meets every one of the four pixels a traced point stands for
            _jitter = NoJitter || Illumination.Main != null && Illumination.Main.Reference || !Smart ? Vector2.zero : new Vector2(Halton(i, 2) - 0.5f, Halton(i, 3) - 0.5f);
            cam.ResetProjectionMatrix(); var p = cam.projectionMatrix; cam.nonJitteredProjectionMatrix = p;
            p.m02 += 2 * _jitter.x / w; p.m12 += 2 * _jitter.y / h; cam.projectionMatrix = p; cam.useJitteredProjectionMatrixForTransparentRendering = true;
            // A sudden jump (teleport, loading, scanner room camera): the memory of earlier pictures is worthless.
            var t = cam.transform; if ((t.position - _lastEye).sqrMagnitude > 25 || Quaternion.Angle(t.rotation, _lastLook) > 60) _reset = true;
            _lastEye = t.position; _lastLook = t.rotation; _late.Clear(); _blur = null; _drawing = true;
        }
        private void Before(Camera cam) { if (cam == _end && _drawing) Finish(true); else if (HdrOutput.IsLast(cam)) HdrOutput.End(); }
        /// The effects that run now make a picture for HDR.
        internal static bool Hdr => HdrOutput.Frame && Main != null && Main._replaying;

        private static readonly int DepthTexture = Shader.PropertyToID("_CameraDepthTexture"), MotionTexture = Shader.PropertyToID("_CameraMotionVectorsTexture");
        // Between the world and the HUD.
        private void Finish(bool show)
        {
            _drawing = false;
            _main.targetTexture = null; _main.ResetProjectionMatrix();   // a normal camera again. Blit to the screen would go to its texture otherwise
            if (!show) { HdrOutput.PutBack(); SeeThrough.PutBack(); return; }
            _commands.Clear();
            if (Smart)
            {
                _job.On = 1; _job.SmallW = (uint)_small.width; _job.SmallH = (uint)_small.height; _job.FullW = (uint)_large.width; _job.FullH = (uint)_large.height;
                _job.JitterX = _jitter.x * JitterSign.x; _job.JitterY = _jitter.y * JitterSign.y; _job.Reset = _reset ? 1u : 0; _job.Model = Model; _job.DeltaMs = Time.unscaledDeltaTime * 1000; _job.PreExposure = 1;
                _job.MotionX = -_small.width; _job.MotionY = - _small.height;
                _job.Fsr = Method != With.Fsr ? 0 : OwnFsr ? 2u : 1; _job.Nearest = _main.nearClipPlane; _job.Farthest = _main.farClipPlane; _job.Tall = _main.fieldOfView * Mathf.Deg2Rad; _job.Sharpness = Sharpness;
                var gi = Illumination.Main; var guides = Rebuild && !OnlyLight && Method == With.Dlss && Dlss.CanRebuild && gi != null && gi.HasGuides ? gi.Guides : null; _job.Rebuild = guides != null ? 1u : 0; _job.Preset = guides != null ? Dlss.Preset : 0;
                if (guides != null)
                {
                    if (guides[0] != _guide) { _guide = guides[0]; _job.Diffuse = guides[0].GetNativeTexturePtr(); _job.Specular = guides[1].GetNativeTexturePtr(); _job.Normals = guides[2].GetNativeTexturePtr(); _job.Hit = guides[3].GetNativeTexturePtr(); }
                    _job.ToView = _main.worldToCameraMatrix; _job.ToClip = GL.GetGPUProjectionMatrix(_main.projectionMatrix, true); // the camera's own again by now, without jitter
                }
                Dlss.Draw(_commands, ref _job, _small, _depth, _motion, _large, guides);
            }
            else _commands.Blit(_small, _large);
            bool again = _reset; _reset = false;
            _commands.SetGlobalTexture(DepthTexture, _depth); _commands.SetGlobalTexture(MotionTexture, _motion); // Unity's own are gone by now
            UnityEngine.Graphics.ExecuteCommandBuffer(_commands);

            RenderTexture from = _large; _replaying = true;
            try
            {
                BlurredLate = _blur != null && _blur.active && _blur.model.settings.shutterAngle > 0;
                if (BlurredLate)
                {
                    // The blur measures movement in dots of the motion texture, which is the small one.
                    var settings = _blur.model.settings; settings.shutterAngle *= (float)_large.width / _small.width;
                    var to = RenderTexture.GetTemporary(_large.width, _large.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                    _commands.Clear(); _blur.reconstructionFilter.ProcessImage(_blur.context, _commands, ref settings, from, to, _blur.context.materialFactory.Get("Hidden/Post FX/Motion Blur"));
                    UnityEngine.Graphics.ExecuteCommandBuffer(_commands); from = to;
                }
                foreach (var late in _late)
                {
                    if (late.Effect == null) continue;
                    var to = RenderTexture.GetTemporary(_large.width, _large.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                    late.Run(from, to);
                    if (from != _large) RenderTexture.ReleaseTemporary(from);
                    from = to;
                }
            }
            catch (Exception e) { Plugin.Log.LogError("a screen effect failed at full size, upscaling is off: " + e); On = false; }
            finally { _replaying = false; }
            bool hdr = HdrOutput.Frame; var shown = hdr ? HdrOutput.Show(from, _prepare, _large) : from;
            if (FrameGen.On && FrameGen.Works) FrameGen.Show(_main, shown, _depth, _motion, _large, _prepare, _jitter, again, hdr); else if (!hdr) UnityEngine.Graphics.Blit(from, (RenderTexture)null);
            if (from != _large) RenderTexture.ReleaseTemporary(from); SeeThrough.PutBack();
        }

        // ---- Patches ----
        // The game marks terrain and grass "never moves", also not when the camera does. Most of the picture would smear.
        private static void TerrainMoves(TerrainChunkPiece __result)
        {
            var r = __result != null ? __result.GetComponent<Renderer>() : null; if (r != null && r.motionVectorGenerationMode == MotionVectorGenerationMode.ForceNoMotion) r.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
        }
        /// The upscaler leaves this effect out now and runs it later, on the full picture. All patches in front of a method run, even
        /// when one of them has already skipped it, so every other patch of such an effect has to ask here first.
        internal static bool Later(MonoBehaviour effect) => Main != null && Main._drawing && !Main._replaying && Main._main != null && effect.gameObject == Main._main.gameObject;
        public bool BlurredLate { get; private set; } private MotionBlurComponent _blur; // the game's motion blur of this frame. On the small picture it would smear the grain that the upscaler is there to clean
        private static bool BlurLater(MotionBlurComponent __instance)
        {
            var m = Main; if (m == null || !m._drawing || m._main == null || __instance.context.camera != m._main) return true;
            m._blur = __instance; return false; // its commands are empty already
        }
        private static bool SkipLate(MonoBehaviour __instance, MethodBase __originalMethod, RenderTexture __0, RenderTexture __1)
        {
            var m = Main;
            if (!Later(__instance)) return true;
            if (!m._runners.TryGetValue(__instance, out var late))
                m._runners[__instance] = late = new Late { Effect = __instance, Run = (Action<RenderTexture, RenderTexture>)Delegate.CreateDelegate(typeof(Action<RenderTexture, RenderTexture>), __instance, (MethodInfo)__originalMethod) };
            m._late.Add(late);
            UnityEngine.Graphics.Blit(__0, __1);
            return false;
        }
        private static void FullWidth(ref int __result) { if (Main != null && Main._replaying) __result = Main._large.width; }
        private static void FullHeight(ref int __result) { if (Main != null && Main._replaying) __result = Main._large.height; }
        private static void WboitBegin() { if (Main != null) Main._inWboit = true; }
        private static Exception WboitEnd(Exception __exception) { if (Main != null) Main._inWboit = false; return __exception; }
        private static void ScreenSize(ref Vector2Int __result) { if (Main != null && Main._inWboit && Main._drawing) __result = new Vector2Int(Main._small.width, Main._small.height); }
    }
}
