using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Talks to PhoticUpscale.dll, which draws DLSS into Unity's own list of commands. Optional: without the file, or on other cards, Works stays false.
    public static unsafe class Dlss
    {
        private const string Dll = "../../../BepInEx/plugins/PhoticUpscale"; // see NativeRays

        // Must match upscale.cpp.
        [StructLayout(LayoutKind.Sequential)]
        public struct Job
        {
            public IntPtr Color, Depth, Motion, Output;
            public float JitterX, JitterY, DeltaMs, PreExposure;
            public uint SmallW, SmallH, FullW, FullH, Reset, Model, On, Fsr; public float MotionX, MotionY, Nearest, Farthest, Tall, Sharpness;
            public IntPtr Diffuse, Specular, Normals, Hit; public Matrix4x4 ToView, ToClip; public uint Rebuild, Pad; // only for ray reconstruction. A matrix lies in memory the way NVIDIA wants it: vector times matrix, row by row
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct Stats { public double GpuMs; public uint Drawn, Failed, Created; public int LastError; public uint Markers, NoState; }

        [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int SNU_Start(string dlls, string data);
        [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int SNU_StartFsr(string folder, int withSigned);
        [DllImport(Dll)] private static extern int SNU_CanRebuild();
        [DllImport(Dll)] private static extern IntPtr SNU_Job(ref Job j);
        [DllImport(Dll)] private static extern IntPtr SNU_RenderEvent();
        [DllImport(Dll)] private static extern void SNU_GetStats(out Stats s);
        [DllImport(Dll)] private static extern int SNU_TakeLog(byte[] to, int size);

        public static bool Works { get; private set; }
        public static string Why { get; private set; } = "not started";
        private static bool _tried; private static ComputeShader _marker; private static IntPtr _event;
        private static readonly int ColorId = Shader.PropertyToID("_Color"), DepthId = Shader.PropertyToID("_Depth"), MotionId = Shader.PropertyToID("_Motion"), OutputId = Shader.PropertyToID("_Output");
        private static readonly string[] GuideNames = { "_Diffuse", "_Specular", "_Normals", "_Hit" };
        private static string Folder => Path.GetDirectoryName(typeof(Dlss).Assembly.Location);

        public static bool Start()
        {
            if (_tried) return Works;
            if (!ExtraFiles.HasDlss && ExtraFiles.NvidiaCard) { Why = "file is missing (see the page Extra Files)"; return false; } // asked again later: it may be put there while the game runs
            _tried = true; if (SystemInfo.graphicsDeviceVendorID != 0x10DE || Array.IndexOf(Environment.GetCommandLineArgs(), "-photic-no-nvidia") >= 0) { Why = "needs an NVIDIA RTX card"; return false; }
            if (!File.Exists(Path.Combine(Folder, "PhoticUpscale.dll"))) { Why = "part PhoticUpscale.dll is missing"; return false; }
            try
            {
                string data = Path.Combine(Settings.Folder, "dlss"); Directory.CreateDirectory(data);
                int r = SNU_Start(Folder, data); Works = r == 1;
                Why = Works ? "works" : r == 0 ? "needs DirectX 12" : $"not available on this graphics card or driver (0x{r:x8})";
                if (Works) { _marker = Plugin.Shader<ComputeShader>("UpscaleMarker.compute"); _event = SNU_RenderEvent(); }
            }
            catch (Exception e) { Why = e.Message; Works = false; }
            PrintLog(); Plugin.Log.LogInfo("DLSS: " + Why);
            return Works;
        }

        /// NVIDIA's part takes about three seconds to start. Done while the game loads, so that switching DLSS on later does not stop the picture.
        internal static void StartEarly() { if (Start()) StartRebuild(); }

        /// Ray reconstruction: one network that enlarges the picture and takes the grain out of traced light, in place of our own smoothing.
        public static bool CanRebuild { get; private set; }
        private static bool _triedRebuild;
        public static bool StartRebuild()
        {
            if (_triedRebuild) return CanRebuild;
            if (!ExtraFiles.Has("nvngx_dlssd.dll") || !Start()) return false;
            _triedRebuild = true; try { CanRebuild = Start() && SNU_CanRebuild() == 1; } catch (Exception e) { Plugin.Log.LogInfo(e.Message); }
            PrintLog(); Plugin.Log.LogInfo("DLSS ray reconstruction: " + (CanRebuild ? "works" : "not available")); return CanRebuild;
        }

        /// FSR upscaling goes the same way, and works on any card with DirectX 12. FSR 3 is built in. If the player has added AMD's two signed files, those are used: they bring FSR 4 for the cards that can do it.
        public static bool FsrWorks { get; private set; }
        private static bool _triedFsr, _withSigned;
        public static bool StartFsr()
        {
            bool signed = ExtraFiles.HasSignedFsr; if (_triedFsr && (_withSigned || !signed)) return FsrWorks; // they may be put there while the game runs
            _triedFsr = true; _withSigned = signed;
            try
            {
                FsrWorks = SNU_StartFsr(Folder, signed ? 1 : 0) == 1;
                if (FsrWorks) { _marker = Plugin.Shader<ComputeShader>("UpscaleMarker.compute"); _event = SNU_RenderEvent(); }
            }
            catch (Exception e) { Plugin.Log.LogInfo(e.Message); }
            PrintLog(); Plugin.Log.LogInfo("FSR upscaling: " + (FsrWorks ? "works" : "not available"));
            return FsrWorks;
        }

        /// The place in Unity's work where DLSS is drawn. Binding the textures makes Unity put them in the states DLSS wants.
        internal static void Draw(CommandBuffer c, ref Job j, RenderTexture color, RenderTexture depth, RenderTexture motion, RenderTexture output, Texture[] guides = null)
        {
            if (guides != null) { for (int i = 0; i < 4; i++) c.SetComputeTextureParam(_marker, 1, GuideNames[i], guides[i]); c.SetComputeTextureParam(_marker, 1, OutputId, output); c.DispatchCompute(_marker, 1, 1, 1, 1); } // only so that Unity prepares them
            c.IssuePluginEventAndData(_event, 2, SNU_Job(ref j));
            c.SetComputeTextureParam(_marker, 0, ColorId, color); c.SetComputeTextureParam(_marker, 0, DepthId, depth);
            c.SetComputeTextureParam(_marker, 0, MotionId, motion); c.SetComputeTextureParam(_marker, 0, OutputId, output);
            c.DispatchCompute(_marker, 0, 61, 53, 1);   // the size frame_hooks.h looks for
        }
        public static Stats GetStats() { if (!Works && !FsrWorks) return default; SNU_GetStats(out var s); return s; }
        private static readonly byte[] Buffer = new byte[8192];
        public static void PrintLog() { try { int n = SNU_TakeLog(Buffer, Buffer.Length); if (n > 0) foreach (var line in Encoding.UTF8.GetString(Buffer, 0, n).Split('\n')) if (line.Length > 0) Plugin.Log.LogInfo("[upscale] " + line); } catch (DllNotFoundException) { } }
    }
}
