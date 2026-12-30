using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Real HDR on the screen, 10 bits with the PQ curve, instead of an 8-bit picture that Windows' Auto HDR stretches. See native/PhoticUpscale/hdr.h and docs/hdr.md.
    /// The 3D picture stays in half floats to the end, and bright light goes on up to what the screen can show. The HUD is laid over that picture (SeeThrough), so that see-through parts mix rightly.
    /// The game's own 8-bit screen buffer still gets an ordinary picture, for screenshots. What is drawn onto that afterwards (menus of mods) is laid over the HDR picture by the plugin.
    /// Loading screens, films and the main menu have no 3D picture of ours: they are shown as they are, at the brightness of white.
    public static class HdrOutput
    {
        private const string Dll = "../../../BepInEx/plugins/PhoticUpscale"; // see NativeRays

        // Must match hdr.h.
        [StructLayout(LayoutKind.Sequential)] private struct Job { public IntPtr Picture, NoHud, Plain; public float White, Peak; public uint Seed; public float Gamma; }
        [StructLayout(LayoutKind.Sequential)] public struct Stats { public uint Taken, On, ScreenHdr, Switched, Shown, Plain, Failed, LastError; public float ScreenPeak, ScreenWhole, ScreenDark, ScreenWhite; public uint Width, Height, Format, Pad; }
        [DllImport(Dll)] private static extern void SNU_GetHdr(out Stats s);
        [DllImport(Dll)] private static extern void SNU_SetHdr(int want, float paper, float peak, float dark, int pattern);
        [DllImport(Dll)] private static extern int SNU_AskScreen();
        [DllImport(Dll)] private static extern IntPtr SNU_HdrJob(ref Job j);
        [DllImport(Dll)] private static extern IntPtr SNU_RenderEvent();
        [DllImport(Dll)] private static extern int SNU_StartMarker();

        private static bool _there, _tried, _marking; private static int _frame = -1; private static Stats _now; private static IntPtr _event; private static ComputeShader _marker; private static int _shown;
        private static RenderTexture _picture, _bare, _plain, _gain; private static Job _job; private static Camera _last; private static CommandBuffer _commands; private static Material _prepare; private static RenderTexture _spare;
        private static readonly List<(Camera camera, int sees)> _blind = new List<(Camera, int)>(); private static readonly List<GammaCorrection> _gammas = new List<GammaCorrection>(); // the game's step for its Gamma option cuts off at white, so we do it
        private static readonly int ShotId = Shader.PropertyToID("_Shot"), ShowId = Shader.PropertyToID("_PhoticShow"), BareId = Shader.PropertyToID("_PhoticBare"), ColorId = Shader.PropertyToID("_Color"), DiffuseId = Shader.PropertyToID("_Diffuse"), SpecularId = Shader.PropertyToID("_Specular"), OutputId = Shader.PropertyToID("_Output"),
            RoomId = Shader.PropertyToID("_PhoticRoom"), GainId = Shader.PropertyToID("_PhoticGain"), HdrId = Shader.PropertyToID("_PhoticHdr"), BlackId = Shader.PropertyToID("_PhoticBlack"), WhiteId = Shader.PropertyToID("_PhoticWhite");

        /// The screen gets HDR now: the player wants it, Windows has it switched on for this monitor, and the game was started with it.
        public static bool On { get; private set; }
        /// This frame's 3D picture is being made for HDR.
        internal static bool Frame { get; private set; }
        public static Stats Get() => _now;
        /// In nits: the brightest the screen can do, white in an ordinary picture, and white in the HUD.
        public static float Peak => Film ? 1000 : Settings.HdrPeak >= 80 ? Settings.HdrPeak : _now.ScreenPeak >= 80 ? _now.ScreenPeak : 600;
        // As bright as Windows shows white, so that nothing gets darker than before, but with at least twice that left for highlights: some screens hardly go beyond white.
        public static float Paper => Film ? 203 : Settings.HdrPaper >= 40 ? Settings.HdrPaper : Mathf.Max(80, Mathf.Min(_now.ScreenWhite >= 80 ? _now.ScreenWhite : 250, Peak * 0.5f));
        public static float HudWhite => Film ? Paper : Paper * Settings.HdrHud;
        /// For recording: the usual levels of HDR video, white at 203 nits and highlights up to 1000, whatever this screen can do and whatever the player chose. The game has to be started with HDR output.
        public static bool Film;
        /// How many times brighter than white highlights may get.
        public static float Room => Frame ? Mathf.Pow(Mathf.Max(1, Peak / Paper), Settings.HdrShine) : 1;
        /// Two squares on the screen to adjust by: 1 for the peak, 2 for the darkest parts. The settings window shows them while those sliders are used.
        public static int Pattern;
        private static int _can = -1; private static float _asked = -10; private static bool? _stretch;
        /// 2 = the game's screen is in HDR, 1 = Windows could switch it on for a screen of this PC, 0 = no HDR screen. Asked at most every three seconds, and only while the settings window needs it.
        private static int Can
        {
            get
            {
                if (_can >= 0 && Time.unscaledTime - _asked < 3) return _can; _asked = Time.unscaledTime;
                try { _can = SNU_AskScreen(); SNU_GetHdr(out _now); } catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { _can = 0; }
                return _can;
            }
        }
        /// Why HDR output does nothing although it is switched on, and what helps. Null: it works, or is off.
        public static string State => Settings.Hdr.Int == 0 || On ? null
            : SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 ? "HDR needs DirectX 12, and the game runs on DirectX 11 now. Switch on DirectX 12 under Quality, then restart the game."
            : Can == 0 ? "Windows finds no HDR screen on this PC, so the picture stays ordinary."
            : Can == 1 ? "HDR is switched off in Windows for this screen. Press Win + Alt + B, or go to Windows Settings > System > Display > HDR." + (_now.Taken == 0 ? " Then restart the game." : " The game follows by itself.")
            : _now.Taken == 0 ? "Restart the game to start HDR." : "HDR starts in a moment.";
        /// For the settings window: what the screen gets now, and what the screen can do.
        public static string Info => (On ? $"Now: HDR (HDR10, 10 bits), {_now.Width} x {_now.Height}." : "Now: ordinary picture (SDR, 8 bits).")
            + (Can == 2 ? $" This screen is in HDR and reports up to {_now.ScreenPeak:0} nits." : Can == 1 ? " An HDR screen was found, but Windows has HDR switched off for this one." : " No HDR screen found.");
        /// Windows' Auto HDR brightens ordinary pictures by guessing. Read from its own list; it leaves a picture alone that is HDR already.
        public static bool WindowsStretches
        {
            get
            {
                if (_stretch.HasValue) return _stretch.Value; _stretch = false;
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                    {
                        int Of(string name) { var m = System.Text.RegularExpressions.Regex.Match(k?.GetValue(name) as string ?? "", @"AutoHDREnable=(\d+)"); return m.Success ? int.Parse(m.Groups[1].Value) : -1; }
                        int own = Of(BepInEx.Paths.ExecutablePath), all = Of("DirectXUserGlobalSettings"); _stretch = own >= 0 ? (own & 1) == 1 : all == 1;
                    }
                }
                catch (Exception e) { Plugin.Log.LogInfo("Auto HDR: could not ask Windows: " + e.Message); }
                return _stretch.Value;
            }
        }

        internal static void Install() { Application.onBeforeRender += Tick; }
        /// Every frame, before anything is drawn.
        internal static void Tick()
        {
            if (_frame == Time.frameCount) return; _frame = Time.frameCount;
            if (!_tried) { _tried = true; try { SNU_GetHdr(out _now); _there = _now.Taken > 0; if (_there) Plugin.Log.LogInfo($"HDR output: the screen is in {(_now.ScreenHdr == 1 ? "HDR" : "SDR")}, up to {_now.ScreenPeak:0} nits, Windows shows white with {_now.ScreenWhite:0}"); } catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { } }
            if (!_there) return; SNU_GetHdr(out _now); SNU_SetHdr(Film ? 2 : Settings.Hdr.Int, Paper, Peak, Film ? 0 : Settings.HdrDark, Pattern); if (_now.On == 1 == On) return;
            On = _now.On == 1; Dlss.PrintLog(); if (Illumination.Main != null && Illumination.Main.FollowSettings) Upscaler.Follow();
        }

        private static bool Ready()
        {
            if (_marking) return _marker != null; _marking = true;
            if (SNU_StartMarker() != 1) { Plugin.Log.LogWarning("HDR output: could not follow the game's drawing, so the 3D picture stays at the brightness of white"); return false; }
            _event = SNU_RenderEvent(); _marker = Plugin.Shader<ComputeShader>("UpscaleMarker.compute"); _shown = _marker.FindKernel("Shown"); _commands = new CommandBuffer { name = "Photic HDR output" }; return true;
        }
        private static void Textures(int w, int h)
        {
            if (_picture != null && _picture.width == w && _picture.height == h) return; Free();
            RenderTexture Make(string name, RenderTextureFormat f, RenderTextureReadWrite rw) { var t = new RenderTexture(w, h, 0, f, rw) { name = "Photic HDR, " + name, filterMode = FilterMode.Point }; t.Create(); return t; }
            _picture = Make("picture", RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); _bare = Make("without HUD", RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); _plain = Make("for an ordinary screen", RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); _gain = Make("brighter than white", RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear); _gain.filterMode = FilterMode.Bilinear;
            _job = new Job { Picture = _picture.GetNativeTexturePtr(), NoHud = _bare.GetNativeTexturePtr(), Plain = _plain.GetNativeTexturePtr() };
        }
        internal static void Free() { foreach (var t in new[] { _picture, _bare, _plain, _gain }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } _picture = _bare = _plain = _gain = null; }

        /// Before the cameras draw: the HUD's own cameras see nothing in this frame, their copies draw it (SeeThrough). "end" is the camera that finishes the 3D picture.
        internal static void Begin(Camera main, Camera end, GameObject owner)
        {
            PutBack(); if (!On || !Ready()) return; Textures(Screen.width, Screen.height);
            if (_last == null) { var o = new GameObject("Photic HDR, last"); o.transform.parent = owner.transform; _last = o.AddComponent<Camera>(); _last.cullingMask = 0; _last.clearFlags = CameraClearFlags.Nothing; _last.allowHDR = _last.allowMSAA = false; _last.useOcclusionCulling = false; _last.renderingPath = RenderingPath.Forward; }
            float top = end.depth; SeeThrough.Begin(main, end, owner, true);
            foreach (var c in SeeThrough.Hud) { _blind.Add((c, c.cullingMask)); c.cullingMask = 0; if (c.TryGetComponent<GammaCorrection>(out var g) && g.enabled) { g.enabled = false; _gammas.Add(g); } top = Mathf.Max(top, c.depth); }
            _last.depth = top + 1; _last.enabled = true; Frame = true;
        }
        /// Every camera draws to the screen again, as the rest of the game expects it.
        internal static void PutBack() { foreach (var b in _blind) if (b.camera != null) b.camera.cullingMask = b.sees; _blind.Clear(); foreach (var g in _gammas) if (g != null) g.enabled = true; _gammas.Clear(); if (_last != null) _last.enabled = false; Frame = false; }
        internal static bool IsLast(Camera c) => Frame && c == _last;

        /// The finished 3D picture, and the HUD laid over it. Gives back the one without.
        internal static RenderTexture Show(RenderTexture picture, Material prepare, RenderTexture spare)
        {
            _prepare = prepare; _spare = spare; prepare.SetVector(ShowId, new Vector4(Paper / HudWhite, Dither.Wanted ? 1 : 0, 1 / GammaCorrection.gamma, 0)); var c = _commands; c.Clear();
            c.SetGlobalTexture(ShotId, picture); c.SetRenderTarget(_bare); c.DrawProcedural(Matrix4x4.identity, prepare, 6, MeshTopology.Triangles, 3);
            if (SeeThrough.On) { c.SetGlobalTexture(ShotId, _bare); c.SetGlobalTexture(BlackId, SeeThrough.Black); c.SetGlobalTexture(WhiteId, SeeThrough.White); c.SetRenderTarget(_picture); c.DrawProcedural(Matrix4x4.identity, prepare, 8, MeshTopology.Triangles, 3); } else c.CopyTexture(_bare, 0, 0, _picture, 0, 0);
            UnityEngine.Graphics.ExecuteCommandBuffer(c); return _bare;
        }
        /// After the HUD.
        internal static void End()
        {
            PutBack(); if (_prepare == null) return; _prepare.SetTexture(BareId, _bare); Dither.Give(_prepare); _job.White = HudWhite; _job.Peak = Peak; _job.Seed = (uint)Time.frameCount; _job.Gamma = 1 / GammaCorrection.gamma; var c = _commands; c.Clear();
            c.SetGlobalTexture(ShotId, _picture); c.SetRenderTarget(_plain); c.DrawProcedural(Matrix4x4.identity, _prepare, 7, MeshTopology.Triangles, 3);
            c.SetGlobalTexture(ShotId, _plain); c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); c.DrawProcedural(Matrix4x4.identity, _prepare, 5, MeshTopology.Triangles, 3); // the very same pixels: what differs later was drawn on top
            c.IssuePluginEventAndData(_event, 5, SNU_HdrJob(ref _job));
            c.SetComputeTextureParam(_marker, _shown, ColorId, _picture); c.SetComputeTextureParam(_marker, _shown, DiffuseId, _bare); c.SetComputeTextureParam(_marker, _shown, SpecularId, _plain); c.SetComputeTextureParam(_marker, _shown, OutputId, _spare);
            c.DispatchCompute(_marker, _shown, 61, 53, 3); UnityEngine.Graphics.ExecuteCommandBuffer(c);
        }

        // ---- For the tone curve ----
        /// Where the curve is drawn: the picture for an ordinary screen, and next to it how much brighter each point may get.
        internal static void Curve(Texture from, RenderTexture to, Material m) { m.SetFloat(RoomId, Room); UnityEngine.Graphics.SetRenderTarget(new[] { to.colorBuffer, _gain.colorBuffer }, to.depthBuffer); UnityEngine.Graphics.Blit(from, m, 1); }
        /// late: the curve comes only now. done: it has been drawn, with Curve above.
        internal static void Last(Material m, bool late, bool done) { m.SetFloat(RoomId, late ? Room : 1); m.SetFloat(HdrId, !Upscaler.Hdr ? 0 : done ? 1 : 2); if (Upscaler.Hdr) m.SetTexture(GainId, _gain); }
    }
}
