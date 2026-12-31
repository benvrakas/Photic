using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Wakes, rings and drifting foam on our own sea (Wakes.compute). Everything loose that moves through the surface near the player takes part: vehicles, the Cyclops, creatures
    /// that jump, falling things and swimmers. It is a picture only; nothing floats differently because of it.
    public static class Wakes
    {
        private const int N = 512, M = 1024, Most = 24, Steps = 3; private const float Metre = 0.25f, FrothMetre = 0.125f, Dt = 1 / 60f;
        private struct Thing { public Vector2 A, B; public float Wide, Tall; public Vector2 A0, B0; public float White, Tall0; }
        private class Body { public Vector3 A, B; public float Wide; }                                  // a capsule, in the thing's own space
        private struct Pose { public Vector2 A, B; public float Wide, Tall, White; }
        private static readonly AccessTools.FieldRef<WorldForcesManager, List<WorldForces>> All = AccessTools.FieldRefAccess<WorldForcesManager, List<WorldForces>>("m_AllForces");
        private static readonly Dictionary<WorldForces, Body> _bodies = new Dictionary<WorldForces, Body>(); private static Dictionary<object, Pose> _was = new Dictionary<object, Pose>(), _is = new Dictionary<object, Pose>();
        private static readonly List<WorldForces> _near = new List<WorldForces>(); private static readonly List<KeyValuePair<Pose, Pose>> _now = new List<KeyValuePair<Pose, Pose>>(); private static float _looked = -9, _left; private static readonly Thing[] _things = new Thing[Most * (Steps + 1)];
        private static ComputeShader _shader; private static ComputeBuffer _buffer; private static readonly RenderTexture[] _wake = new RenderTexture[2], _froth = new RenderTexture[2]; private static int _at, _frothAt; private static bool _known; private static Vector2Int _middle, _frothMiddle; private static Vector2 _drift;
        // The same foam farther out: 512 m with a point every half metre, every second frame. x: the trail of large ships, near the camera as well; y: old foam in streaks, where the fine map ends.
        private const float FarMetre = 0.5f, Large = 2.5f; private const int FarKernel = 3; private static RenderTexture _far, _farNew; private static Vector2Int _farMiddle; private static bool _farKnown, _farRest; private static float _farWait;
        /// For tests: without the foam farther out.
        public static bool OnlyNear;
        /// Extra things for tests, as capsules: from, to, half their width.
        public static readonly List<(object Who, Vector3 A, Vector3 B, float Wide)> Extra = new List<(object, Vector3, Vector3, float)>();
        public static bool Working { get; private set; } public static RenderTexture Water => _wake[_at]; public static RenderTexture Foam => _froth[_frothAt];
        internal static Vector4 Place, Drift;
        public static string State => Working ? $"{_now.Count} things in the water nearby" : "off";
        private static readonly Vector2 Wind = -new Vector2(Mathf.Cos(0.7f), Mathf.Sin(0.7f)); // the way the waves of the local wind run, see Sea.Winds

        private static RenderTexture Make(string name, int n, RenderTextureFormat format = RenderTextureFormat.RGHalf)
        {
            var t = new RenderTexture(n, n, 0, format, RenderTextureReadWrite.Linear) { name = name, enableRandomWrite = true, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear }; t.Create(); return t;
        }
        /// Before there is anything to show. An empty slot crashes the driver on DirectX 12.
        internal static void Nothing() { Place = Drift = Vector4.zero; Shader.SetGlobalTexture("_Wake", Texture2D.blackTexture); Shader.SetGlobalTexture("_Froth", Texture2D.blackTexture); NoFar(null); Shader.SetGlobalVector("_WakeAt", Vector4.zero); Shader.SetGlobalVector("_FrothAt", Vector4.zero); if (_capsAt == Vector4.zero) NoCaps(null); }
        private static void NoFar(CommandBuffer c)
        {
            _farKnown = false; if (c != null) { c.SetGlobalTexture("_FrothFar", Texture2D.blackTexture); c.SetGlobalVector("_FrothFarAt", Vector4.zero); } else { Shader.SetGlobalTexture("_FrothFar", Texture2D.blackTexture); Shader.SetGlobalVector("_FrothFarAt", Vector4.zero); }
        }
        // things: how many there are, and where the ones of the last step begin.
        private static void Far(CommandBuffer c, Vector3 eye, int things, int from)
        {
            if (OnlyNear || !_shader.HasKernel("FrothFar")) { NoFar(c); return; } _farWait += Time.deltaTime; _farRest = !_farRest; if (_farKnown && _farRest) return;
            if (_far == null) { _farNew = Make("Photic sea, foam far away, new", M); _far = new RenderTexture(M, M, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "Photic sea, foam far away", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 }; _far.Create(); }
            var middle = new Vector2Int(Mathf.FloorToInt((eye.x - _drift.x) / FarMetre), Mathf.FloorToInt((eye.z - _drift.y) / FarMetre)); var was = _farKnown ? _farMiddle : new Vector2Int(1 << 28, 1 << 28); bool caps = _capsAt.z > 0; float trail = Settings.Trail;
            c.SetComputeIntParams(_shader, "_FarWindow", middle.x, middle.y, was.x, was.y); c.SetComputeVectorParam(_shader, "_Set", new Vector4(FarMetre, Mathf.Min(_farWait, 0.1f), things, from)); c.SetComputeVectorParam(_shader, "_FarSet", new Vector4(trail > 0 ? 0.035f / trail : 9, Dt, trail > 0 ? Large : 1e9f, 0));
            c.SetComputeVectorParam(_shader, "_Drift", _drift); c.SetComputeVectorParam(_shader, "_Blow", Wind); c.SetComputeVectorParam(_shader, "_CapsAt", _capsAt); c.SetComputeBufferParam(_shader, FarKernel, "_Things", _buffer);
            c.SetComputeTextureParam(_shader, FarKernel, "_CapsNear", caps ? _caps[0] : (Texture)Texture2D.blackTexture); c.SetComputeTextureParam(_shader, FarKernel, "_CapsFar", caps ? _caps[1] : (Texture)Texture2D.blackTexture);
            c.SetComputeTextureParam(_shader, FarKernel, "_FrothIn", _far); c.SetComputeTextureParam(_shader, FarKernel, "_FrothOut", _farNew); c.DispatchCompute(_shader, FarKernel, M / 8, M / 8, 1); c.CopyTexture(_farNew, 0, 0, _far, 0, 0); c.GenerateMips(_far);
            _farMiddle = middle; _farKnown = true; _farWait = 0; c.SetGlobalTexture("_FrothFar", _far); c.SetGlobalVector("_FrothFarAt", new Vector4(1 / (M * FarMetre), 0, 0, 0));
        }
        internal static void Run(CommandBuffer c, float level, float tall, RenderTexture shift, RenderTexture slope, Vector4 sizes)
        {
            Caps(c, level, shift, slope, sizes); var cam = Watch.Camera; float dt = Mathf.Min(Time.deltaTime, 0.1f); _drift += Wind * ((0.1f + 0.25f * tall) * dt);
            if (cam == null || Settings.Wake + Settings.Streaks + Settings.ShoreFoam + Settings.Trail + Settings.HullFoam <= 0 || Mathf.Abs(cam.transform.position.y - level) > 90) { if (Working) Nothing(); Working = _known = false; _now.Clear(); return; }
            if (_buffer == null)
            {
                _shader = Plugin.Shader<ComputeShader>("Wakes.compute"); _buffer = new ComputeBuffer(Most * (Steps + 1), 48);
                for (int i = 0; i < 2; i++) { _wake[i] = Make("Photic sea, wakes", N); _froth[i] = Make("Photic sea, drifting foam", M, RenderTextureFormat.ARGBHalf); }
            }
            var eye = cam.transform.position; _left += dt; int steps = Mathf.Min((int)(_left / Dt), Steps); _left = Mathf.Min(_left - steps * Dt, Dt); Working = true;
            if (steps > 0)
            {
                Look(eye, level); Shore.Update(eye, level); Waterline.Update(eye, level); int n = _now.Count;
                for (int s = 0; s < steps; s++) for (int i = 0; i < n; i++)
                {
                    Pose a = _now[i].Key, b = _now[i].Value; float f = s / (float)steps, g = (s + 1f) / steps;
                    _things[s * n + i] = new Thing { A0 = Vector2.Lerp(a.A, b.A, f), B0 = Vector2.Lerp(a.B, b.B, f), White = Mathf.Max(a.White, b.White), Tall0 = Mathf.Lerp(a.Tall, b.Tall, f), A = Vector2.Lerp(a.A, b.A, g), B = Vector2.Lerp(a.B, b.B, g), Wide = b.Wide, Tall = Mathf.Lerp(a.Tall, b.Tall, g) };
                }
                // The foam is worked out once a frame, however many steps the waves take: from the first of them to the last.
                for (int i = 0; i < n; i++) { var t = _things[(steps - 1) * n + i]; t.A0 = _things[i].A0; t.B0 = _things[i].B0; t.Tall0 = _things[i].Tall0; _things[steps * n + i] = t; }
                _buffer.SetData(_things); Vector2Int Cell(Vector2 p, float metre) => new Vector2Int(Mathf.FloorToInt(p.x / metre), Mathf.FloorToInt(p.y / metre)); var at = new Vector2(eye.x, eye.z); var far = new Vector2Int(1 << 28, 1 << 28);
                Vector2Int middle = Cell(at, Metre), was = _known ? _middle : far, froth = Cell(at - _drift, FrothMetre), frothWas = _known ? _frothMiddle : far;
                c.SetComputeVectorParam(_shader, "_SeaSizes", sizes); c.SetComputeVectorParam(_shader, "_Drift", _drift); c.SetComputeVectorParam(_shader, "_Blow", Wind); foreach (int k in new[] { 0, 1 }) c.SetComputeBufferParam(_shader, k, "_Things", _buffer);
                for (int s = 0; s < steps; s++)
                {
                    c.SetComputeIntParams(_shader, "_Window", middle.x, middle.y, was.x, was.y); c.SetComputeVectorParam(_shader, "_Set", new Vector4(Metre, Dt, n, s * n));
                    c.SetComputeTextureParam(_shader, 0, "_In", _wake[_at]); _at = 1 - _at; c.SetComputeTextureParam(_shader, 0, "_Out", _wake[_at]); c.DispatchCompute(_shader, 0, N / 8, N / 8, 1);
                    was = middle;
                }
                c.SetComputeIntParams(_shader, "_FrothWindow", froth.x, froth.y, frothWas.x, frothWas.y); c.SetComputeVectorParam(_shader, "_Set", new Vector4(FrothMetre, steps * Dt, n, steps * n)); c.SetComputeVectorParam(_shader, "_Hull", new Vector4(Settings.HullFoam, Time.frameCount & 1, 0, 0)); c.SetComputeTextureParam(_shader, 1, "_FoamLace", FoamPattern.Texture);
                c.SetComputeTextureParam(_shader, 1, "_FoamIn", _froth[_frothAt]); _frothAt = 1 - _frothAt; c.SetComputeTextureParam(_shader, 1, "_FoamOut", _froth[_frothAt]);
                c.SetComputeTextureParam(_shader, 1, "_CapsNear", _capsAt.z > 0 ? _caps[0] : (Texture)Texture2D.blackTexture); c.SetComputeVectorParam(_shader, "_CapsAt", _capsAt); c.SetComputeTextureParam(_shader, 1, "_SeaShift", shift); c.SetComputeTextureParam(_shader, 1, "_Shore", Shore.Map); c.SetComputeVectorParam(_shader, "_ShoreAt", new Vector4(Shore.Place.x, Shore.Place.y, tall, 0)); c.SetComputeTextureParam(_shader, 1, "_Walls", Waterline.Map); c.SetComputeVectorParam(_shader, "_WallsAt", Waterline.Place); c.SetComputeVectorArrayParam(_shader, "_Floats", _floats); c.SetComputeTextureParam(_shader, 1, "_Calm", Calm.Map); c.SetComputeVectorParam(_shader, "_CalmAt", Calm.Place);
                c.SetComputeTextureParam(_shader, 1, "_Around", _wake[_at]); c.SetComputeVectorParam(_shader, "_AroundAt", new Vector4(1 / (N * Metre), 0, 0, 0)); c.DispatchCompute(_shader, 1, M / 8, M / 8, 1);
                _middle = middle; _frothMiddle = froth; _known = true; Far(c, eye, n, (steps - 1) * n);
            }
            if (!_known) { Nothing(); return; }
            c.SetGlobalTexture("_Wake", _wake[_at]); c.SetGlobalTexture("_Froth", _froth[_frothAt]);
            Place = new Vector4(eye.x, eye.z, 1 / (N * Metre), Settings.Wake * 2); Drift = new Vector4(_drift.x, _drift.y, 1 / (M * FrothMetre), Mathf.Clamp01(_left / Dt)); c.SetGlobalVector("_WakeAt", Place); c.SetGlobalVector("_FrothAt", Drift);
        }

        // ---- Waves that break ----
        // Two maps that stay where they are in the world, like the drifting foam: 256 m wide with a point every 25 cm, and 1 km with a point every metre. They take turns, one each frame.
        private static readonly float[] CapsMetre = { 0.25f, 1 }; private static readonly RenderTexture[] _caps = new RenderTexture[2]; private static RenderTexture _capsNew; private static Vector4 _capsAt; private static int _capsTurn;
        private static readonly Vector2Int[] _capsMiddle = new Vector2Int[2]; private static readonly bool[] _capsKnown = new bool[2]; private static readonly float[] _capsWait = new float[2];
        /// The foam of waves that broke, near and far; for tests.
        public static RenderTexture[] Whitecaps => _capsAt.z > 0 ? _caps : new RenderTexture[0];
        private static void NoCaps(CommandBuffer c)
        {
            _capsAt = Vector4.zero; _capsKnown[0] = _capsKnown[1] = false; foreach (var n in new[] { "_CapsNear", "_CapsFar" }) if (c != null) c.SetGlobalTexture(n, Texture2D.blackTexture); else Shader.SetGlobalTexture(n, Texture2D.blackTexture);
            if (c != null) c.SetGlobalVector("_CapsAt", _capsAt); else Shader.SetGlobalVector("_CapsAt", _capsAt);
        }
        private static void Caps(CommandBuffer c, float level, RenderTexture shift, RenderTexture slope, Vector4 sizes)
        {
            var cam = Watch.Camera; float much = Settings.Whitecaps; if (cam == null || much <= 0 || cam.transform.position.y < level - 80) { if (_capsAt != Vector4.zero) NoCaps(c); return; }
            if (_shader == null) _shader = Plugin.Shader<ComputeShader>("Wakes.compute");
            if (_capsNew == null)
            {
                _capsNew = Make("Photic sea, breaking waves, new", M);
                for (int i = 0; i < 2; i++) { _caps[i] = new RenderTexture(M, M, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "Photic sea, breaking waves", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 }; _caps[i].Create(); }
            }
            var eye = cam.transform.position; for (int i = 0; i < 2; i++) _capsWait[i] += Time.deltaTime;
            for (int i = 0; i < 2; i++)
            {
                if (_capsKnown[i] && i != _capsTurn) continue; // both the first time
                float metre = CapsMetre[i]; var middle = new Vector2Int(Mathf.FloorToInt(eye.x / metre), Mathf.FloorToInt(eye.z / metre)); var was = _capsKnown[i] ? _capsMiddle[i] : new Vector2Int(1 << 28, 1 << 28);
                c.SetComputeIntParams(_shader, "_CapsWindow", middle.x, middle.y, was.x, was.y); c.SetComputeVectorParam(_shader, "_Set", new Vector4(metre, Mathf.Min(_capsWait[i], 0.1f), 0, 0)); c.SetComputeVectorParam(_shader, "_SeaSizes", sizes);
                c.SetComputeVectorParam(_shader, "_Break", new Vector4(1 - 0.46f / Mathf.Sqrt(much), 5, 0, 0)); c.SetComputeTextureParam(_shader, 2, "_SeaSlope", slope); c.SetComputeTextureParam(_shader, 2, "_SeaShift", shift);
                c.SetComputeTextureParam(_shader, 2, "_CapsIn", _caps[i]); c.SetComputeTextureParam(_shader, 2, "_CapsOut", _capsNew); c.DispatchCompute(_shader, 2, M / 8, M / 8, 1); c.CopyTexture(_capsNew, 0, 0, _caps[i], 0, 0); c.GenerateMips(_caps[i]);
                _capsMiddle[i] = middle; _capsKnown[i] = true; _capsWait[i] = 0;
            }
            _capsTurn = 1 - _capsTurn; _capsAt = new Vector4(eye.x, eye.z, 1 / (M * CapsMetre[0]), 1 / (M * CapsMetre[1])); c.SetGlobalTexture("_CapsNear", _caps[0]); c.SetGlobalTexture("_CapsFar", _caps[1]); c.SetGlobalVector("_CapsAt", _capsAt);
        }

        /// Everything a shader needs to know all foam (AllFoam in Sea.hlsl).
        internal static void Lend(CommandBuffer c, ComputeShader shader, int kernel)
        {
            bool caps = _capsAt.w > 0; c.SetComputeTextureParam(shader, kernel, "_CapsNear", caps ? _caps[0] : (Texture)Texture2D.blackTexture); c.SetComputeTextureParam(shader, kernel, "_CapsFar", caps ? _caps[1] : (Texture)Texture2D.blackTexture); c.SetComputeVectorParam(shader, "_CapsAt", _capsAt);
            c.SetComputeTextureParam(shader, kernel, "_Froth", Working ? _froth[_frothAt] : (Texture)Texture2D.blackTexture); c.SetComputeTextureParam(shader, kernel, "_FoamLace", FoamPattern.Texture);
        }

        // Water that was thrown up falls back in lumps for about a second, all over a round patch, and beats the surface white.
        private class Shower { public Vector3 At; public Vector2 Go; public float Wide, Begin; public readonly object[] Lumps = { new object(), new object(), new object(), new object(), new object(), new object(), new object() }; }
        private static readonly List<Shower> _rain = new List<Shower>();
        internal static void Rain(Vector3 at, float wide, Vector2 go) { _rain.RemoveAll(r => Time.time - r.Begin > 1.4f); _rain.Add(new Shower { At = at, Wide = wide, Go = go, Begin = Time.time }); }
        private static void Rains()
        {
            foreach (var r in _rain)
            {
                float age = Time.time - r.Begin; if (age < 0.2f || age > 1.4f) continue; float lump = 0.22f * r.Wide;
                for (int k = 0; k < r.Lumps.Length; k++)
                {
                    float way = k * 2.4f, off = r.Wide * Mathf.Sqrt((k + 0.5f) / r.Lumps.Length) * (0.5f + 0.4f * age); var at = r.At + new Vector3(Mathf.Cos(way) * off + r.Go.x * 0.6f, lump * Mathf.Cos(age * 15 + k * 1.7f), Mathf.Sin(way) * off + r.Go.y * 0.6f);
                    Add(r.Lumps[k], at, at, lump, r.At.y);
                }
            }
        }

        // What moves through the water nearby, now and at the step before.
        // The lifepod and vehicle bays float in one place, too slow for the white water of hulls: they get the foam that washes along walls (Waterline), as circles.
        private class Round { public Rigidbody Body; public WorldForces Forces; public Vector3 Middle; public float Wide, Half; public Constructor Bay; public bool Open; }
        private static readonly Dictionary<WorldForces, Round> _rounds = new Dictionary<WorldForces, Round>(); private static readonly List<Round> _floating = new List<Round>(); private static readonly Vector4[] _floats = new Vector4[4];
        /// What floats in one place near by: middle, radius, how much it is in the water; for tests.
        public static IEnumerable<Vector4> Floating => _floats;
        private static void Lies(WorldForces f)
        {
            if (!_rounds.TryGetValue(f, out var r) || r?.Bay != null && r.Open != r.Bay.deployed) // a vehicle bay is almost twice as wide when it is unfolded
            {
                r = null; var bay = f.GetComponent<Constructor>(); if ((bay != null || f.GetComponent<EscapePod>() != null) && Box(f.useRigidbody, out var lo, out var hi)) { var half = (hi - lo) / 2; float scale = Mathf.Abs(f.useRigidbody.transform.lossyScale.x); r = new Round { Body = f.useRigidbody, Forces = f, Middle = (hi + lo) / 2, Wide = (half.x + half.z) / 2 * scale, Half = half.y * scale, Bay = bay, Open = bay != null && bay.deployed }; }
                _rounds[f] = r;
            }
            if (r != null && _floating.Count < _floats.Length) _floating.Add(r);
        }
        private static void Float(float level)
        {
            for (int i = 0; i < _floats.Length; i++)
            {
                _floats[i] = Vector4.zero; if (i >= _floating.Count || _floating[i].Body == null || !_floating[i].Body.gameObject.activeInHierarchy) continue; var r = _floating[i]; var p = r.Body.transform.TransformPoint(r.Middle); float water = Afloat.Follows(r.Forces, out float own) && own != 0 ? own : level;
                _floats[i] = new Vector4(p.x, p.z, r.Wide, Mathf.Clamp01((water - p.y + r.Half) * 3) * Mathf.Clamp01((p.y + r.Half - water) * 3));
            }
        }
        private static void Look(Vector3 eye, float level)
        {
            if (Time.unscaledTime - _looked > 0.25f || Time.unscaledTime < _looked)
            {
                _looked = Time.unscaledTime; _near.Clear(); _floating.Clear(); if (_bodies.Count > 400) _bodies.Clear(); if (_rounds.Count > 400) _rounds.Clear();
                foreach (var f in All(WorldForcesManager.Instance)) if (f != null && f.useRigidbody != null && f.gameObject.activeInHierarchy)
                { var p = f.transform.position; if (Mathf.Abs(p.y - level) < 10 && new Vector2(p.x - eye.x, p.z - eye.z).sqrMagnitude < 55 * 55) Lies(f); if (f.useRigidbody.isKinematic) continue; float reach = f.useRigidbody.mass > 3000 ? 240 : 55; if (Mathf.Abs(p.y - level) < 25 && new Vector2(p.x - eye.x, p.z - eye.z).sqrMagnitude < reach * reach) _near.Add(f); }
                _near.Sort((a, b) => Rank(b, eye).CompareTo(Rank(a, eye)));
            }
            _now.Clear(); _is.Clear(); Float(level);
            foreach (var x in Extra) Add(x.Who, x.A, x.B, x.Wide, level);
            Rains();
            var pl = Player.main; if (pl != null && pl.GetVehicle() == null && pl.GetCurrentSub() == null && pl.playerController != null) { var p = pl.transform.position; Add(pl, p + Vector3.down * 0.2f, p + Vector3.down * 0.7f, 0.42f, level + Sea.Here); }
            foreach (var f in _near)
            {
                if (_now.Count >= Most) break; if (f == null || f.useRigidbody == null) continue; if (!_bodies.TryGetValue(f, out var b)) _bodies[f] = b = Shape(f.useRigidbody); if (b.Wide < 0.05f) continue;
                var t = f.useRigidbody.transform; float water = Afloat.Follows(f, out float own) && own != 0 ? own : level; Add(f, t.TransformPoint(b.A), t.TransformPoint(b.B), b.Wide, water);
            }
            var swap = _was; _was = _is; _is = swap;
        }
        private static float Rank(WorldForces f, Vector3 eye) => f == null || f.useRigidbody == null ? 0 : Mathf.Pow(Mathf.Max(f.useRigidbody.mass, 0.1f), 0.5f) / (10 + (f.transform.position - eye).magnitude);
        private static void Add(object who, Vector3 a, Vector3 b, float wide, float level)
        {
            // How far it presses the water down: more the wider it is and the more of it is under water, less and less the deeper it dives.
            float top = Mathf.Max(a.y, b.y) + wide - level, low = Mathf.Min(a.y, b.y) - wide - level, wet = Mathf.Clamp01(-low / Mathf.Max(top - low, 0.01f)), deep = Mathf.Max(0, -top);
            var p = new Pose { A = new Vector2(a.x, a.z), B = new Vector2(b.x, b.z), Wide = Mathf.Max(wide * 1.25f, 0.4f), Tall = Mathf.Min(0.42f * wide, 0.5f) * wet * Mathf.Exp(-deep / (0.6f * wide + 0.3f)) };
            p.White = wide < 0.2f || wet <= 0 ? 0 : Mathf.Clamp01(wet * 2.5f) * Mathf.Exp(-deep / (0.25f * wide + 0.15f)); // small creatures make none, and a hull that is well under water neither
            if (p.Tall < 0.002f) p.Tall = 0; _is[who] = p; if (!_was.TryGetValue(who, out var old)) return; // it has to be known where it came from
            if ((p.A - old.A).sqrMagnitude > 9 || p.Tall + old.Tall <= 0) return; if (_now.Count < Most) _now.Add(new KeyValuePair<Pose, Pose>(old, p));
        }
        /// The capsule taken for a thing, for tests.
        public static string Describe(Rigidbody body) { var b = Shape(body); return $"capsule from {b.A} to {b.B}, {b.Wide:0.00} m to each side"; }
        // The capsule that fits a thing best, from the shapes the game uses to let things collide.
        private static Body Shape(Rigidbody body)
        {
            if (!Box(body, out var lo, out var hi)) return new Body(); Vector3 half = (hi - lo) / 2, mid = (hi + lo) / 2, scale = body.transform.lossyScale; int longest = half.x > half.y && half.x > half.z ? 0 : half.y > half.z ? 1 : 2;
            float wide = (half.x + half.y + half.z - half[longest]) / 2, reach = Mathf.Max(0, half[longest] - wide); var way = Vector3.zero; way[longest] = reach; return new Body { A = mid - way, B = mid + way, Wide = wide * Mathf.Abs(scale.x) };
        }
        /// The box around all shapes a thing collides with, in its own space.
        public static bool Box(Rigidbody body, out Vector3 lo, out Vector3 hi)
        {
            bool any = false; lo = hi = Vector3.zero; var root = body.transform;
            foreach (var c in body.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled || c.isTrigger || c.attachedRigidbody != body) continue; Bounds b;
                if (c is BoxCollider x) b = new Bounds(x.center, x.size); else if (c is SphereCollider s) b = new Bounds(s.center, Vector3.one * (s.radius * 2)); else if (c is MeshCollider m && m.sharedMesh != null) b = m.sharedMesh.bounds;
                else if (c is CapsuleCollider k) { var size = Vector3.one * (k.radius * 2); size[k.direction] = Mathf.Max(k.height, k.radius * 2); b = new Bounds(k.center, size); } else continue;
                for (int i = 0; i < 8; i++)
                {
                    var p = root.InverseTransformPoint(c.transform.TransformPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1))));
                    if (any) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); } else { lo = hi = p; any = true; }
                }
            }
            return any;
        }
    }
}
