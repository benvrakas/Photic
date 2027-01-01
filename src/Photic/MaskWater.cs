using System;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The water that runs off the diver's mask after coming up or stepping out of the water. The game says when (LensWaterController); it bends the whole picture for 1.5 s.
    /// Here a sheet of water one sees clearly through thins from the top, tears and runs off in thin streams within a second, then drops are left in uneven clusters: many specks, a few large ones, each of several bulges that flow together, so none is round. Only the heaviest run: down in jerks, taking others along, with a wet track behind them that dries out and a few beads. They follow the head: down is down, and a quick turn throws them aside. Gone after about five seconds, or at once under water: the way over the glass and what stays hanging, by the same physics as on the windows of vehicles (Drop.cs).
    /// Each part of the glass is asked by itself whether it is above the water of this picture: with the eye at the surface the upper part has drops and the lower part none.
    /// Who steers a vehicle has its turning, speeding up and falling on the mask as on the window.
    /// In rain, drops keep landing on it wherever the head is under the open sky, fewer the lower one looks, until one gets under a roof or into a vehicle.
    /// Going under: a short rush of air up the glass. The waterline that crosses the view then is the real sea's (Sea.cs).
    public static class MaskWater
    {
        [StructLayout(LayoutKind.Sequential)] private struct Drawn { public Vector2 At; public float Size, Seed; public Vector2 Middle; public float Whole; }
        private const int Most = 420, MostDrawn = 1400; private const float Metre = 0.05f; // half the height of a diving mask's glass is half the height of the view
        private static readonly Drop[] _all = new Drop[Most]; private static readonly Drawn[] _drawn = new Drawn[MostDrawn]; private static int _n, _frame; private static bool _under, _above; private static float _since = 99, _seed, _wide = 1.78f; private static Quaternion _look;
        private static RenderTexture _track; private static ComputeBuffer _buffer; private static Material _material; private static readonly System.Random _random = new System.Random(4);
        private static bool Ours => Flat.On && Settings.MaskOn.On && Settings.FlatMask > 0;
        private static float R => (float)_random.NextDouble();
        private static float _falls, _rate; private static LensWater _lens; private static Camera _of;
        // Where drops come to lie when the water leaves the glass (z: how large), and which of these places are under water now. _line: metres a place of the glass is under water, for its x, its y and in the middle.
        private const int Places = 270; private static readonly Vector3[] _place = new Vector3[Places]; private static readonly bool[] _sunk = new bool[Places]; private static Vector3 _line = Dry; private static bool _drowned, _wipe, _dry = true; private static readonly Vector3 Dry = new Vector3(0, 0, -99);
        private static float Deep(Vector2 p) => _line.x * p.x + _line.y * p.y + _line.z; private static float Half => Mathf.Abs(_line.x) * _wide + Mathf.Abs(_line.y); private static bool Covered => _line.z > Half;
        /// For tests.
        public static string State => $"{_n} drops on the mask, {_since:0.0} s after {(_under ? "going under" : "coming up")}, rain on it {_falls:0.00}"; public static int Count => _n;
        public static Vector2 Moving { get { var sum = Vector2.zero; for (int i = 0; i < _n; i++) sum += _all[i].Go; return sum / Mathf.Max(1, _n); } } // halves of the view a second
        public static int Sunk { get { int many = 0; for (int i = 0; i < _n; i++) if (Deep(_all[i].At) > 0) many++; return many; } }

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string n) => new HarmonyMethod(typeof(MaskWater), n); h.Patch(AccessTools.Method(typeof(LensWater), "CreateSplash"), prefix: Mine(nameof(Begin)));
            h.Patch(AccessTools.Method(typeof(LensWater), "OnPreRender"), prefix: Mine(nameof(Before))); h.Patch(AccessTools.Method(typeof(LensWater), "OnRenderImage"), prefix: Mine(nameof(Draw)));
        }
        private static bool Begin(LensWater __instance, ref float ___startTime)
        {
            if (!Ours) return true; ___startTime = Time.time; if (Covered || !_under && _since <= 1.2f) return false; __instance.enabled = true; Start(); for (int i = 0; i < Places; i++) if (!(_sunk[i] = Deep(_place[i]) > 0)) Put(i); return false; // who bobs up and down has the film running off already
        }
        // The glass comes out of the water.
        private static void Start()
        {
            if (!_under && _since <= 1.2f) return; _under = false; _since = 0; _seed = R * 50; _n = 0; _wipe = true; var middles = new Vector3[14]; for (int i = 0; i < middles.Length; i++) middles[i] = new Vector3((R * 2 - 1) * _wide, R * 2 - 1, 0.04f + 0.30f * R * R);
            for (int i = 0; i < Places; i++)
            {
                float kind = R; var m = middles[(int)(R * R * (middles.Length - 0.01f))]; float turn = R * 6.283f, far = m.z * Mathf.Sqrt(-2 * Mathf.Log(Mathf.Max(R, 1e-4f))); // more drops in the first clusters than in the last
                var at = kind < 0.97f && R < 0.8f ? new Vector2(m.x + Mathf.Cos(turn) * far, m.y + Mathf.Sin(turn) * far) : new Vector2((R * 2 - 1) * _wide, R * 2 - 1); _place[i] = new Vector3(at.x, at.y, kind < 0.68f ? 0.003f + 0.005f * R * R : kind < 0.94f ? 0.009f + 0.014f * R * R : 0.027f + 0.022f * R * R);
            }
        }
        private static void Put(int i) { if (i < Places * Mathf.Min(1, Settings.FlatMask)) Add(_place[i], _place[i].z); }
        private static void Add(Vector2 at, float size, float dries = 1) { if (_n < Most) _all[_n++] = new Drop { At = at, Size = size, Left = 0.3f + 0.6f * R, Seed = R * 100, Dries = dries * ((size < 0.0085f ? 0.5f : 0.67f) + 0.33f * R), Bulges = size < 0.005f ? 1 : size < 0.018f ? 2 + (int)(R * 2) : 4 + (int)(R * 3) }; }
        // The glass is where the picture begins, and there the waves cross it, sloping as they do at the eye.
        private static void Line(Camera cam)
        {
            if (_dry || cam == null) { _line = Dry; return; } var t = cam.transform; float near = cam.nearClipPlane, up = near * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad); if (!Sea.Told(0, out var wave)) wave = Vector3.zero;
            float Down(Vector3 way) => wave.y * way.x + wave.z * way.z - way.y; _line = new Vector3(Down(t.right) * up, Down(t.up) * up, Sea.Above(t.position) + Down(t.forward) * near);
        }
        /// Every frame, from Flat.Follow: what of the glass is under the waves?
        internal static void Follow(Camera cam)
        {
            var p = Player.main; Ride.Tick(); bool dry = !Ours || cam == null || p == null || !Sea.Working || p.currentSub != null || p.GetVehicle() != null || p.currentEscapePod != null || p.IsInsideWalkable();
            if (cam != null && _of != cam) { _of = cam; _lens = cam.GetComponent<LensWater>(); } _dry = dry; Line(cam);
            Rain(cam, p); if (!Ours || _lens == null) { _above = _drowned = false; return; }
            if (Covered) { if (!_drowned) { _drowned = true; for (int i = 0; i < Places; i++) _sunk[i] = true; if (_above && _line.z < 1.5f) Dive(_lens); } _above = false; return; } // further down it was no dive but a jump of the camera
            if (_drowned) { _drowned = false; Start(); _lens.enabled = true; for (int i = 0; i < Places; i++) _sunk[i] = true; } _above = !dry && _line.z < 0;
            for (int i = 0; i < Places; i++) { float deep = Deep(_place[i]); if (_sunk[i] && deep < -0.002f) { _sunk[i] = false; Put(i); _lens.enabled = true; } else if (deep > 0) _sunk[i] = true; }
        }
        // How hard it rains on the mask now.
        private static void Rain(Camera cam, Player p)
        {
            _falls = 0; if (!Ours || Settings.MaskRain <= 0 || _under || cam == null || p == null || !Sea.Working || Weather.Rain <= 0.02f || p.currentSub != null || p.GetVehicle() != null || p.currentEscapePod != null || p.IsInsideWalkable()) return;
            if (_lens == null || Covered || !Roofs.Open(cam.transform.position)) return;
            _falls = Weather.Rain * Settings.MaskRain * Mathf.Clamp(0.65f + 0.8f * cam.transform.forward.y, 0.15f, 1.4f); _lens.enabled = true;
        }
        /// For Follow and tests. The air that the diver takes along: most of it streams past at once, a few small bubbles cling to the glass for a moment.
        public static void Dive(LensWater lens)
        {
            if (lens == null || !Ours) return; lens.enabled = true; _under = true; _n = 0; _since = 0; int many = Mathf.RoundToInt(400 * Mathf.Min(1, Settings.FlatMask));
            for (int i = 0; i < many && _n < Most; i++) { float side = R < 0.5f ? -1 : 1, x = side * (1 - 0.95f * R * R); _all[_n++] = new Drop { At = new Vector2(x * _wide, -1.1f - 1.5f * R * R + (i % 2 == 0 ? 0.5f + 1.5f * R * R : 0)), Size = 0.004f + 0.06f * Mathf.Pow(R, 3.5f), Seed = R * 100, Left = R < 0.12f ? 0.3f + 1.2f * R : 9, Air = true }; }
        }
        private static void Rise(Transform eye, float dt)
        {
            _look = eye.rotation; var up = new Vector2(Vector3.Dot(eye.right, Vector3.up), Vector3.Dot(eye.up, Vector3.up));
            for (int i = 0; i < _n;)
            {
                var d = _all[i]; float fast = 1.3f + 22 * d.Size + 0.5f * Mathf.Sin(d.Seed); bool clings = d.Left < 5 && d.At.y > -0.9f + 0.017f * d.Seed; if (clings) { fast = 0.015f; d.Left -= dt; if (d.Left < 0) d.Left = 9; } // lets go again after a moment
                float sway = Mathf.Sin(_since * (9 + d.Seed * 0.06f) + d.Seed) * (clings ? 0 : 0.25f); d.Go = Vector2.Lerp(d.Go, up * fast + new Vector2(up.y, -up.x) * sway, 1 - Mathf.Exp(-dt * 12)); d.At += d.Go * dt;
                if (d.At.y > 1.1f || Mathf.Abs(d.At.x) > _wide + 0.1f || _since > 3) { _all[i] = _all[--_n]; continue; } _all[i++] = d;
            }
        }
        private static bool Before(LensWater __instance) { if (!Ours) { _n = 0; _since = 99; _under = false; return true; } if (_under) { if (_n == 0 || Sea.Above(__instance.transform.position) < -0.05f) { _n = 0; _since = 99; _under = false; __instance.enabled = false; } return false; } if (_n == 0 && _falls <= 0 && _since > Mathf.Min(1.1f, Settings.MaskTime) || Covered && _since > 0.3f && Player.main != null && Player.main.IsUnderwater()) { _n = 0; _since = 99; __instance.enabled = false; } return false; }

        private static void Move(Transform eye, float dt)
        {
            var own = Ride.Craft != null ? Quaternion.Inverse(Ride.Look) * eye.rotation : eye.rotation; var turn = Quaternion.Inverse(_look) * own; _look = own; var by = new Vector2(Mathf.DeltaAngle(0, turn.eulerAngles.y), Mathf.DeltaAngle(0, turn.eulerAngles.x)); if (by.magnitude > 40) by = Vector2.zero; var thrown = new Vector2(-by.x, by.y) * 0.004f / Mathf.Max(dt, 0.004f); thrown = Vector2.ClampMagnitude(thrown, 2.5f);
            var down = new Vector2(Vector3.Dot(eye.right, Vector3.down), Vector3.Dot(eye.up, Vector3.down)); thrown *= 0.65f; // by choice: they move half as far as they did. Half the force would leave a quarter to two fifths, for a drop hangs until it is pulled hard enough
            if (Ride.Craft != null)
            {
                // What the vehicle does moves them as it moves those on its window.
                var spin = Quaternion.Inverse(eye.rotation) * (Ride.Look * Ride.Turning); var push = Ride.Look * Ride.Pull - Vector3.down; thrown += Vector2.ClampMagnitude(new Vector2(-spin.y, spin.x) * 0.008f + new Vector2(Vector3.Dot(eye.right, push), Vector3.Dot(eye.up, push)), 2.5f);
            }
            thrown *= Settings.MaskSway;
            for (int i = 0; i < _n; i++)
            {
                if (!_all[i].Run(down + thrown, dt, Metre, dt)) continue; var d = _all[i]; _all[i].Left = 0.5f + 3.5f * R * R; Add(d.At - d.Go.normalized * d.Size * 1.1f + new Vector2((R - 0.5f) * d.Size, 0), 0.002f + 0.0045f * R * R, d.Dries);
            }
            Drop.Merge(_all, _n, 0.045f); float ages = dt / Mathf.Max(Settings.MaskTime, 0.1f);
            _rate = _falls > 0 ? _rate + dt * _falls * 75 * Mathf.Min(1.3f, Settings.FlatMask) : 0; while (_rate > 1) { _rate--; float kind = R; var at = new Vector2((R * 2 - 1) * _wide, R * 2 - 1); if (Deep(at) < 0) Add(at, kind < 0.62f ? 0.003f + 0.006f * R * R : kind < 0.94f ? 0.009f + 0.014f * R * R : 0.022f + 0.014f * R); }
            for (int i = 0; i < _n;) { _all[i].Dries -= ages; var d = _all[i]; if (d.Size < 0.001f || d.Dries <= 0 || Deep(d.At) > 0 || Mathf.Abs(d.At.x) > _wide + 0.1f || Mathf.Abs(d.At.y) > 1.12f) _all[i] = _all[--_n]; else i++; }
        }
        private static bool Draw(LensWater __instance, RenderTexture source, RenderTexture destination)
        {
            if (Upscaler.Later(__instance) || !Ours) return true; float dry = 0; if (_frame != Time.frameCount) { _frame = Time.frameCount; _wide = (float)source.width / source.height; Line(_of); /* the camera may have moved since Follow */ _since += Time.deltaTime; float dt = Mathf.Min(Time.deltaTime, 0.05f); dry = dt * Drop.WayDries * Settings.MaskTime.Default / Mathf.Max(Settings.MaskTime, 0.1f); if (_under) Rise(__instance.transform, dt); else Move(__instance.transform, dt); }
            if (_material == null) { _material = new Material(Plugin.Shader<Shader>("MaskWater.shader")) { hideFlags = HideFlags.HideAndDontSave }; _buffer = new ComputeBuffer(MostDrawn, Marshal.SizeOf(typeof(Drawn))); _material.SetBuffer("_MaskDrops", _buffer); }
            int shown = 0;
            for (int i = 0; i < _n; i++)
            {
                var d = _all[i]; if (d.Air) { _drawn[shown++] = new Drawn { At = d.At, Size = d.Size, Seed = d.Seed * 0.01f }; continue; } float size = d.Shrunk(Settings.MaskTime), drawnOut = 1 + Mathf.Min(0.9f, d.Go.magnitude); // a running one is longer than wide
                for (int k = 0; k < d.Bulges && shown < MostDrawn; k++) { var b = d.Bulge(k); _drawn[shown++] = new Drawn { At = d.At + new Vector2(b.x / Mathf.Sqrt(drawnOut), b.y * drawnOut) * size, Size = size * b.z, Seed = d.Go.sqrMagnitude > 0.0025f && k == 0 ? size : 0, Middle = d.At, Whole = size }; }
            }
            _buffer.SetData(_drawn, 0, 0, Mathf.Max(1, shown)); _material.SetVector("_MaskLine", _line / Mathf.Max(new Vector2(_line.x, _line.y).magnitude, 1e-4f)); _material.SetVector("_MaskSet", new Vector4(_wide, _since, Mathf.Min(1.5f, Settings.FlatMask), _seed)); int w = source.width, h = source.height;
            var high = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); high.filterMode = FilterMode.Bilinear; high.wrapMode = TextureWrapMode.Clamp; UnityEngine.Graphics.SetRenderTarget(high); GL.Clear(false, true, Color.clear);
            if (shown > 0) { _material.SetPass(_under ? 1 : 0); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, shown); } _material.SetTexture("_MaskHeight", high);
            if (_under) { UnityEngine.Graphics.Blit(source, destination, _material, 5); RenderTexture.ReleaseTemporary(high); return false; }
            // The wet tracks stay from frame to frame and dry from their edges.
            if (_track == null || _track.width != w / 2 || _track.height != h / 2 || _wipe) { _wipe = false; if (_track != null) _track.Release(); _track = new RenderTexture(w / 2, h / 2, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear) { name = "Photic tracks on the mask", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; UnityEngine.Graphics.SetRenderTarget(_track); GL.Clear(false, true, Color.clear); }
            UnityEngine.Graphics.SetRenderTarget(_track); _material.SetFloat("_MaskDry", dry); _material.SetPass(2); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 3, 1); if (shown > 0) { _material.SetPass(3); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, shown); } _material.SetTexture("_MaskTrack", _track);
            // What a drop shows is small, so it comes from a small copy of the picture.
            var half = RenderTexture.GetTemporary(w / 2, h / 2, 0, source.format); var small = RenderTexture.GetTemporary(w / 4, h / 4, 0, source.format); half.filterMode = small.filterMode = FilterMode.Bilinear; UnityEngine.Graphics.Blit(source, half); UnityEngine.Graphics.Blit(half, small); _material.SetTexture("_MaskSmall", small);
            UnityEngine.Graphics.Blit(source, destination, _material, 4); foreach (var r in new[] { high, half, small }) RenderTexture.ReleaseTemporary(r); return false;
        }
    }
}
