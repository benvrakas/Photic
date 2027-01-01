using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Photic
{
    /// Our own sea: waves worked out live from a real ocean spectrum in four layers, so that no pattern repeats, and its own shading (Sea.compute, Sea.shader).
    /// The game keeps its mesh, its hull clipping and its material settings; only the waves and the shader are exchanged. In Original mode the game's sea is back.
    public static class Sea
    {
        private const int N = 256, Layers = 4;
        public static readonly Vector4 Sizes = new Vector4(251, 67, 19, 5.3f); // metres; no size fits a whole number of times into another
        /// For tests: null follows the settings.
        public static bool? Force;
        public static bool Wanted => Shown && (Force ?? Settings.SeaOn.On);
        private static bool Shown => Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off;
        public static bool Working { get; private set; }
        public static string State => Working ? $"own sea, waves of {Weather.Waves * NormalHeight:0.00} m, {_runs} times worked out, {Drawn} patches" : "the game's own sea";
        /// Height of the waves at a setting of 1: from trough to crest for the larger ones, as sailors give it.
        public const float NormalHeight = 0.6f;

        private static ComputeShader _shader, _net; private static RenderTexture _landed, _ripples; private static IntPtr _ripplesPtr; private static Vector4 _netAt, _netFar, _netDeep; private static Material _ours, _theirs; private static CommandBuffer _commands;
        private static Texture2DArray _start; private static RenderTexture _work, _shift, _slope, _spread; private static int _runs, _frame = -1; private static float _theirDilation;
        public static RenderTexture Slope => _slope; internal static RenderTexture Shift => _shift;
        /// Height of the still sea.
        internal static float Level => _level;

        private static readonly AccessTools.FieldRef<WaterSurface, Material> Skin = AccessTools.FieldRefAccess<WaterSurface, Material>("surfaceMaterial");
        private static readonly AccessTools.FieldRef<WaterClipProxy, Material> ClipSkin = AccessTools.FieldRefAccess<WaterClipProxy, Material>("clipMaterial");
        private static readonly Action<WaterSurface, Material> Constants = AccessTools.MethodDelegate<Action<WaterSurface, Material>>(AccessTools.Method(typeof(WaterSurface), "SetupSurfaceMaterialConstantValues"));
        private static readonly Action<WaterClipProxy> Again = AccessTools.MethodDelegate<Action<WaterClipProxy>>(AccessTools.Method(typeof(WaterClipProxy), "UpdateMaterial"));

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string name) => new HarmonyMethod(typeof(Sea), name);
            // The fog asks for the waves too, also before there are any. An empty slot crashes the driver on DirectX 12.
            var none = new Texture2DArray(1, 1, Layers, TextureFormat.RGBAHalf, false, true) { name = "Photic no waves", hideFlags = HideFlags.HideAndDontSave }; for (int i = 0; i < Layers; i++) none.SetPixels(new[] { Color.clear }, i); none.Apply(false, true);
            Roofs.Begin(); Calm.Nothing(); foreach (var t in new[] { "_SeaShift", "_SeaSlope", "_SeaSpread" }) Shader.SetGlobalTexture(t, none); Shader.SetGlobalVector("_SeaSizes", Sizes); Shader.SetGlobalVector("_SeaMore", new Vector4(-10000, 0, 0, 0)); Shader.SetGlobalTexture("_SkyMap", Texture2D.blackTexture); Wakes.Nothing();
            h.Patch(AccessTools.Method(typeof(WaterSurface), "BeginRenderWaterSurface"), prefix: Mine(nameof(Follow)));
            h.Patch(AccessTools.Method(typeof(WaterSurface), "RenderWaterSurface"), prefix: Mine(nameof(Run)));
            h.Patch(AccessTools.Method(typeof(WaterSurface), "PreRender"), postfix: Mine(nameof(Dress)));
            foreach (var name in new[] { "InterpolateDisplacementMaps", "UpdateNormalsTexture", "UpdateFoamTexture" }) h.Patch(AccessTools.Method(typeof(WaterSurface), name), prefix: Mine(nameof(NotNeeded)));
            h.Patch(AccessTools.Method(typeof(WaterDisplacementGenerator), "GenerateDisplacementMap"), prefix: Mine(nameof(NotNeeded)));
            h.Patch(AccessTools.Method(typeof(WaterSurface), "SetupCameraCommandBuffer"), prefix: Mine(nameof(KeepBehind)));
            h.Patch(AccessTools.Method(typeof(HeightFieldMesh), "FinalizeRender"), prefix: Mine(nameof(DrawAll)));
            h.Patch(AccessTools.Method(typeof(WaterscapeVolume), "SetupWaterPlane"), postfix: Mine(nameof(Lift)));
            h.Patch(AccessTools.Method(typeof(WaterClipProxy), "UpdateMaterial"), postfix: Mine(nameof(Clip)));
        }
        private static bool NotNeeded() => !Working;

        // ---- The spectrum ----
        // JONSWAP: what wind makes of a sea it has blown over for a while. Two of them: the local wind, and a swell from far away that runs another way.
        private static double Jonswap(double w, double peak, double gamma) { double s = w <= peak ? 0.07 : 0.09, r = Math.Exp(-(w - peak) * (w - peak) / (2 * s * s * peak * peak)); return Math.Pow(w, -5) * Math.Exp(-1.25 * Math.Pow(peak / w, 4)) * Math.Pow(gamma, r); }
        private static double Spread(double angle, double s) { double norm = Math.Pow(2, 2 * s - 1) / Math.PI * GammaRatio(s); return norm * Math.Pow(Math.Abs(Math.Cos(angle / 2)), 2 * s); }
        private static double GammaRatio(double s) => Math.Exp(2 * LogGamma(s + 1) - LogGamma(2 * s + 1));
        private static readonly double[] c = { 76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5 };
        private static double LogGamma(double x) { double y = x, t = x + 5.5; t -= (x + 0.5) * Math.Log(t); double sum = 1.000000000190015; for (int j = 0; j < 6; j++) sum += c[j] / ++y; return -t + Math.Log(2.5066282746310005 * sum / x); }

        private struct Wind { public double Peak, Gamma, Angle, Height, Tight; }
        private static readonly Wind[] Winds =
        {
            new Wind { Peak = Math.Sqrt(9.81 * 2 * Math.PI / 14), Gamma = 3.3, Angle = 0.7, Height = 0.8, Tight = 9 },   // waves of about 14 m
            new Wind { Peak = Math.Sqrt(9.81 * 2 * Math.PI / 62), Gamma = 6, Angle = 2.1, Height = 0.6, Tight = 26 }     // a swell of about 62 m
        };
        // The start of the waves takes a second or so to work out, so that begins with the game, on other threads.
        private static readonly System.Threading.Tasks.Task<Color[][]> _starting = System.Threading.Tasks.Task.Run(WorkOutStart); static Sea() { FoamPattern.Begin(); }
        private static double[] _steep; // slopes squared of each layer, both ways together, for waves of the usual height times 1 m
        /// How steep the waves are now: the usual (rms) slope along one axis.
        public static float Steep
        {
            get
            {
                if (!_starting.IsCompleted || _steep == null) return 0; float waves = Working ? Weather.Waves : 1, tall = waves * NormalHeight, small = Mathf.Sqrt(Mathf.Max(0, waves)) * NormalHeight, mid = Mathf.Lerp(tall, small, 0.5f);
                return Mathf.Sqrt((float)((_steep[0] + _steep[1]) * tall * tall + _steep[2] * mid * mid + _steep[3] * small * small) / 2);
            }
        }
        private static Color[][] WorkOutStart()
        {
            var random = new System.Random(1871); double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            var parts = new double[Winds.Length][][]; var sums = new double[Winds.Length];
            for (int p = 0; p < Winds.Length; p++)
            {
                var wind = Winds[p]; parts[p] = new double[Layers][];
                var layer = new double[Layers]; System.Threading.Tasks.Parallel.For(0, Layers, l =>
                {
                    // Every length of wave belongs to one layer only: the largest that can still show it well.
                    double dk = 2 * Math.PI / Sizes[l], from = l == 0 ? 0 : 2 * Math.PI / Sizes[l] * 4, to = l == Layers - 1 ? 1e9 : 2 * Math.PI / Sizes[l + 1] * 4; var part = parts[p][l] = new double[N * N];
                    for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
                    {
                        double kx = (x < N / 2 ? x : x - N) * dk, ky = (y < N / 2 ? y : y - N) * dk, k = Math.Sqrt(kx * kx + ky * ky); if (k < from || k >= to || k < 1e-6) continue;
                        double w = Math.Sqrt(9.81 * k), over = w / wind.Peak, tight = Math.Max(1.2, wind.Tight * Math.Pow(over, over < 1 ? 4 : -2.2));
                        part[y * N + x] = Jonswap(w, wind.Peak, wind.Gamma) * Spread(Math.IEEERemainder(Math.Atan2(ky, kx) - wind.Angle, 2 * Math.PI), tight) * 9.81 / (2 * w) / k * dk * dk * Math.Exp(-k * k * 1e-4);
                        layer[l] += part[y * N + x];
                    }
                }); foreach (var s in layer) sums[p] += s;
            }
            var h0 = new Vector2[N * N]; var all = new Color[Layers][]; var steep = new double[Layers];
            for (int l = 0; l < Layers; l++)
            {
                var pixels = all[l] = new Color[N * N]; for (int i = 0; i < N * N; i++)
                {
                    double s = 0; for (int p = 0; p < Winds.Length; p++) { double m = Winds[p].Height / 4; s += parts[p][l][i] * m * m / sums[p]; } int kx = i % N, ky = i / N; kx -= kx < N / 2 ? 0 : N; ky -= ky < N / 2 ? 0 : N; double dk = 2 * Math.PI / Sizes[l]; steep[l] += s * (kx * kx + ky * ky) * dk * dk; // height as sailors give it = 4 times how much the surface varies
                    double a = 0.5 * Math.Sqrt(s); h0[i] = new Vector2((float)(a * Normal()), (float)(a * Normal()));
                }
                for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { var a = h0[y * N + x]; var b = h0[(N - y) % N * N + (N - x) % N]; pixels[y * N + x] = new Color(a.x, a.y, b.x, -b.y); }
            }
            _steep = steep; return all;
        }
        private static void MakeStart()
        {
            _start = new Texture2DArray(N, N, Layers, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, name = "Photic sea, waves at the start" };
            var all = _starting.Result; for (int l = 0; l < Layers; l++) _start.SetPixels(all[l], l); _start.Apply(false, true);
        }

        private static RenderTexture Make(string name, RenderTextureFormat format, int slices, bool mips)
        {
            var t = new RenderTexture(N, N, 0, format, RenderTextureReadWrite.Linear)
            { name = name, dimension = TextureDimension.Tex2DArray, volumeDepth = slices, enableRandomWrite = true, useMipMap = mips, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = mips ? FilterMode.Trilinear : FilterMode.Point, anisoLevel = mips ? 8 : 0 };
            t.Create(); return t;
        }
        private static Texture3D _nothing;
        internal static Texture3D Nothing { get { if (_nothing == null) { _nothing = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false) { name = "Photic nothing" }; _nothing.SetPixels(new[] { Color.clear }); _nothing.Apply(false, true); } return _nothing; } }
        private static void Begin()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _shader = Plugin.Shader<ComputeShader>("Sea.compute"); Shader.SetGlobalTexture("_FoamLace", FoamPattern.Texture); _ours = new Material(Plugin.Shader<Shader>("Sea.shader")) { hideFlags = HideFlags.HideAndDontSave }; _commands = new CommandBuffer { name = "Photic sea" };
            double before = watch.Elapsed.TotalMilliseconds; MakeStart(); double waves = watch.Elapsed.TotalMilliseconds - before; _work = Make("Photic sea, work", RenderTextureFormat.ARGBFloat, Layers * 2, false); _shift = Make("Photic sea, shift", RenderTextureFormat.ARGBHalf, Layers, true); _slope = Make("Photic sea, slope", RenderTextureFormat.ARGBHalf, Layers, true);
            _spread = Make("Photic sea, spread", RenderTextureFormat.RGHalf, Layers, true);
            Nets();
            // Drawn from the loading screen on, long before there is any fog or mirror picture. An empty slot crashes the driver on DirectX 12.
            Wakes.Nothing(); _ours.SetTexture("_SumLight", Nothing); _ours.SetTexture("_SumThrough", Nothing); _ours.SetTexture("_SeaMirror", Texture2D.blackTexture);
            Plugin.Log.LogInfo($"own sea ready in {watch.ElapsedMilliseconds} ms, {waves:0} of them for the waves, {before:0} for the shaders");
        }

        private static void Nets()
        {
            if (_net != null) return; _net = Plugin.Shader<ComputeShader>("Ripples.compute");
            RenderTexture Net(string name, RenderTextureFormat format, bool mips, int layers) { var t = new RenderTexture(512, 512, 0, format, RenderTextureReadWrite.Linear) { name = name, dimension = TextureDimension.Tex2DArray, volumeDepth = layers, enableRandomWrite = true, useMipMap = mips, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp, filterMode = mips ? FilterMode.Trilinear : FilterMode.Point }; t.Create(); return t; }
            _landed = Net("Photic light under the waves, counted", RenderTextureFormat.RInt, false, 4); _ripples = Net("Photic light under the waves", RenderTextureFormat.RFloat, true, 9); _ripplesPtr = _ripples.GetNativeTexturePtr();
        }

        // ---- In place of the game's ----
        private static void Follow(WaterSurface __instance)
        {
            // The water of the main menu is another one than that of the world, so each has to be dressed when it first shows up.
            if (Working && Wanted && Skin(__instance) != null && Skin(__instance) != _ours) { Forget(); Take(__instance); Plugin.Log.LogInfo("own sea: took over the water of " + __instance.gameObject.scene.name); }
            if (Wanted == Working) return;
            if (!Working)
            {
                if (Skin(__instance) == null) return; // not started yet
                if (_ours == null) Begin();
                Take(__instance); Working = true;
            }
            else { Forget(); Skin(__instance) = _theirs; __instance.frustumDilation = _theirDilation; Working = false; SunNet.Stop(); Here = 0; Shader.SetGlobalVector("_SeaMore", new Vector4(-10000, 0, 0, 0)); Constants(__instance, _theirs); }
            foreach (var clip in UnityEngine.Object.FindObjectsOfType<WaterClipProxy>()) if (ClipSkin(clip) != null) Clip(clip);
        }
        private static void Take(WaterSurface w) { _theirs = Skin(w); Constants(w, _ours); Skin(w) = _ours; _theirDilation = w.frustumDilation; }
        /// Whether the water of the world really wears our sea; for tests.
        public static bool Worn { get { var w = WaterSurface.Get(); return w != null && Working && Skin(w) == _ours; } }
        // So far down that nothing the waves do can be seen. They depend on the time alone, so they are where they should be when the player comes up. Things that float up there bob on without them.
        private const float TooDeep = 300;
        private static void Run(WaterSurface __instance)
        {
            if (_frame == Time.frameCount) return; if (!Working) { TheirNet(__instance); return; } _frame = Time.frameCount; Weather.Tick();
            float tall = Weather.Waves * NormalHeight, small = Mathf.Sqrt(Mathf.Max(0, Weather.Waves)) * NormalHeight; __instance.frustumDilation = Mathf.Max(_theirDilation, 0.5f + tall * 2);
            var c = _commands; c.Clear(); NativeRays.Time(c, NativeRays.Part.Waves, false);
            // Told in every frame, also far down: a sea that does not know its height takes the eye for being above it, and mirrored the sky into caves (KI-53).
            float height = __instance.transform.position.y + __instance.waterOffset; bool deep = Watch.Camera != null && height - Watch.Camera.transform.position.y > TooDeep; if (deep) Here = 0;
            c.SetGlobalVector("_SeaSizes", Sizes); c.SetGlobalVector("_SeaMore", new Vector4(height, Here, Settings.Streaks, Weather.Foam));
            if (deep) { SunNet.Stop(); _netAt = _netFar = _netDeep = Vector4.zero; NativeRays.Time(c, NativeRays.Part.Waves, true); UnityEngine.Graphics.ExecuteCommandBuffer(c); return; }
            c.SetComputeVectorParam(_shader, "_Sizes", Sizes); c.SetComputeVectorParam(_shader, "_Tall", new Vector4(tall, tall, Mathf.Lerp(tall, small, 0.5f), small)); c.SetComputeFloatParam(_shader, "_Time", Time.time % 1000); c.SetComputeFloatParam(_shader, "_Chop", 1.15f);
            c.SetComputeTextureParam(_shader, 0, "_Start", _start); for (int k = 0; k < 4; k++) c.SetComputeTextureParam(_shader, k, "_Work", _work);
            c.SetComputeTextureParam(_shader, 3, "_Shift", _shift); c.SetComputeTextureParam(_shader, 3, "_Slope", _slope); c.SetComputeTextureParam(_shader, 3, "_Spread", _spread);
            c.DispatchCompute(_shader, 0, N / 8, N / 8, Layers); c.DispatchCompute(_shader, 1, N, Layers * 2, 1); c.DispatchCompute(_shader, 2, N, Layers * 2, 1); c.DispatchCompute(_shader, 3, N / 8, N / 8, Layers);
            foreach (var t in new[] { _shift, _slope, _spread }) Mips.Make(c, t);
            c.SetGlobalTexture("_SeaShift", _shift); c.SetGlobalTexture("_SeaSlope", _slope); c.SetGlobalTexture("_SeaSpread", _spread);
            Calm.Tick(Watch.Camera, height); Wakes.Run(c, Pools.Level ?? height, Pools.Level.HasValue ? 0 : tall, _shift, _slope, Sizes); // rings run on a pool when the eye is beside one
            Cast(c, height, __instance); SunNet.Tick(Watch.Camera, __instance.sunLight, OwnNet, _ripples, _netAt, _netFar, _netDeep, height); Measure(c, height); NativeRays.Time(c, NativeRays.Part.Waves, true); UnityEngine.Graphics.ExecuteCommandBuffer(c); _runs++;
            if (_measuring) { int now = _eyes - 1, before = _before; UnityEngine.Rendering.AsyncGPUReadback.Request(_heights, r => Measured(r, now, before)); }
        }

        // ---- How high the water stands ----
        // Worked out on the card and read back, so an answer is some pictures old (measured: 4), in a storm up to 15 cm off.
        private const int MostAsked = 64, Lately = 32; // in groups of 32. Lately: the camera's place of a moment ago
        private static ComputeBuffer _askedAt, _heights; private static bool _measuring; private static int _heightsFrame = -100; private static float _level;
        private static readonly Vector4[] _ask = new Vector4[MostAsked], _got = new Vector4[MostAsked]; private static readonly float[] _wanted = new float[MostAsked];
        /// Height of the wave at the camera above the still sea. 0 far from the surface, and with the game's own sea.
        /// TRIAL(T-126), KI-101: carried on to this picture. As late as the answers come, the fog, the beams and the line on the lens took the eye for being on the other side of the water.
        /// The card is asked about the place where the camera will be when the answer comes, and again about a place of a moment ago: how fast the water rises there.
        public static float Here { get => KeepFlat ? 0 : Fixed ?? _here + _rising * Mathf.Clamp(Time.time - _hereAt, 0, 0.15f); private set { _here = value; _rising = 0; } }
        private static float _here, _hereAt, _rising, _late; private static Vector3 _eyeWas; private static int _eyes, _before; private static readonly Vector4[] _eyeAsked = new Vector4[64]; // x, z, the answer (NaN: none yet), when
        /// For horizon:between: a height to hold on to.
        public static float? Fixed;
        /// For tests: the fog's plane stays where the still sea is.
        public static bool KeepFlat;
        /// Asks for the water's height at a place, in one of the numbered slots from 1 on. wide: metres over which to average, about the size of what floats there.
        public static void Ask(int slot, Vector3 at, float wide) { _ask[slot] = new Vector4(at.x, at.y, at.z, wide); _wanted[slot] = Time.unscaledTime; }
        /// The last answer for a slot: height above the still sea, slope along x and z. False when there is none.
        public static bool Told(int slot, out Vector3 height) { height = _got[slot]; return Working && Time.frameCount - _heightsFrame < 20 && _got[slot].w > 0; }
        private static void Measure(CommandBuffer c, float level)
        {
            _measuring = false; var cam = Watch.Camera; if (cam == null || !SystemInfo.supportsAsyncGPUReadback) { _here = 0; return; }
            _level = level; var at = cam.transform.position; _wanted[0] = Time.unscaledTime; bool any = Mathf.Abs(at.y - level) < Reach; if (!any) Here = 0;
            for (int i = 1; i < MostAsked && !any; i++) any = Time.unscaledTime - _wanted[i] < 0.5f && _wanted[i] > 0; if (!any) return;
            if (_askedAt == null) { _askedAt = new ComputeBuffer(MostAsked, 16); _heights = new ComputeBuffer(MostAsked, 16); }
            float now = Time.time, past = now - _eyeWas.y; var move = past > 0 && past < 0.2f ? new Vector2(at.x - _eyeWas.x, at.z - _eyeWas.z) / past : Vector2.zero; if (move.magnitude > 25) move = Vector2.zero; // a jump
            _eyeWas = new Vector3(at.x, now, at.z); var there = new Vector2(at.x, at.z) + move * _late; _ask[0] = new Vector4(there.x, at.y, there.y, 0.04f);
            _before = -1; for (int i = _eyes - 1; i >= 0 && i > _eyes - 40; i--) { float old = now - _eyeAsked[i % 64].w; if (old < 0.03f) continue; if (old < 0.2f) _before = i; break; }
            if (_before >= 0) { var a = _eyeAsked[_before % 64]; _ask[Lately] = new Vector4(a.x, at.y, a.y, 0.04f); }
            _eyeAsked[_eyes++ % 64] = new Vector4(there.x, there.y, float.NaN, now); _askedAt.SetData(_ask); c.SetComputeTextureParam(_shader, 4, "_ShiftIn", _shift); c.SetComputeTextureParam(_shader, 4, "_Calm", Calm.Map); c.SetComputeVectorParam(_shader, "_CalmAt", Calm.Place); c.SetComputeBufferParam(_shader, 4, "_Asked", _askedAt); c.SetComputeBufferParam(_shader, 4, "_Heights", _heights); c.DispatchCompute(_shader, 4, MostAsked / 32, 1, 1); _measuring = true;
        }
        private static float Reach => Mathf.Max(1, Weather.Waves * NormalHeight * 2); // no wave gets that high
        private static void Measured(UnityEngine.Rendering.AsyncGPUReadbackRequest r, int now, int before)
        {
            if (r.hasError || !Working) return; var data = r.GetData<Vector4>(); _heightsFrame = Time.frameCount;
            for (int i = 0; i < MostAsked; i++) { var v = data[i]; if (float.IsNaN(v.x) || Mathf.Abs(v.x) > 50) continue; _got[i] = new Vector4(v.x, v.y, v.z, 1); }
            var cam = Watch.Camera; if (cam == null) return; float away = Mathf.Abs(cam.transform.position.y - _level); float near = Mathf.Clamp01((Reach - away) / (Reach * 0.4f));
            float when = _eyeAsked[now % 64].w; _eyeAsked[now % 64].z = _got[0].x; Here = _got[0].x * near; _hereAt = when; _late = Mathf.Clamp(Time.time - when, 0, 0.15f); if (before < 0) return;
            float rising = (_got[Lately].x - _eyeAsked[before % 64].z) / (when - _eyeAsked[before % 64].w); if (!float.IsNaN(rising)) _rising = rising * near;
        }
        // The game cuts its fog with a flat plane. Near the surface the plane moves up and down with the wave at the camera, so that what lies under a crest has water in front of it.
        private static void Lift(Camera camera)
        {
            if (!Working || Here == 0 || camera != Watch.Camera) return; var plane = Shader.GetGlobalVector(ShaderPropertyID._UweVsWaterPlane); if (plane.x == 0 && plane.y == 0 && plane.z == 0) return;
            plane.w -= Here; Shader.SetGlobalVector(ShaderPropertyID._UweVsWaterPlane, plane);
        }
        /// The map of the light under the waves, where its middle is and how strong its beams are.
        internal static bool Net(out RenderTexture map, out Vector4 at, out Vector4 far) { map = _ripples; at = _netAt; far = _netFar; return map != null && at.w > 0; }
        /// Where the middles of its two maps are, and how many metres the wide one is across, for tests.
        public static Vector4 NetNear => _netAt; public static Vector4 NetFar => _netFar; public static Vector4 NetDeep => _netDeep;
        /// The map of the light under the waves, for tests.
        public static RenderTexture NetMap => _ripples;
        /// Whether the sunlight below the waves gets our own pattern, or the game's.
        public static bool OwnNet => Working && Settings.CausticsOn.On;
        /// Whether our own beams of sunlight take the place of the game's sun shafts.
        public static bool Beams => Working && Settings.RaysOn.On;
        /// Whether the game shows its sun shafts: with God Rays off, or where ours can't run. Never with God Rays on at a strength of 0.
        public static bool TheirBeams => !Settings.RaysOn.On || !Beams && Settings.GodRays > 0;
        // The light that the waves gather and spread below them, in a square of 64 m around the player, and in a wider and coarser one (Caustics Range).
        private static void Cast(CommandBuffer c, float level, WaterSurface sea)
        {
            _netAt = Vector4.zero; CastOurs(c, level); if (!OwnNet) CastTheirs(c, sea); if (_netAt.z != 0 || _netAt.w != 0) Mips.Make(c, _ripples); if (_netFar.z > 0) Mips.Make(c, _ripples, 4); if (_netDeep.z > 0) Mips.Make(c, _ripples, 8, 1);
        }
        // The game's sun lamp throws a moving picture at the ground. Path tracing leaves that lamp out, so here is its picture for our own sun: the first three layers hold its red, green and blue,
        // worked out the way the lamp's shader does it.
        private static CommandBuffer _theirNet; private static Vector4 _netX, _netY; private static readonly int NetScale = Shader.PropertyToID("_UweCausticsScale"), NetAmount = Shader.PropertyToID("_UweCausticsAmount");
        private static void CastTheirs(CommandBuffer c, WaterSurface sea)
        {
            var sun = sea.sunLight; var picture = sea.causticsEnabled ? sea.GetCausticsTexture() : null; Vector4 amount = Shader.GetGlobalVector(NetAmount); float scale = Shader.GetGlobalFloat(NetScale); if (sun == null || picture == null || amount.x <= 0 || scale <= 0) return;
            Nets(); var way = Matrix4x4.TRS(sun.transform.position, sun.transform.rotation, Vector3.one).inverse; float size = scale / Mathf.Max(sun.cookieSize, 1e-3f); var half = new Vector4(0, 0, 0, 0.5f * scale);
            _netX = way.GetRow(0) * size + half; _netY = way.GetRow(1) * size + half; _netX.w -= Mathf.Floor(_netX.w); _netY.w -= Mathf.Floor(_netY.w); _netAt.z = -1;
            c.SetComputeVectorParam(_net, "_Theirs", new Vector4(1 - amount.x * Sharp, amount.y * Sharp, 0, 0)); c.SetComputeTextureParam(_net, 3, "_Picture", picture); c.SetComputeTextureParam(_net, 3, "_Ripples", _ripples); c.DispatchCompute(_net, 3, 64, 64, 1);
        }
        // With the game's own sea there is no net of ours, and nothing else to work out.
        private static void TheirNet(WaterSurface sea)
        {
            _netAt = Vector4.zero; if (Illumination.Main == null || !Illumination.Main.AllLight || Watch.Camera == null) return; _frame = Time.frameCount;
            _theirNet = _theirNet ?? new CommandBuffer { name = "Photic, the game's light under the waves" }; _theirNet.Clear(); CastTheirs(_theirNet, sea); if (_netAt.z == 0) return; Mips.Make(_theirNet, _ripples); UnityEngine.Graphics.ExecuteCommandBuffer(_theirNet);
        }
        // Waves can only gather light that comes from one place. Through a closed cover of clouds it comes from the whole sky.
        private static float Sharp => Heavens.Working ? Mathf.SmoothStep(0, 1, (Heavens.SunShare - 0.12f) / 0.5f) * Heavens.Crisp : 1;
        /// TRIAL(T-141): how much steeper than they are the waves of wakes count for the light on the ground, so that the V stands out of the sea's own net. 1: as they are, and the default until 2 has been seen in the game.
        public static float WakeNet = 1;
        private static void CastOurs(CommandBuffer c, float level)
        {
            _netFar = new Vector4(0, 0, 0, Mathf.Max(Settings.CausticsDepth, 0.01f)); _netDeep = Vector4.zero; float net = OwnNet ? Settings.Caustics * Settings.NormalNet * Sharp : 0, rays = Beams ? Settings.GodRays * Settings.NormalBeams * Sharp : 0; var cam = Watch.Camera; if (cam == null || Illumination.Main == null || net + rays <= 0) return;
            Vector3 way = Illumination.Main.Lamps.SunDir, below = Illumination.Main.Lamps.SunWet, at = cam.transform.position; Vector4 sun = Illumination.Main.Lamps.SunColor; float deep = Mathf.Max(0, level - at.y); float low = Mathf.SmoothStep(0, 1, (-way.y - 0.05f) / 0.05f); net *= low; rays *= low * Mathf.Lerp(0.5f * Settings.LowRays, 1, Mathf.SmoothStep(0, 1, (-way.y - 0.25f) / 0.5f)); // at a low sun the water is dark, so the beams stand out far more than the original's
            if (deep > 120) rays = 0; if (way.y > -0.05f || net + rays <= 0 || sun.x + sun.y + sun.z <= 0) return;
            // Each map moves in steps of its own points, or the net would shimmer while the player swims.
            Vector4 Middle(float metre) => new Vector4(Mathf.Round((at.x + below.x * (deep / below.y)) / metre) * metre, Mathf.Round((at.z + below.z * (deep / below.y)) / metre) * metre, metre, 0);
            var near = Middle(64f / 512); _netAt = new Vector4(near.x, near.y, net * 1.2f, rays * 1.6f); var far = Middle(64f / 512 * Settings.CausticsRange); bool net20 = deep < 120 * Mathf.Max(1, Settings.CausticsDepth); if (!net20) _netAt.x = _netAt.y = 1e6f; /* gone down there */ else if (Settings.CausticsRange > 1.01f) _netFar = new Vector4(far.x, far.y, far.z * 512, _netFar.w);
            c.SetComputeVectorParam(_net, "_SunWay", way.normalized); c.SetComputeVectorParam(_net, "_SunMean", Settings.SunBends.On ? below : RayLamps.Flat(way, Settings.Dense)); c.SetComputeVectorParam(_net, "_SeaSizes", Sizes); c.SetComputeTextureParam(_net, 1, "_SeaSlope", _slope); c.SetComputeTextureParam(_net, 1, "_Wake", Wakes.Working ? Wakes.Water : (Texture)Texture2D.blackTexture); c.SetComputeVectorParam(_net, "_WakeAt", Wakes.Place); c.SetComputeVectorParam(_net, "_FrothAt", Wakes.Drift);
            Wakes.Lend(c, _net, 1); c.SetComputeFloatParam(_net, "_WakeNet", WakeNet); c.SetComputeVectorParam(_net, "_FoamSet", FoamSet); c.SetComputeVectorParam(_net, "_SeaMore", new Vector4(level, Here, Settings.Streaks, Weather.Foam));
            c.SetComputeTextureParam(_net, 0, "_Landed", _landed); c.SetComputeTextureParam(_net, 1, "_Landed", _landed); c.SetComputeTextureParam(_net, 2, "_LandedIn", _landed); c.SetComputeTextureParam(_net, 2, "_Ripples", _ripples);
            void Map(Vector4 middle, int first) { c.SetComputeVectorParam(_net, "_Middle", middle); c.SetComputeIntParam(_net, "_First", first); c.DispatchCompute(_net, 0, 64, 64, 4); c.DispatchCompute(_net, 1, 80, 80, 1); c.DispatchCompute(_net, 2, 64, 64, 4); }
            if (net20) Map(near, 0); if (_netFar.z > 0) Map(far, 4);
            // The soft light far down. Not by moonlight. Higher waves would gather their light above that ground, so there they count for less.
            float soft = net * 1.8f * Settings.CausticsDeep * (1 - Illumination.Main.Lamps.Night); if (soft <= 0) return; var wide = Middle(0.5f); _netDeep = new Vector4(wide.x, wide.y, soft, 0);
            float less = 1 / Mathf.Sqrt(Mathf.Max(Weather.Waves, 1)); c.SetComputeVectorParam(_net, "_Steeper", new Vector4(2.6f * less, 0.9f * less, 0, 0)); c.SetComputeVectorParam(_net, "_Middle", wide); c.SetComputeIntParam(_net, "_First", 8);
            c.SetComputeTextureParam(_net, 4, "_SeaSlope", _slope); c.SetComputeTextureParam(_net, 4, "_Landed", _landed); Wakes.Lend(c, _net, 4); c.DispatchCompute(_net, 0, 64, 64, 1); c.DispatchCompute(_net, 4, 80, 80, 1); c.DispatchCompute(_net, 2, 64, 64, 1);
        }
        private static CommandBuffer _edge; private static Camera _edgeCamera;
        // The line where the water ends on the lens, only while the lens is half in it.
        private static void Edge(Camera camera)
        {
            if (camera != Watch.Camera) return; if (_edge == null) _edge = new CommandBuffer { name = "Photic sea, edge on the lens" };
            if (_edgeCamera != camera) { if (_edgeCamera != null) _edgeCamera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _edge); camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, _edge); _edgeCamera = camera; }
            _edge.Clear(); if (!Working) return; Cabin(); Shader.SetGlobalFloat("_SeaInset", Inset >= 0 ? Inset : Player.main != null && Player.main.IsInsideWalkable() && !Player.main.IsUnderwaterForSwimming() ? 0.3f : 0); float n = camera.nearClipPlane, away = camera.transform.position.y - _level - Here;
            // Drops in the air, also behind the windows of a base. What is under a roof or in a vehicle stays dry (Roofs.cs).
            var p = Player.main; int spray = Weather.Foam > 0 ? (int)(9000 * Mathf.Min(1, Weather.Spray)) : 0, rain = (int)(45000 * Weather.Rain); if (spray + rain > 0 && away < 60) Roofs.Tick(camera.transform.position, _level);
            _ours.SetVector("_Weather", new Vector4(Weather.Rain, Time.time % 3600, Weather.Spray, 0.2f));
            if ((p == null || p.displaySurfaceWater) && away > -0.1f && away < 60 && spray + rain > 0) { NativeRays.Time(_edge, NativeRays.Part.Rain, false); if (spray > 0) _edge.DrawProcedural(Matrix4x4.identity, _ours, 3, MeshTopology.Triangles, 6, spray); if (rain > 0) _edge.DrawProcedural(Matrix4x4.identity, _ours, 4, MeshTopology.Triangles, 6, rain); NativeRays.Time(_edge, NativeRays.Part.Rain, true); }
            if (p != null && (p.GetVehicle() != null || p.currentEscapePod != null || p.IsInsideWalkable() && !p.IsUnderwaterForSwimming())) return; // in the dry there is no water on the lens
            if (Settings.LensEdge <= 0 || Player.main != null && !Player.main.displaySurfaceWater || Mathf.Abs(camera.transform.position.y - _level - Here) > n * 2) return;
            float up = n * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad), side = up * camera.aspect; var t = camera.transform; Vector3 corner = t.position + t.forward * n - t.right * side - t.up * up, right = t.right * (2 * side), high = t.up * (2 * up);
            _ours.SetVector("_LensCorner", new Vector4(corner.x, corner.y, corner.z, up * 0.02f * Settings.LensEdge)); _ours.SetVector("_LensRight", right); _ours.SetVector("_LensUp", high); _edge.DrawProcedural(Matrix4x4.identity, _ours, 2, MeshTopology.Triangles, 3);
        }
        private static Vector4 FoamSet => new Vector4(Settings.FoamThick, Settings.FoamOld, Settings.FoamBubbles, Settings.FoamShade * 0.7f);
        private static void Dress(WaterSurface __instance, Camera camera)
        {
            Edge(camera); if (!Working) return;
            bool fog = Illumination.Main != null && camera == Watch.Camera && Illumination.Main.Fog.Lend(_ours);
            _ours.SetFloat("_OwnFoam", Settings.FoamOn.On ? 1 : 0); _ours.SetVector("_FoamSet", FoamSet); _ours.SetVector("_SeaLook", new Vector4(Settings.SeaGlitter, 1, fog ? 1 : 0, Layer));
            _ours.SetVector("_SeaTrue", new Vector4(Settings.RefractOn.On ? 1 : 0, Settings.WindowOn.On ? 1 : 0, Settings.CrestsOn.On ? 1 : 0, Weather.Waves * NormalHeight * 0.8f));
            // The mirror picture was traced for the last frame's camera, or for this one's (Illumination.InFrame); the fog knows which.
            _ours.SetFloat("_SeaPicture", SunNet.NoRays ? 1 : 0); bool mirror = _traced > 1 && _placeCamera == camera; _ours.SetVector("_SeaMirrorUse", new Vector4(mirror ? 1 : 0, 0, 0, 0)); if (!mirror) return;
            var a = Illumination.Main.Fog.Aim_; _ours.SetTexture("_SeaMirror", Mirror); _ours.SetVector("_MirrorEye", a.Eye - (Vector3)a.Move); _ours.SetVector("_MirrorX", a.LastX); _ours.SetVector("_MirrorY", a.LastY); _ours.SetVector("_MirrorZ", a.LastZ);
        }

        // ---- What it mirrors ----
        /// For tests.
        public static int Layer; public static float Inset = -1; public static float SkyFromBelow => Working && _ours != null ? Mathf.Max(0.01f, _ours.GetFloat("_UnderWaterSkyBrightness")) : 0; // how bright the game wants the sky, seen through the surface
        public static float Above(Vector3 eye) => _level + Here - eye.y; // how much higher the sea stands at the camera
        public static string MirrorState => $"mirror {(_place == null ? "none" : _place.width + "x" + _place.height)}, traced {_traced}, camera {_placeCamera} of {Watch.Camera}, used {(_ours == null ? Vector4.zero : _ours.GetVector("_SeaMirrorUse"))}, drawn {Drawn}";
        public static RenderTexture[] Parts => new[] { _shift, _slope, _spread, _ripples }; public static RenderTexture Where => _place; public static RenderTexture Mirror => _mirror[Illumination.InFrame ? _next : _newest];
        private static RenderTexture _place; private static readonly RenderTexture[] _mirror = new RenderTexture[2]; private static readonly IntPtr[] _mirrorPtr = new IntPtr[2]; private static IntPtr _placePtr;
        /// Patches of the sea drawn last.
        public static int Drawn { get; private set; }
        private static CommandBuffer _draw; private static Camera _placeCamera; private static int _next, _newest, _traced; private static MaterialPropertyBlock _none;
        private struct Piece { public Vector2 X, Z; public Vector3 At; public float Unused; }
        private static readonly Piece[] _pieces = new Piece[4096]; private static readonly ComputeBuffer[] _patchBuffers = new ComputeBuffer[3]; private static int _patchAt; private static GraphicsBuffer _indices; private static ComputeBuffer _corners; private static int _patchVertices;
        private static readonly AccessTools.FieldRef<HeightFieldMesh, NativeQueue<float4x4>> Patches = AccessTools.FieldRefAccess<HeightFieldMesh, NativeQueue<float4x4>>("matrices");
        private static readonly AccessTools.FieldRef<HeightFieldMesh, JobHandle> Finding = AccessTools.FieldRefAccess<HeightFieldMesh, JobHandle>("jobHandle");
        private static readonly AccessTools.FieldRef<HeightFieldMesh, Mesh> Patch = AccessTools.FieldRefAccess<HeightFieldMesh, Mesh>("patchMesh");

        internal static void Forget()
        {
            if (_placeCamera != null) _placeCamera.RemoveCommandBuffer(CameraEvent.AfterLighting, _draw); _placeCamera = null; _traced = 0;
            foreach (var t in new[] { _place, _mirror[0], _mirror[1] }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); }
            _place = _mirror[0] = _mirror[1] = null;
        }
        /// Gets this frame's picture of where the sea's surface is ready, and tells the plugin to trace from it with the next frame.
        internal static RenderTexture[] Place(Camera cam, int w, int h, bool on, ref NativeRays.Frame f)
        {
            if (Working && on && SunNet.NoRays)
            {
                // What the sea mirrors comes from the picture and the sky (Sea.shader); the light only gets the net under the waves.
                if (_place != null) Forget(); if (_ripples == null || _netAt.z <= 0 && _netAt.w <= 0) return null; f.Ripples = _ripplesPtr; f.Ripple = _netAt; f.RippleFar = _netFar; f.NetX = _netDeep; f.Waves.x = Here; return new[] { _ripples };
            }
            if (!Working || !on)
            {
                if (_place != null) Forget(); if (!on || _ripples == null || _netAt.z >= 0) return null;
                f.Ripples = _ripplesPtr; f.Ripple = new Vector4(0, 0, -1, 0); f.RippleFar = Vector4.zero; f.NetX = _netX; f.NetY = _netY; return new[] { _ripples };
            }
            if (_place == null || _place.width != w || _place.height != h || _placeCamera != cam)
            {
                Forget(); _draw = _draw ?? new CommandBuffer { name = "Photic sea, where it is" };
                _place = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "Photic sea, place", filterMode = FilterMode.Point }; _place.Create(); _placePtr = _place.GetNativeTexturePtr();
                for (int i = 0; i < 2; i++) { _mirror[i] = new RenderTexture(w, h * 2, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Photic sea, mirror", enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; _mirror[i].Create(); _mirrorPtr[i] = _mirror[i].GetNativeTexturePtr(); }
                _placeCamera = cam; cam.AddCommandBuffer(CameraEvent.AfterLighting, _draw); Illumination.Reorder = true;
            }
            if (_drawnIn != Time.frameCount) Aim(); // the patches come with DrawAll, which can run before this or after it
            _newest = _next; _next = 1 - _next; _traced = Math.Min(_traced + 1, 3); // what was packed last frame is on the card now
            f.SeaPlace = _placePtr; f.SeaOut = _mirrorPtr[_next]; f.SeaOld = _mirrorPtr[_newest]; f.Ripples = _ripplesPtr; f.Ripple = _netAt; f.RippleFar = _netFar; f.NetX = _netAt.z < 0 ? _netX : _netDeep; f.NetY = _netY; f.Waves.x = Here; f.SunColor.w = (int)f.SunColor.w | (Settings.RefractOn.On ? 32 : 0) | (Settings.WindowOn.On ? 64 : 0); return new[] { _place, _mirror[_next], _mirror[_newest], _ripples };
        }
        private static int _drawnIn = -1;
        private static void Aim() { _draw.Clear(); _draw.SetRenderTarget(_place); _draw.ClearRenderTarget(true, true, Color.clear); }
        // The game draws every patch of the sea by itself, a few hundred of them. Together they cost the processor far less.
        private static bool DrawAll(HeightFieldMesh __instance, Material material, Camera camera, ref bool __result)
        {
            if (!Working || material != _ours) return true;
            Finding(__instance).Complete(); ref var patches = ref Patches(__instance); var mesh = Patch(__instance); __result = patches.Count > 0; bool place = _place != null && camera == _placeCamera; _none = _none ?? new MaterialPropertyBlock();
            if (_corners == null)
            {
                var corners = mesh.vertices; var index = mesh.triangles; _patchVertices = index.Length;
                _corners = new ComputeBuffer(corners.Length, 8); _corners.SetData(Array.ConvertAll(corners, c => new Vector2(c.x, c.z))); _indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, index.Length, 4); _indices.SetData(index);
                for (int i = 0; i < _patchBuffers.Length; i++) _patchBuffers[i] = new ComputeBuffer(_pieces.Length, 32);
            }
            int n = 0; while (patches.Count > 0) { float4x4 m = patches.Dequeue(); if (n < _pieces.Length) _pieces[n++] = new Piece { X = new Vector2(m.c0.x, m.c0.z), Z = new Vector2(m.c2.x, m.c2.z), At = new Vector3(m.c3.x, m.c3.y, m.c3.z) }; }
            Drawn = n; if (n == 0) return false;
            var buffer = _patchBuffers[_patchAt = (_patchAt + 1) % _patchBuffers.Length]; buffer.SetData(_pieces, 0, 0, n); _none.SetBuffer("_Patches", buffer); _none.SetBuffer("_Corners", _corners);
            _ours.SetFloat("_SeaFirst", place ? 1 : 0); if (place) _ours.SetTexture("_SeaPlaced", _place);
            // Before other see-through things (KI-40). Its middle is the eye, so it came last of its queue, and decals leave no depth: seen from below, the far sea was drawn over the lamps in the Cyclops' ports. With mist in the air it has to come after the mist, which it brings itself.
            int queue = AirFog.Working ? 3000 : 2999; if (material.renderQueue != queue) material.renderQueue = queue;
            UnityEngine.Graphics.DrawProcedural(material, new Bounds(camera.transform.position, Vector3.one * 20000), MeshTopology.Triangles, _indices, _patchVertices, n, camera, _none, ShadowCastingMode.Off, false, 0);
            if (place) { Aim(); _drawnIn = Time.frameCount; _draw.DrawProcedural(_indices, Matrix4x4.identity, material, 1, MeshTopology.Triangles, _patchVertices, n, _none); }
            return false;
        }

        // What lies behind the surface, copied before see-through things are drawn. The game's copy cuts off everything brighter than white, and keeps its size when the picture's changes.
        private static bool KeepBehind(Camera cam, ref bool __result, ref Camera ___sceneCaptureCamera, ref CommandBuffer ___sceneCaptureCommandBuffer, ref RenderTexture ___refractionTexture)
        {
            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (___sceneCaptureCamera == cam && ___refractionTexture != null && ___refractionTexture.width == w && ___refractionTexture.height == h && ___refractionTexture.format == RenderTextureFormat.ARGBHalf) { __result = false; return false; }
            if (___sceneCaptureCamera != null) ___sceneCaptureCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, ___sceneCaptureCommandBuffer);
            if (___sceneCaptureCommandBuffer == null) ___sceneCaptureCommandBuffer = new CommandBuffer { name = "behind the sea" }; else ___sceneCaptureCommandBuffer.Clear();
            if (___refractionTexture != null) { ___refractionTexture.Release(); UnityEngine.Object.Destroy(___refractionTexture); }
            ___refractionTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "behind the sea", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            ___sceneCaptureCommandBuffer.Blit(BuiltinRenderTextureType.CameraTarget, ___refractionTexture); cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, ___sceneCaptureCommandBuffer);
            ___sceneCaptureCamera = cam; __result = true; return false;
        }

        /// The map of hulls is drawn from above with half a metre between its points, so in a cabin the sea came through the corners. In the vehicle one sits in, the shape of its hull is asked directly. TRIAL(T-178): false = by the map alone, for tests.
        public static bool OwnCabin = true; private static Component _cabinOf; private static WaterClipProxy _cabin;
        private static readonly AccessTools.FieldRef<WaterClipProxy, Texture3D> CabinField = AccessTools.FieldRefAccess<WaterClipProxy, Texture3D>("distanceFieldTexture"); private static readonly AccessTools.FieldRef<WaterClipProxy, Vector3> CabinLow = AccessTools.FieldRefAccess<WaterClipProxy, Vector3>("distanceFieldMin"), CabinSize = AccessTools.FieldRefAccess<WaterClipProxy, Vector3>("distanceFieldSize");
        public static string CabinState => _cabin == null ? "no cabin" : CabinField(_cabin) == null ? $"cabin: a {_cabin.shape}" : $"cabin: {CabinField(_cabin).width} x {CabinField(_cabin).height} x {CabinField(_cabin).depth} points over {CabinSize(_cabin).ToString("0.00")} m";
        private static void Cabin()
        {
            var p = Player.main; Component of = p == null ? null : p.GetVehicle() != null ? (Component)p.GetVehicle() : p.currentEscapePod != null ? p.currentEscapePod : p.currentSub != null && p.currentSub.isCyclops ? p.currentSub : null;
            if (of != _cabinOf) { _cabinOf = of; _cabin = of != null ? of.GetComponentInChildren<WaterClipProxy>(true) : null; } var field = _cabin != null && OwnCabin ? CabinField(_cabin) : null; if (field == null) { Shader.SetGlobalVector("_SeaCabinLow", Vector4.zero); return; }
            Vector3 low = CabinLow(_cabin), size = CabinSize(_cabin); Shader.SetGlobalTexture("_SeaCabinField", field); Shader.SetGlobalMatrix("_SeaCabin", _cabin.transform.worldToLocalMatrix); Shader.SetGlobalVector("_SeaCabinLow", new Vector4(low.x, low.y, low.z, 1)); Shader.SetGlobalVector("_SeaCabinPer", new Vector3(1 / size.x, 1 / size.y, 1 / size.z));
        }
        private static Shader _clip, _theirClip;
        private static void Clip(WaterClipProxy __instance)
        {
            var m = ClipSkin(__instance); if (m == null) return;
            if (_clip == null) _clip = Plugin.Shader<Shader>("SeaClip.shader");
            if (Working ? m.shader == _clip : m.shader != _clip) return;
            if (Working) { _theirClip = m.shader; m.shader = _clip; } else m.shader = _theirClip;
            Again(__instance); // a change of shader can lose what was set
        }
    }
}
