using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Frame generation: between every two real frames the screen shows one to three worked out from both, by AMD's FSR or, on RTX 40 and newer, by NVIDIA's DLSS. Needs Photic.EarlyStart, which puts it between the
    /// game and the screen before the window opens. It gets the picture without HUD, so that the HUD itself is never smeared.
    public static unsafe class FrameGen
    {
        private const string Dll = "../../../BepInEx/plugins/PhoticUpscale"; // see NativeRays

        // Must match framegen.h.
        [StructLayout(LayoutKind.Sequential)]
        public struct Job
        {
            public IntPtr Depth, Motion, NoHud, Black, White; public float JitterX, JitterY, DeltaMs, Nearest, Farthest, Tall; public uint SmallW, SmallH, Reset, Debug;
            public Vector3 At, Up, Right, Forward; public float MotionX, MotionY, Gamma, HudWhite;
            public uint Extra, Nvidia; public Matrix4x4 ToClip, FromClip, ToBefore, FromBefore; // the matrices are only for NVIDIA
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct Stats { public uint Taken, Made, Prepared, Failed, LastError, On, Width, Height, Format, Buffers, Resized, Extra, ResetChain, ResetGame; }
        [DllImport(Dll)] private static extern void SNU_GetFrameStats(out Stats s);
        [DllImport(Dll)] private static extern IntPtr SNU_FrameJob(ref Job j);
        [DllImport(Dll)] private static extern IntPtr SNU_RenderEvent();
        [DllImport(Dll)] private static extern int SNU_StartMarker();
        // Must match screen_watch.h: pictures that went to the screen since the start.
        [StructLayout(LayoutKind.Sequential)] private struct Counts { public uint Real, Made, Plain, Seen; }
        [DllImport(Dll)] private static extern void SNU_GetShown(out Counts c);

        /// Wanted by the player. Only does something when Works.
        public static bool On; public static uint Debug;
        public static bool Works { get; private set; }
        public static string Why { get; private set; } = "not started";
        private static bool _tried, _running; private static IntPtr _event; private static ComputeShader _marker; private static CommandBuffer _commands;
        private static RenderTexture _depth, _motion, _noHud; private static IntPtr _noHudPtr; private static Job _job; private static int _frame;
        private static readonly int ColorId = Shader.PropertyToID("_Color"), DepthId = Shader.PropertyToID("_Depth"), MotionId = Shader.PropertyToID("_Motion"), OutputId = Shader.PropertyToID("_Output"), ShotId = Shader.PropertyToID("_Shot");

        [DllImport(Dll)] private static extern int SNU_CanMakeFrames();
        /// What the player chose: made frames for every real one, 0 = as many as the screen has room for. And who makes them.
        public static int Wanted = 1; public static bool Nvidia { get; private set; }
        private static int _extra = 1; private static float _time; private static int _frames; private static Matrix4x4 _clipBefore; private static Vector3 _eyeBefore;
        public static bool CanNvidia => MostNvidia > 0;
        /// Pictures NVIDIA's network may make here for every real one: 0 to 3, what card and driver say. Asking starts it, and then the network of ray reconstruction can no longer be changed.
        public static int MostNvidia { get { if (_askedNvidia) return _mostNvidia; if (!ExtraFiles.Has("nvngx_dlssg.dll") || !ExtraFiles.HasDlss) return 0; _askedNvidia = true; try { _mostNvidia = Dlss.Start() ? SNU_CanMakeFrames() : 0; } catch (Exception e) { Plugin.Log.LogInfo(e.Message); } Dlss.PrintLog(); return _mostNvidia; } }
        private static bool _askedNvidia; private static int _mostNvidia;
        /// Whether 3x or 4x with DLSS (made pictures 2 or 3) can't be had. Before NVIDIA has been asked, the card's name decides.
        internal static bool TooMany(int made) => _askedNvidia ? _mostNvidia < made : !ExtraFiles.Multi;
        /// Takes over the setting: off, FSR 2x, 3x, 4x, FSR Auto, DLSS 2x, 3x, 4x.
        internal static void Follow(int choice) { bool nvidia = choice >= 5 && CanNvidia; if (choice >= 5 && !nvidia && !_told) { _told = true; ErrorMessage.AddMessage(ExtraFiles.NvidiaCard && !(ExtraFiles.Has("nvngx_dlssg.dll") && ExtraFiles.HasDlss) ? "DLSS frame generation: its files are missing (F9, page Extra Files). FSR 2x is used instead." : "DLSS frame generation needs an RTX 40 series card or newer. FSR 2x is used instead."); } Nvidia = nvidia; Wanted = choice == 4 ? 0 : choice >= 5 ? nvidia ? Mathf.Min(choice - 4, MostNvidia) : 1 : choice; if (Wanted > 0) _extra = Wanted; }
        private static bool _told;
        // As many as fit into what the screen can show, up to what the player chose: more would never be seen, and cost real ones. Slow to change its mind, because every change is a small hitch.
        private static void Fit()
        {
            int limit = Wanted == 0 ? 3 : Wanted; _extra = Mathf.Min(_extra, limit); _time += Time.unscaledDeltaTime; _frames++; if (_time < 1.5f) return; float rate = _frames / _time, most = Mathf.Max(60, Screen.currentResolution.refreshRate); _time = 0; _frames = 0;
            while (_extra < limit && rate * (_extra + 2) <= most * 1.03f) _extra++; while (_extra > 1 && rate * (_extra + 1) > most * 1.2f) _extra--;
        }

        private static float _countedAt; private static Counts _counted; private static Vector2 _rates;
        /// Pictures per second, counted where they go to the screen: x = real ones, y = all. Zero: nothing to count, or not yet.
        public static Vector2 Shown
        {
            get
            {
                float t = Time.unscaledTime - _countedAt; if (!_running || t < 0.5f) return _running ? _rates : Vector2.zero; SNU_GetShown(out var c); float real = c.Real + c.Plain - _counted.Real - _counted.Plain, made = c.Made - _counted.Made;
                _rates = t < 3 ? new Vector2(real, real + made) / t : Vector2.zero; _countedAt = Time.unscaledTime; _counted = c; return _rates;
            }
        }
        // The game's Gamma option changes the whole picture, the world too, but only after the HUD is drawn. Without the same step the picture without HUD would differ from the real one at every point, all of it would be
        // taken for HUD, and every made picture would be a copy of the real one.
        private static GammaCorrection[] _gammas; private static Material _gamma; private static RenderTexture _noHudGamma;
        private static bool GammaLater(Camera main)
        {
            if (Mathf.Approximately(GammaCorrection.gamma, 1)) return false; if (_gammas == null || _gammas.Length == 0 && Time.frameCount % 100 == 0 || System.Array.Exists(_gammas, x => x == null)) _gammas = UnityEngine.Object.FindObjectsOfType<GammaCorrection>();
            foreach (var g in _gammas) if (g != null && g.isActiveAndEnabled && g.TryGetComponent<Camera>(out var c) && c != main && c.isActiveAndEnabled && c.targetTexture == null && c.depth >= main.depth) return true; return false;
        }

        public static Stats Get() { if (!_tried || _event == IntPtr.Zero) return default; SNU_GetFrameStats(out var s); return s; }
        public static bool Start()
        {
            if (_tried) return Works; _tried = true;
            try
            {
                _event = SNU_RenderEvent(); SNU_GetFrameStats(out var s);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) Why = "needs DirectX 12";
                else if (s.Taken == 0) Why = "starts with the next start of the game";
                else if (SNU_StartMarker() != 1) Why = "could not follow the game's drawing";
                else { Works = true; Why = "works"; _marker = Plugin.Shader<ComputeShader>("UpscaleMarker.compute"); _commands = new CommandBuffer { name = "Photic frame generation" }; }
            }
            catch (Exception e) { Why = e.Message; }
            Dlss.PrintLog(); Plugin.Log.LogInfo("frame generation: " + Why); return Works;
        }

        private static bool Textures(int w, int h, int W, int H)
        {
            if (_noHud != null && _noHud.width == W && _noHud.height == H && _depth.width == w && _depth.height == h) return false;
            Free();
            RenderTexture Make(string name, int a, int b, RenderTextureFormat f, RenderTextureReadWrite rw) { var t = new RenderTexture(a, b, 0, f, rw) { name = name, filterMode = FilterMode.Point }; t.Create(); return t; }
            _noHud = Make("Photic without HUD", W, H, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); _depth = Make("Photic depth, screen way up", w, h, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear); _motion = Make("Photic motion, screen way up", w, h, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear);
            _job = new Job { Depth = _depth.GetNativeTexturePtr(), Motion = _motion.GetNativeTexturePtr(), NoHud = _noHudPtr = _noHud.GetNativeTexturePtr() }; return true;
        }
        internal static void Free() { foreach (var t in new[] { _noHud, _noHudGamma, _depth, _motion }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } _noHud = _noHudGamma = _depth = _motion = null; }

        /// The finished picture without HUD goes to the screen through here. "spare" is any texture that can be written to; the marker wants one.
        internal static void Show(Camera cam, RenderTexture picture, RenderTexture depth, RenderTexture motion, RenderTexture spare, Material prepare, Vector2 jitter, bool reset, bool hdr)
        {
            reset |= Textures(depth.width, depth.height, picture.width, picture.height); _job.NoHud = hdr ? picture.GetNativeTexturePtr() : _noHudPtr;
            reset |= _frame != Time.frameCount - 1; _frame = Time.frameCount; // above: in HDR the plugin has its own picture (hdr.h), which reaches the screen through HdrOutput
            var t = cam.transform; _job.SmallW = (uint)depth.width; _job.SmallH = (uint)depth.height; _job.Reset = reset ? 1u : 0; _job.Debug = Debug; _job.DeltaMs = Time.unscaledDeltaTime * 1000;
            _job.Nearest = cam.nearClipPlane; _job.Farthest = cam.farClipPlane; _job.Tall = cam.fieldOfView * Mathf.Deg2Rad; _job.At = t.position; _job.Up = t.up; _job.Right = t.right; _job.Forward = t.forward;
            _job.JitterX = -jitter.x; _job.JitterY = jitter.y; _job.MotionX = -depth.width; _job.MotionY = depth.height; // to where it was, in pixels, down is positive
            Fit(); _job.Extra = (uint)_extra; _job.Nvidia = Nvidia ? 1u : 0;
            if (Nvidia)
            {
                // Everything as seen from the eye, or far from the middle of the world the numbers get too coarse.
                var toClip = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false); var world = toClip * cam.worldToCameraMatrix * Matrix4x4.Translate(t.position); var before = reset ? world : _clipBefore * Matrix4x4.Translate(t.position - _eyeBefore);
                _job.ToClip = toClip; _job.FromClip = toClip.inverse; _job.ToBefore = before * world.inverse; _job.FromBefore = world * before.inverse; _clipBefore = world; _eyeBefore = t.position;
            }
            bool gamma = !hdr && GammaLater(cam); var bare = gamma ? _noHudGamma : _noHud; // HdrOutput does the gamma itself
            if (gamma && bare == null) { bare = _noHudGamma = new RenderTexture(_noHud.descriptor) { name = "Photic without HUD, with gamma", filterMode = FilterMode.Point }; bare.Create(); if (_gamma == null) _gamma = new Material(ShaderManager.preloadedShaders.GammaCorrection); }
            if (gamma) _job.NoHud = bare.GetNativeTexturePtr(); _job.Gamma = gamma || hdr ? 1 / GammaCorrection.gamma : 1; bool see = SeeThrough.On; _job.Black = see ? SeeThrough.Black.GetNativeTexturePtr() : IntPtr.Zero; _job.White = see ? SeeThrough.White.GetNativeTexturePtr() : IntPtr.Zero; _job.HudWhite = HdrOutput.HudWhite;
            var c = _commands; c.Clear();
            if (!hdr) { c.SetGlobalTexture(ShotId, picture); c.SetRenderTarget(_noHud); c.DrawProcedural(Matrix4x4.identity, prepare, 4, MeshTopology.Triangles, 3); }
            c.SetGlobalTexture(ShotId, depth); c.SetRenderTarget(_depth); c.DrawProcedural(Matrix4x4.identity, prepare, 2, MeshTopology.Triangles, 3);
            c.SetGlobalTexture(ShotId, motion); c.SetRenderTarget(_motion); c.DrawProcedural(Matrix4x4.identity, prepare, 3, MeshTopology.Triangles, 3);
            Pane(c, cam, depth, prepare, jitter);
            // The screen gets the very same pixels, because what differs later is taken for HUD.
            if (see) SeeThrough.Ready(c, _marker, spare);
            if (!hdr) { c.SetGlobalTexture(ShotId, _noHud); c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); c.DrawProcedural(Matrix4x4.identity, prepare, 5, MeshTopology.Triangles, 3); }
            if (gamma) c.Blit(_noHud, bare, _gamma);
            c.IssuePluginEventAndData(_event, 3, SNU_FrameJob(ref _job));
            c.SetComputeTextureParam(_marker, 0, ColorId, bare); c.SetComputeTextureParam(_marker, 0, DepthId, _depth); c.SetComputeTextureParam(_marker, 0, MotionId, _motion); c.SetComputeTextureParam(_marker, 0, OutputId, spare);
            c.DispatchCompute(_marker, 0, 61, 53, 2); UnityEngine.Graphics.ExecuteCommandBuffer(c); _running = true;
        }
        private static readonly int PaneNowId = Shader.PropertyToID("_PhoticPaneNow"), PaneShownId = Shader.PropertyToID("_PhoticPaneShown"), PaneBeforeId = Shader.PropertyToID("_PhoticPaneBefore"), PaneTexId = Shader.PropertyToID("_PhoticPane");
        private static Renderer[] _panes = new Renderer[0]; private static PDA _pda; private static Matrix4x4[] _paneBefore = new Matrix4x4[0]; private static int _paneFrame; private static readonly RenderTargetIdentifier[] _both = new RenderTargetIdentifier[2]; private static readonly System.Collections.Generic.List<Material> _paneLooks = new System.Collections.Generic.List<Material>();
        /// The PDA's glowing pane is see-through, so depth and motion are those of the world behind it, and made pictures dragged its edge along with that. Where it is as good as solid it gets its own.
        private static void Pane(CommandBuffer c, Camera cam, RenderTexture depth, Material prepare, Vector2 jitter)
        {
            var pda = Player.main != null ? Player.main.GetPDA() : null; if (pda == null || !pda.isInUse) return;
            if (pda != _pda) { _pda = pda; _panes = System.Array.FindAll(pda.GetComponentsInChildren<Renderer>(true), r => r is MeshRenderer && System.Array.Exists(r.sharedMaterials, m => m != null && m.renderQueue >= 3000)); _paneBefore = new Matrix4x4[_panes.Length]; }
            var straight = cam.projectionMatrix; var shaken = straight; shaken.m02 += 2 * jitter.x / depth.width; shaken.m12 += 2 * jitter.y / depth.height; var view = cam.worldToCameraMatrix; bool follows = _paneFrame == Time.frameCount - 1; _paneFrame = Time.frameCount; bool first = true;
            for (int i = 0; i < _panes.Length; i++)
            {
                var r = _panes[i]; if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue; var at = GL.GetGPUProjectionMatrix(straight, false) * view * r.localToWorldMatrix;
                if (first) { first = false; c.SetGlobalTexture(ShotId, depth); _both[0] = _depth; _both[1] = _motion; c.SetRenderTarget(_both, _depth); }
                c.SetGlobalMatrix(PaneNowId, at); c.SetGlobalMatrix(PaneShownId, GL.GetGPUProjectionMatrix(shaken, false) * view * r.localToWorldMatrix); c.SetGlobalMatrix(PaneBeforeId, follows ? _paneBefore[i] : at); _paneBefore[i] = at;
                r.GetSharedMaterials(_paneLooks); for (int k = 0; k < _paneLooks.Count; k++) if (_paneLooks[k] != null && _paneLooks[k].renderQueue >= 3000) { c.SetGlobalTexture(PaneTexId, _paneLooks[k].mainTexture); c.DrawRenderer(r, prepare, k, 9); }
            }
        }
        /// Every frame, before anything is drawn. Stops when the last frame had no 3D picture, such as while loading.
        internal static void Tick() { if (_running && _frame < Time.frameCount - 1) { _running = false; GL.IssuePluginEvent(_event, 4); } }
    }
}
