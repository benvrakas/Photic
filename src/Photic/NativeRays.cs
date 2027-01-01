using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.LowLevel;

namespace Photic
{
    /// Talks to PhoticNative.dll. The structs must match native/PhoticNative/plugin.cpp exactly.
    public static unsafe class NativeRays
    {
        // Unity looks for plugins in Subnautica_Data/Plugins/x86_64, and only connects the ones it loads itself.
        // Going through that folder lets the file stay next to our mod.
        private const string Dll = "../../../BepInEx/plugins/PhoticNative";

        [StructLayout(LayoutKind.Sequential)]
        public struct SubMesh { public uint IndexStart, IndexCount, BaseVertex, Pad; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MeshDesc
        {
            public IntPtr Positions, Uvs, Indices;
            public SubMesh* Subs;
            public uint SubCount, VertexCount, IndexCount, IndexSize;
            public uint PosOffset, PosStride, PosFormat;
            public uint UvOffset, UvStride, UvFormat;
            public Vector3 BoundsMin, BoundsMax;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Instance { public Vector4 Row0, Row1, Row2; public uint Mesh, FirstMaterial, Flags; public float Glow; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Material { public int Albedo, GlowMap; public float Cutoff, Strength; public Vector4 Tint, Glow, ST; public int GlowTexture, Ground, CapAlbedo, CapGlow; public Vector4 Cap, CapTint; public int Sharp, SharpGlow, SharpCap; public float Nearby; } // Nearby: see GlowBoost in scene.hlsli. Ground to CapTint: terrain only, see scene.hlsli

        [StructLayout(LayoutKind.Sequential)]
        public struct Skin { public IntPtr Data; public uint Bytes, Stride, WeightAt, WeightFormat, Weights, BoneAt, BoneFormat, Bones; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Lamp { public Vector3 At; public float Range; public Vector3 Color; public float Outer; public Vector3 Dir; public float Inner; } // Outer = -2: shines all around, and Dir is half the size of the box its light comes from. Range below 0: fades out smoothly instead of at a hard edge

        [StructLayout(LayoutKind.Sequential)]
        public struct Frame
        {
            public Vector4 Eye, Corner, Right, Down;
            public uint Width, Height; public int Bounces; public uint Index;
            public Vector4 PrevEye, PrevX, PrevY, PrevZ;
            public float Rays, GlowBoost, Brightest, Check;
            public Vector4 Water, SunDir, SunColor, SunFade, Sky, Memory, Strength, Reach, Ripple, Waves, Air, NetX, NetY, SunWet, Optics, Panes, CraftX, CraftY, CraftZ, CraftMore, RippleFar;
            public Lamp* Lamps;
            public IntPtr Surface, Output, AlbedoMaps, GlowMaps, Shine, SkyCube, SkyCube2;
            public IntPtr SeaPlace, SeaOut, SeaOld, Ripples; // the sea's surface and the light under its waves, or null
            public IntPtr GlassPlace, GlassOut, GlassOld; // windows and pool water, or null
            public IntPtr SkyMap;                       // our own sky as a round picture, or null
            public IntPtr Sharp, Sharp2;                // finer copies of the game's textures
            public uint Trace, TriangleBudget;
            public Volume* Volume;                      // fog and light in open water, or null
            public FishSchools.Spot* Placed; public ulong PlacedCount; // glowing things we place in the world ourselves: schools of fish, holograms

            public void Aim(Vector3 eye, Quaternion look, float fov, float aspect)
            {
                float h = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), w = h * aspect;
                Eye = eye;
                Corner = look * new Vector3(-w, h, 1);
                Right = look * new Vector3(2 * w, 0, 0);
                Down = look * new Vector3(0, -2 * h, 0);
            }
        }

        /// See volume.hlsl for what the numbers mean.
        [StructLayout(LayoutKind.Sequential)]
        public struct Volume
        {
            public uint Across, Down, Deep, Turn;
            public Vector4 Depth, Fog, Ambient, Sun, Air;
            public fixed float Water[12]; public fixed float Light[12]; public fixed int Moved[12];
            public Vector4 Fit, Tune; public fixed float Clouds[KickedUp.Most * 12];
            public fixed int Silt[8]; public fixed float SiltStep[8]; public fixed float Movers[192]; public fixed float Ask[256]; public Vector4 SiltLook; public fixed int Sediment[12]; public Vector4 Other; public fixed float Rooms[132 * 4]; public fixed uint Bare[4]; public Vector4 Clear; public fixed float Puffs[Photic.Puffs.Most * 20]; // Rooms.cs; RayLamps.cs; Silt.cs, EffectLight.cs; the last is filled in on the card's side
            public IntPtr SumLight, SumThrough, FitLoss, FitGlow, LightHere, PointsOut, NewWater0, NewWater1, NewWater2, NewSediment; public fixed int NewSedimentAt[4]; // Sediment.cs
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Stats
        {
            public double BuildMs, TraceMs, CpuMs, VolumeMs;
            public uint Meshes, Waiting, Instances, Triangles, DataMB, SceneMB, Checked, BadMeshes, Frames, Slots;
            public uint Glowing, Spots;                 // glowing parts in the scene; points of light made from those near the camera
            public fixed uint StrongMaterial[12]; public fixed float StrongLight[12], StrongGlow[12]; public fixed double Part[12]; // Part: see below
        }

        [DllImport(Dll)] private static extern int SNM_Connected(); [DllImport(Dll)] private static extern int SNM_Card();
        /// Whether this graphics card can trace rays (DirectX Raytracing 1.1). Without, light comes from voxels (Mode.Voxel). "-photic-no-rays" plays such a card, for tests.
        public static bool Rays { get; private set; }
        [DllImport(Dll)] private static extern IntPtr SNM_RenderEvent();
        [DllImport(Dll)] private static extern int SNM_Mark();
        [DllImport(Dll)] private static extern int SNM_TakeLog(byte* text, int size);
        [DllImport(Dll)] private static extern uint SNM_AddMesh(MeshDesc* d);
        [DllImport(Dll)] private static extern uint SNM_AddMeshData(MeshDesc* d);
        [DllImport(Dll)] private static extern void SNM_RemoveMesh(uint id);
        [DllImport(Dll)] private static extern int SNM_Built(uint id);
        /// Whether rays can meet a shape already.
        public static bool Built(uint id) => SNM_Built(id) == 1;
        [DllImport(Dll)] private static extern void SNM_SetSkin(uint id, Skin* k);
        [DllImport(Dll)] private static extern uint SNM_AddBent(uint id);
        [DllImport(Dll)] private static extern void SNM_Bend(uint id, void* bones, uint n);
        [DllImport(Dll)] private static extern int SNM_ChangeScene(SceneChange* c);
        [DllImport(Dll)] private static extern int SNM_SceneLost();
        [DllImport(Dll)] private static extern int SNM_CompareScene(Instance* i, uint ni, uint* mo, uint nmo, Material* m, uint nm);
        [StructLayout(LayoutKind.Sequential)] private struct SceneChange { public uint* At; public Instance* Values; public uint N, Count; public uint* List; public uint ListFrom, Lists; public uint* MaterialAt; public Material* Looks; public uint Looked, Materials, All; }
        [DllImport(Dll)] private static extern void SNM_MoveThings(uint* at, void* rows, uint n);
        [DllImport(Dll)] private static extern IntPtr SNM_Params(Frame* p);
        [DllImport(Dll)] private static extern int SNM_InFrame();
        [DllImport(Dll)] private static extern uint SNM_PacketId(IntPtr at);
        [DllImport(Dll)] private static extern int SNM_GlowAround(Vector4* at, uint n, float night, Vector4* glow, int wait);
        [DllImport(Dll)] private static extern void SNM_GetStats(Stats* s);
        [DllImport(Dll)] private static extern int SNM_ClockDriver();
        [DllImport(Dll)] private static extern int SNM_Swap([MarshalAs(UnmanagedType.LPStr)] string pass, byte[] code, uint size);
        /// For the test "shader-variants": puts another version of one of our passes on the card in place. null: back to the one that is built in.
        public static bool Swap(string pass, byte[] code) => SNM_Swap(pass, code, (uint)(code?.Length ?? 0)) == 1;
        [DllImport(Dll)] private static extern void SNM_ReadClock(DriverCalls* all);
        [DllImport(Dll)] private static extern void SNM_LeaveOut(uint passes);
        /// For tests: leaves passes out, see plugin.cpp.
        public static void LeaveOut(uint passes) => SNM_LeaveOut(passes);
        [DllImport(Dll)] private static extern int SNM_PoolMemory(int on);
        [DllImport(Dll)] private static extern void SNM_MemoryUse(MemoryUse* u);
        [StructLayout(LayoutKind.Sequential)] public struct MemoryUse { public uint Blocks, Placed, Passed, Live; public ulong Bytes; }
        private static bool _pooled; private static readonly bool NoPool = Array.IndexOf(Environment.GetCommandLineArgs(), "-photic-own-memory") >= 0; // for tests
        /// The game asks the driver for memory for every small mesh, 0.4 ms each time. With this on they share a few large blocks.
        [DllImport(Dll)] private static extern int SNM_GuardBudget(out uint over);
        /// TRIAL(T-168), see GuardBudget in frame_hooks.cpp. The first call starts it. How often Unity asked for the card's memory while the game used more than Windows allows it.
        public static (uint Over, bool On) MemoryBudget { get { bool on = SNM_GuardBudget(out uint over) == 1; return (over, on); } }
        [DllImport(Dll)] private static extern int SNM_GuardSamplers(out uint made, out uint swapped);
        /// Keeps the black flashes away (KI-48), see GuardSamplers in frame_hooks.cpp. The first call starts it. Tables of samplers made since, and how many of them would have reached the card's last sampler.
        public static (uint Made, uint Swapped, bool On) SamplerTables { get { bool on = SNM_GuardSamplers(out uint made, out uint swapped) == 1; return (made, swapped, on); } }
        internal static void PoolMemory(bool on) { on &= !NoPool; if (on == _pooled) return; _pooled = on; if (SNM_PoolMemory(on ? 1 : 0) == 0) Plugin.Log.LogWarning("Smoother Loading could not start"); }
        public static MemoryUse Memory { get { MemoryUse u; SNM_MemoryUse(&u); return u; } }
        /// For finding hitches: how long the driver was busy with one kind of call since the last look. Kinds: new pipeline states, new compute shaders, new memory, new textures and buffers in memory that is there already, work handed to the card.
        [StructLayout(LayoutKind.Sequential)] public struct DriverCalls { public double Ms, Worst; public uint Calls, Pad; }
        /// For the test "frame-budget": the card's clock at the start and end of every pass and of every batch of work, see budget.h.
        [StructLayout(LayoutKind.Sequential)] public struct Reading { public ulong Tick; public uint Kind, Order; }
        [DllImport(Dll)] private static extern int SNM_Budget(int on);
        [DllImport(Dll)] private static extern int SNM_ReadBudget(Reading* all, int room, double* tickMs, uint* lost);
        public static bool ClockCard(bool on) => SNM_Budget(on ? 1 : 0) == 1;
        public static int ReadCard(Reading[] all, out double tickMs, out uint lost) { double ms; uint gone; int n; fixed (Reading* p = all) n = SNM_ReadBudget(p, all.Length, &ms, &gone); tickMs = ms; lost = gone; return n; }
        /// Reads the card's clock where the commands get to this point: place 1 to 63.
        public static bool Place(UnityEngine.Rendering.CommandBuffer c, int place) { if (_marker == null) return false; c.DispatchCompute(_marker, 0, 7, 13, place); return true; }
        public static bool ClockDriver() => SNM_ClockDriver() == 1;
        public static void ReadClock(DriverCalls[] five) { fixed (DriverCalls* p = five) SNM_ReadClock(p); }

        private static IntPtr _event;

        /// True when the plugin is loaded and has Unity's DirectX 12 device.
        public static bool Connect()
        {
            try
            {
                bool ok = SNM_Connected() == 1; int card = ok ? SNM_Card() : 0; Rays = card == 2;
                _event = SNM_RenderEvent();
                PrintLog();
                if (ok) { HookFrameStart(); _ = SamplerTables; _ = MemoryBudget; PoolMemory(Settings.Pooled.On); }
                if (!ok) Plugin.Log.LogError("The ray tracing plugin loaded, but Unity did not connect it.");
                return ok && card > 0;
            }
            catch (Exception e) { Plugin.Log.LogError("Could not load the ray tracing plugin: " + e.Message); return false; }
        }

        public static uint AddMesh(ref MeshDesc d) { fixed (MeshDesc* p = &d) return SNM_AddMesh(p); }
        public static uint AddMeshData(ref MeshDesc d) { fixed (MeshDesc* p = &d) return SNM_AddMeshData(p); }
        public static void RemoveMesh(uint id) => SNM_RemoveMesh(id);
        public static void SetSkin(uint id, ref Skin k) { fixed (Skin* p = &k) SNM_SetSkin(id, p); }
        public static uint AddBent(uint id) => SNM_AddBent(id);
        /// 48 bytes per bone, like SetTransforms.
        public static void Bend(uint id, void* bones, int count) => SNM_Bend(id, bones, (uint)count);

        /// The whole list of traced things.
        public static void SetScene(Instance[] i, int ni, uint[] mo, int nmo, Material[] m, int nm)
        {
            fixed (Instance* a = i) fixed (uint* b = mo) fixed (Material* c = m)
            { var s = new SceneChange { Values = a, N = (uint)ni, Count = (uint)ni, List = b, Lists = (uint)nmo, Looks = c, Looked = (uint)nm, Materials = (uint)nm, All = 1 }; SNM_ChangeScene(&s); }
        }
        /// Only what changed: the first n of "values" are the things at the places "at" of a list of "count". The list of materials grew from listFrom to lists. False when the plugin needs the whole list.
        internal static bool ChangeScene(uint[] at, Instance[] values, int n, int count, uint[] list, int listFrom, int lists, uint[] materialAt, Material[] looks, int looked, int materials)
        {
            fixed (uint* a = at, b = list, d = materialAt) fixed (Instance* v = values) fixed (Material* l = looks)
            { var s = new SceneChange { At = a, Values = v, N = (uint)n, Count = (uint)count, List = b + listFrom, ListFrom = (uint)listFrom, Lists = (uint)lists, MaterialAt = d, Looks = l, Looked = (uint)looked, Materials = (uint)materials }; return SNM_ChangeScene(&s) == 1; }
        }
        /// The plugin missed some changes and needs the whole list.
        internal static bool SceneLost => SNM_SceneLost() == 1;
        /// For tests: how much of the list is not the same in the plugin.
        internal static int CompareScene(Instance[] i, int ni, uint[] mo, int nmo, Material[] m, int nm) { fixed (Instance* a = i) fixed (uint* b = mo) fixed (Material* c = m) return SNM_CompareScene(a, (uint)ni, b, (uint)nmo, c, (uint)nm); }

        /// How much light the glowing surfaces within w metres of some places give off.
        /// False when the render thread is at work just now; then ask again in the next frame, or say "wait".
        public static bool GlowNear(Vector4[] at, int n, float night, Vector4[] glow, bool wait) { fixed (Vector4* a = at) fixed (Vector4* g = glow) return SNM_GlowAround(a, (uint)n, night, g, wait ? 1 : 0) == 1; }

        /// The places of some things. rows: 48 bytes for each thing in the whole list, the first three rows of its matrix; at: which n of them moved.
        internal static void MoveThings(uint[] at, void* rows, int n) { fixed (uint* a = at) SNM_MoveThings(a, rows, (uint)n); }

        // The plugin puts its work right behind the marker that Unity records here (see "Handing over" in plugin.cpp, and KI-12). All of it
        // waits for the start of the next frame: Unity is then done with the last picture, and the card has work while the game prepares.
        private struct Work { public IntPtr At; public Texture Surface, Albedo, Glow; public RenderTexture Output, Shine; public RenderTexture[] Fog, Sea, Glass; public Texture Sky; public Texture[] Sharp; }
        private static UnityEngine.Rendering.CommandBuffer _commands;
        private static ComputeShader _marker;
        private static readonly System.Collections.Generic.List<Work> _ready = new System.Collections.Generic.List<Work>();
        private static readonly string[] FogNames = { "SumLight", "SumThrough", "FitLoss", "FitGlow", "LightHere" };
        private static readonly string[] SeaNames = { "SeaPlace", "SeaOut", "SeaOld", "Ripples" };
        private static readonly string[] GlassNames = { "GlassPlace", "GlassOut", "GlassOld" };
        private struct PhoticFrameStart { }

        /// Rays can be cast in the middle of a frame, from the surfaces just drawn, for the picture they end up in. Otherwise light is one frame late.
        public static bool InFrame => !Late && SNM_InFrame() == 1;
        /// For tests and as a way out (-photic-late): cast them at the start of the next frame. Also what happens when the plugin cannot do it within the frame.
        public static bool Late = Array.IndexOf(Environment.GetCommandLineArgs(), "-photic-late") >= 0;
        internal static uint Budget; // triangles a frame may add to the scene; 0 while there is no scene

        /// Has the rays cast at this place in the commands of a camera.
        public static void Cast(UnityEngine.Rendering.CommandBuffer c, ref Frame f, RenderTexture output, Texture surface, Texture albedo, Texture glow, RenderTexture shine, RenderTexture[] fog, RenderTexture[] sea, RenderTexture[] glass, Texture sky, Texture[] sharp)
        {
            fixed (Frame* p = &f) Record(c, new Work { At = SNM_Params(p), Output = output, Surface = surface, Albedo = albedo, Glow = glow, Shine = shine, Fog = fog, Sea = sea, Glass = glass, Sky = sky, Sharp = sharp }, true);
        }

        /// Packs up scene building and, if an output is given, tracing. The card gets it at the start of the next frame, or with Flush.
        public static void Submit(ref Frame f, RenderTexture output = null, Texture surface = null, Texture albedo = null, Texture glow = null, RenderTexture shine = null, RenderTexture[] fog = null, RenderTexture[] sea = null, RenderTexture[] glass = null, Texture sky = null, Texture[] sharp = null)
        {
            if (_ready.Count >= 32) { HookFrameStart(); FrameStart(); } // something replaced Unity's list of steps
            fixed (Frame* p = &f) _ready.Add(new Work { At = SNM_Params(p), Output = output, Surface = surface, Albedo = albedo, Glow = glow, Shine = shine, Fog = fog, Sea = sea, Glass = glass, Sky = sky, Sharp = sharp });
        }

        private static void FrameStart()
        {
            if (Budget > 0 && InFrame)
            {
                var f = new Frame { Check = 1, TriangleBudget = Budget };
                _ready.Insert(0, new Work { At = SNM_Params(&f) }); // new shapes, see OnRenderEvent in plugin.cpp
            }
            Flush();
        }

        /// Hands over everything that waits.
        internal static void Flush()
        {
            if (_ready.Count == 0) return;
            _commands = _commands ?? new UnityEngine.Rendering.CommandBuffer { name = "Photic rays" };
            _commands.Clear();
            try { foreach (var w in _ready) Record(_commands, w, false); }
            finally { _ready.Clear(); } // whatever goes wrong with one frame must not hold up all that follow
            UnityEngine.Graphics.ExecuteCommandBuffer(_commands);
        }

        private static void Record(UnityEngine.Rendering.CommandBuffer c, Work w, bool here)
        {
            if (_marker == null) _marker = Plugin.Shader<ComputeShader>("Handover.compute");
            if (w.Glass != null)
            {
                // Draws nothing, like the marker itself: naming these three brings them into the right state. The marker has no room left for them.
                for (int i = 0; i < 3; i++) c.SetComputeTextureParam(_marker, 6, GlassNames[i], w.Glass[i]);
                c.DispatchCompute(_marker, 6, 1, 1, 1);
            }
            if (w.Sky != null && w.Output != null) { c.SetComputeTextureParam(_marker, 7, "Output", w.Output); c.SetComputeTextureParam(_marker, 7, "Sky", w.Sky); c.DispatchCompute(_marker, 7, 1, 1, 1); }
            if (w.Sharp != null && w.Output != null) { c.SetComputeTextureParam(_marker, 9, "Output", w.Output); c.SetComputeTextureParam(_marker, 9, "Sharp", w.Sharp[0]); c.SetComputeTextureParam(_marker, 9, "Sharp2", w.Sharp[1]); c.DispatchCompute(_marker, 9, 1, 1, 1); }
            if (w.Sea != null && w.Sea.Length == 1 && w.Output != null) { c.SetComputeTextureParam(_marker, 8, "Output", w.Output); c.SetComputeTextureParam(_marker, 8, "Ripples", w.Sea[0]); c.DispatchCompute(_marker, 8, 1, 1, 1); } // the light under the waves without our sea
            if (w.Fog != null) { c.SetComputeTextureParam(_marker, 10, "LightOut", EffectLight.Answer); c.DispatchCompute(_marker, 10, 1, 1, 1); }
            if (w.Output != null && AirFog.Map != null) { c.SetComputeBufferParam(_marker, 11, "AirShadow", AirFog.Map); c.DispatchCompute(_marker, 11, 1, 1, 1); }
            if (!here) c.IssuePluginEventAndData(_event, 0, w.At);
            int kernel = w.Output == null ? 0 : w.Shine == null ? 1 : w.Fog == null ? 2 : 3; bool wet = kernel >= 2 && w.Sea != null && w.Sea.Length == SeaNames.Length; if (wet) kernel += 2;
            if (kernel > 0)
            {
                c.SetComputeTextureParam(_marker, kernel, "Surface", w.Surface != null ? w.Surface : Texture2D.blackTexture);
                c.SetComputeTextureParam(_marker, kernel, "Albedo", w.Albedo);
                c.SetComputeTextureParam(_marker, kernel, "Glow", w.Glow);
                c.SetComputeTextureParam(_marker, kernel, "Output", w.Output);
                if (kernel >= 2) c.SetComputeTextureParam(_marker, kernel, "Shine", w.Shine);
                if (w.Fog != null && kernel >= 2) for (int i = 0; i < 5; i++) c.SetComputeTextureParam(_marker, kernel, FogNames[i], w.Fog[i]);
                if (wet) for (int i = 0; i < 4; i++) c.SetComputeTextureParam(_marker, kernel, SeaNames[i], w.Sea[i]);
            }
            if (here) c.DispatchCompute(_marker, kernel, 59, 53, (int)SNM_PacketId(w.At)); else c.DispatchCompute(_marker, kernel, 1, 1, 1);
        }

        private static void HookFrameStart()
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var steps = new System.Collections.Generic.List<PlayerLoopSystem>(loop.subSystemList);
            steps.RemoveAll(s => s.type == typeof(PhoticFrameStart));
            steps.Insert(0, new PlayerLoopSystem { type = typeof(PhoticFrameStart), updateDelegate = FrameStart });
            loop.subSystemList = steps.ToArray();
            PlayerLoop.SetPlayerLoop(loop);
        }

        /// Drops tracing that has not started, before its textures are destroyed.
        public static void Forget() { _ready.Clear(); }

        private static UnityEngine.Rendering.CommandBuffer _marks;
        private static int _mark;

        /// Puts a marker in Unity's queue of render work. CaughtUp turns true once the render thread gets there.
        public static void Mark()
        {
            _marks = _marks ?? new UnityEngine.Rendering.CommandBuffer { name = "Photic marker" };
            _marks.Clear();
            _marks.IssuePluginEventAndData(_event, 1, (IntPtr)(++_mark));
            UnityEngine.Graphics.ExecuteCommandBuffer(_marks);
        }
        public static bool CaughtUp => SNM_Mark() == _mark;

        public static Stats GetStats() { Stats s; SNM_GetStats(&s); return s; }

        /// What the card's time is measured for. The first four run in the plugin, the others in commands that Unity records.
        public enum Part { Rays, Smoothing, SeaRays, GlassRays, Sky, Waves, GlassDrawing, LightDrawing, Air, Wet, WetGlass, Rain }
        /// Milliseconds the card needed for a part in one of the last frames; 0 when it did not run.
        public static float Ms(in Stats s, Part part) { fixed (double* p = s.Part) return (float)p[(int)part]; }
        /// Marks where a part begins or ends in commands for Unity. The plugin sees the odd number of groups and reads the clock there instead.
        internal static void Time(UnityEngine.Rendering.CommandBuffer c, Part part, bool end)
        {
            if (_marker != null) c.DispatchCompute(_marker, 0, 7, 11, 1 + ((int)part - 4) * 2 + (end ? 1 : 0));
        }

        private static readonly byte[] LogText = new byte[8192];
        /// On any thread; see Running.
        public static void PrintLog()
        {
            string said; lock (LogText) { int n; fixed (byte* p = LogText) n = SNM_TakeLog(p, LogText.Length); if (n <= 0) return; said = Encoding.UTF8.GetString(LogText, 0, n); }
            foreach (var line in said.Split('\n')) if (line.Length > 0) Plugin.Log.LogInfo("[native] " + line);
        }
    }
}
