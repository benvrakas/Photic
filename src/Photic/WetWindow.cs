using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The larger drops on the window of the vehicle one steers, each with a life of its own (Drop.cs): they run down, lean over and run aside when the vehicle turns, hang still while it flies through the air and are blown outwards by its speed. While rain falls on the window, new ones land all the time. Each part of the pane is asked by itself whether it is under water: what comes out gets its drops, what goes under loses them, so a vehicle that is half in the water has them on its upper half.
    /// Their places are directions from the seat, so one map holds every kind of canopy. WetGlass.shader draws them into a picture of the view (pass 1) and the ways they took into a map (passes 2 and 3), and shows both on the panes. The small specks beside them are the painted ones of all wet glass, which hold on to the pane as real ones do.
    public static class WetWindow
    {
        [StructLayout(LayoutKind.Sequential)] private struct Drawn { public Vector2 At; public float Size, Seed; public Vector2 Go; public float Bulges, Spare; }
        private const int Most = 420, Bulges = 6, Map = 1024; private const float Unit = 0.5f, Reach = 2.7f, Full = 300, Largest = 0.018f; // radians in one unit of length; how far the drops go from the middle of the view ahead, 77 degrees; drops that a pane in the rain holds; metres
        private static readonly Drop[] _all = new Drop[Most]; private static readonly Drawn[] _drawn = new Drawn[Most]; private static int _n, _shown; private static ComputeBuffer _buffer; private static RenderTexture _track; private static bool _bare; private static readonly System.Random _random = new System.Random(6);
        private static Transform _craft; private static Vector3 _seat; private static float _rate, _dry, _metre = 0.5f, _clear = 12; internal static readonly int View = Shader.PropertyToID("_WetWindow");
        private static float R => (float)_random.NextDouble();
        /// For tests.
        public static string State => $"{_n} drops on the window, {Running} of them run, {Sunk} of them under water, {_out} of {Places} places above it, pull {Ride.Pull.magnitude:0.00}, turning {Ride.Turning.magnitude:0} degrees/s, speed {Ride.Speed.magnitude:0.0} m/s, clear after {_clear:0.0} s, {_metre:0.00} m in a unit"; public static int Count => _n;
        /// For tests: how fast the drops move on average, in halves of the view a second, to the right and up.
        public static Vector2 Moving { get { var sum = Vector2.zero; for (int i = 0; i < _n; i++) sum += _all[i].Go; return sum / Mathf.Max(1, _n); } }
        /// For tests: drops on parts of the pane that are more than 5 cm under water.
        public static int Sunk { get { int many = 0; if (_craft != null) for (int i = 0; i < _n; i++) if (Deep(_all[i].At) > 0.05f) many++; return many; } }
        private static int Running { get { int many = 0; for (int i = 0; i < _n; i++) if (_all[i].Go != Vector2.zero) many++; return many; } }
        /// For tests: how fast they move away from the middle of the view ahead.
        public static float Outward { get { float sum = 0; for (int i = 0; i < _n; i++) sum += Vector2.Dot(_all[i].Go, _all[i].At.normalized); return sum / Mathf.Max(1, _n); } }
        internal static void Off() { _craft = null; _n = 0; }

        private static Vector3 Way(Vector2 p) { float far = p.magnitude * Unit; return far < 1e-5f ? Vector3.forward : new Vector3(p.x, p.y, 0) * (Mathf.Sin(far) / p.magnitude) + Vector3.forward * Mathf.Cos(far); }
        // What pulls at a place of the pane, along the pane.
        private static Vector2 Along(Vector3 pull, Vector2 p) { var d = Way(p); float far = p.magnitude; if (far < 1e-4f) return pull; Vector2 o = p / far, round = new Vector2(-o.y, o.x); float s = Mathf.Sin(far * Unit), c = Mathf.Cos(far * Unit); return o * Vector3.Dot(pull, new Vector3(o.x * c, o.y * c, -s)) + round * Vector2.Dot(pull, round); }
        private static void Add(Vector2 at, float size, float dries) { if (_n < Most) _all[_n++] = new Drop { At = at, Size = size / _metre, Left = 0.3f + 0.6f * R, Seed = R * 100, Dries = dries, Bulges = size < 0.0016f ? 1 : size < 0.0045f ? 2 + (int)(R * 2) : 4 + (int)(R * 3) }; } // size in metres
        private static float Large() { float kind = R; return kind < 0.70f ? 0.0025f + 0.005f * R * R : kind < 0.93f ? 0.007f + 0.006f * R : 0.012f + 0.005f * R; }
        // Where drops come to lie when the water leaves the pane (z: how large, in metres), in clusters with bare glass between them, and which of these places are under water now.
        private const int Places = 300, Slot = 33; private static readonly Vector3[] _place = new Vector3[Places]; private static readonly bool[] _sunk = new bool[Places]; private static int _out; private static bool _dived; // of Sea.Ask
        private static Vector3 _middle, _sea, _boxLow, _boxHigh, _eyeIn; private static Quaternion _into; private static float _per = 1; // the seat; height of the sea there and how it slopes; the pane's box and the seat in the vehicle's own space, and from the view ahead into that
        private static void Scatter()
        {
            var middles = new Vector3[18]; for (int i = 0; i < middles.Length; i++) { var m = Anywhere(); middles[i] = new Vector3(m.x, m.y, 0.08f + 0.5f * R * R); }
            for (int i = 0; i < Places; i++) { var m = middles[(int)(R * R * (middles.Length - 0.01f))]; float a = R * 6.283f, far = m.z * Mathf.Sqrt(-2 * Mathf.Log(Mathf.Max(R, 1e-4f))); var at = R < 0.5f ? new Vector2(m.x + Mathf.Cos(a) * far, m.y + Mathf.Sin(a) * far) : Anywhere(); _place[i] = new Vector3(at.x, at.y, Large()); }
        }
        private static void Put(int i) { if (i < Places * Mathf.Min(1, Settings.WetStrength)) Add(_place[i], _place[i].z, 0.5f + 0.5f * R); }
        // How deep a place of the pane is under the sea, in metres. The pane is as far away as its box.
        private static float Deep(Vector2 p)
        {
            var way = Way(p); var d = _into * way * _per; float far = 6; for (int k = 0; k < 3; k++) if (Mathf.Abs(d[k]) > 1e-4f) { float t = ((d[k] > 0 ? _boxHigh[k] : _boxLow[k]) - _eyeIn[k]) / d[k]; if (t > 0 && t < far) far = t; }
            var at = Ride.Look * way * Mathf.Max(far, 0.3f); return _sea.x + _sea.y * at.x + _sea.z * at.z - _middle.y - at.y;
        }
        private static Vector2 Anywhere() { float a = R * 6.283f, far = Reach * 0.97f * Mathf.Sqrt(R); return new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * far; }

        /// Every picture, before it is drawn. on: a vehicle with a window is steered (Ride.cs). wet: it has not dried since it came up. raining: how hard on this window, 0 to 1. clear: seconds until the pane is dry; metre: metres in one unit, from how far away the pane is; low, high: the pane's box in the vehicle's own space.
        internal static bool Tick(Vector3 eye, bool wet, float raining, float clear, float metre, Vector3 low, Vector3 high)
        {
            var craft = Ride.Craft; if (craft == null || Settings.WetSway <= 0) { Off(); return false; }
            _clear = Mathf.Max(clear, 0.1f); _metre = metre; float dt = Mathf.Min(Time.deltaTime, 0.05f); var look = Ride.Look; var seat = Quaternion.Inverse(look) * (eye - craft.position); bool got = craft != _craft;
            if (got) { Off(); _craft = craft; _seat = seat; _bare = true; Scatter(); } if ((seat - _seat).sqrMagnitude > 0.15f * 0.15f) _seat = seat;
            _middle = craft.position + look * _seat; _boxLow = low; _boxHigh = high; _eyeIn = craft.InverseTransformPoint(_middle); _into = Quaternion.Inverse(craft.rotation) * look; _per = 1 / Mathf.Max(craft.lossyScale.x, 1e-3f);
            _sea = new Vector3(Sea.Working ? Sea.Level + Sea.Here : Ocean.GetOceanLevel(), 0, 0); if (Sea.Working) { Sea.Ask(Slot, _middle, 0.5f); if (!got && Sea.Told(Slot, out var wave)) { _sea.y = wave.y; _sea.z = wave.z; } }
            if (_sea.x - _middle.y > 8) { if (!_dived) { _dived = true; for (int i = 0; i < Places; i++) _sunk[i] = true; Scatter(); } _n = 0; _shown = 0; _out = 0; _bare = true; return true; } _dived = false;
            // A quarter of the places in every picture: what came out of the water gets its drop.
            for (int i = got ? 0 : Time.frameCount & 3; i < Places; i += got ? 1 : 4) { float deep = Deep(_place[i]); if (got) { _sunk[i] = deep > 0; if (!_sunk[i] && wet && (i & 1) == 0) Put(i); } else if (_sunk[i] && deep < -0.02f) { _sunk[i] = false; Put(i); } else if (deep > 0.02f) _sunk[i] = true; }
            _out = 0; foreach (bool s in _sunk) if (!s) _out++;
            float strength = Settings.WetSway; var own = Quaternion.Inverse(look) * Ride.Speed; float air = Ride.Speed.magnitude;
            int turnOf = Time.frameCount & 3; bool quick = dt < 0.02f;
            for (int i = 0; i < _n; i++)
            {
                if (_all[i].Go == Vector2.zero && (i & 3) != turnOf) continue; // what hangs still is asked in every fourth picture whether it still does
                // The forces on a running one are worked out in every second picture, for they cost most; it moves in every one.
                if (quick && _all[i].Go != Vector2.zero && (i + turnOf & 1) != 0) { if (_all[i].Glide(dt) && _n <= Most * 0.8f) Shed(i); continue; }
                var way = Way(_all[i].At); var wind = (Vector3.Dot(own, way) * way - own) * (air * 0.01f); var thrown = Vector3.Cross(way, Ride.Turning) * 0.008f; // the pane turns away below the drop: it stays behind
                var pull = Along(Ride.Pull + Vector3.ClampMagnitude(wind + thrown, 2.5f) * strength, _all[i].At); if (_all[i].Run(pull, dt, metre, quick ? dt * 2 : dt) && _n <= Most * 0.8f) Shed(i); // room for what rain adds
            }
            Drop.Merge(_all, _n, Largest / metre); float ages = dt / _clear;
            for (int i = 0; i < _n;) { _all[i].Dries -= ages; if (_all[i].Size * metre < 0.0006f || _all[i].Dries <= 0 || _all[i].At.sqrMagnitude > Reach * Reach || (i & 3) == turnOf && Deep(_all[i].At) > 0.02f) _all[i] = _all[--_n]; else i++; }
            if (raining > 0.02f) { _rate += dt * raining * Full * Mathf.Min(1.3f, Settings.WetStrength) / (_clear * 0.5f); while (_rate > 1) { _rate--; if (_n == Most) { int old = (int)(R * (Most - 1)); if (_all[old].Size * metre < 0.003f) _all[old] = _all[--_n]; } var at = Anywhere(); if (Deep(at) < 0) Add(at, Large() * 0.8f, 0.5f + 0.5f * R); } } // about as many as dry and run off meanwhile; on a full window one takes the place of a small bead
            _dry = dt * Drop.WayDries / Mathf.Max(Settings.WetTime, 0.02f); Show(); return true;
        }
        // A bead stays behind on the way.
        private static void Shed(int i) { var d = _all[i]; _all[i].Left = 0.5f + 3.5f * R * R; Add(d.At - d.Go.normalized * d.Size * 1.1f + new Vector2(R - 0.5f, R - 0.5f) * d.Size, 0.001f + 0.0015f * R * R, d.Dries * (0.5f + 0.5f * R)); }
        // Where they are in the world and the shape of their bulges is worked out in WetGlass.shader.
        private static void Show() { for (int i = 0; i < _n; i++) { var d = _all[i]; _drawn[i] = new Drawn { At = d.At, Size = d.Shrunk(_clear), Seed = d.Seed, Go = d.Go, Bulges = d.Bulges }; } _shown = _n; }
        /// Into the commands that draw the panes, before the first of them.
        internal static void Draw(CommandBuffer c, Material m, int wide, int high)
        {
            if (_buffer == null) _buffer = new ComputeBuffer(Most, Marshal.SizeOf(typeof(Drawn)));
            if (_track == null) { _track = new RenderTexture(Map, Map, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear) { name = "Photic, ways of the drops on the window", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; _bare = true; }
            if (!_track.IsCreated()) { _track.Create(); _bare = true; }
            if (_shown > 0) _buffer.SetData(_drawn, 0, 0, _shown); m.SetBuffer("_WetRunning", _buffer); m.SetTexture("_WetTrack", _track); m.SetMatrix("_WetAhead", Matrix4x4.Rotate(Quaternion.Inverse(Ride.Look))); m.SetVector("_WetSeat", _middle); m.SetVector("_WetMap", new Vector4(1 / (Unit * Reach), 1f / Map, _dry, Unit));
            c.SetRenderTarget(_track); if (_bare) { c.ClearRenderTarget(false, true, Color.clear); _bare = false; } else c.DrawProcedural(Matrix4x4.identity, m, 2, MeshTopology.Triangles, 3); if (_shown > 0) c.DrawProcedural(Matrix4x4.identity, m, 3, MeshTopology.Triangles, 6, _shown);
            c.GetTemporaryRT(View, wide, high, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); c.SetRenderTarget(View); c.ClearRenderTarget(false, true, Color.clear); if (_shown > 0) c.DrawProcedural(Matrix4x4.identity, m, 1, MeshTopology.Triangles, 6, _shown * Bulges);
        }
        internal static void Done(CommandBuffer c) => c.ReleaseTemporaryRT(View);
    }
}
