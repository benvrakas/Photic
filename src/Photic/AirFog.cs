using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Fog above the water (Air.hlsl, Air.compute): haze that is thickest at the sea, on some days a low, uneven layer of mist, and a bank of cloud that hides the two islands from afar. Follows the time of day and the weather, both from the game's clock alone.
    /// Stands in for the game's even haze, of which VolumeFog.shader and Sea.shader otherwise draw the same amount at every height. Under water nothing here runs.
    public static unsafe class AirFog
    {
        /// For tests: null follows the settings.
        public static bool? Force; public static float? ForceMist; public static double? ForceTime;
        /// For films of the islands: without the haze that hides them, ours or the game's.
        public static bool HideBanks;
        public static bool Working { get; private set; }
        /// The clouds around the islands are ours, and the game's domes of cloud are off.
        public static bool Banks { get; private set; }
        public static string State => Working ? $"fog in the air: haze {_haze.x * 1000:0.000} per km up to {_haze.y:0} m, mist {_haze.z * 1000:0.00} per km up to {_haze.w:0} m, rain veil {_rain.x * 1000:0.00} per km, around the islands {_bank[0]:0.00} {_bank[1]:0.00}, {_lampCount} lamps, grid {(_grid ? "on" : "off")}, light with shadows {_look.y:0.00}" : "the game's own haze";

        private const int Wide = 128, High = 72, Deep = 40, Side = 512, MapSide = 512, BankMetres = 8; private const float Near = 2, Far = 4000, WideMetres = 3000, NearMetres = 256;
        /// Loss per metre of the game's haze (uSkyManager.skyFogDensity). Ours has the same at the water on a fair day.
        private const float GamesHaze = 0.00015f;
        private static readonly Vector3[] Islands = { new Vector3(-728, 0, -1105), new Vector3(336, 0, 999) }; // the floating island, the mountain with the gun: where the game's own domes of cloud stand

        [StructLayout(LayoutKind.Sequential)] private struct Ask { public Vector4 U, V, W; public int X0, Y0, X1, Y1; public float Metre0, Metre1, Sea; public uint Side, Parts, Pad; public IntPtr Map; } // AirParams in native/PhoticNative/air.h
        [DllImport("../../../BepInEx/plugins/PhoticNative")] private static extern void SNM_Air(Ask* a);
        private struct Shine { public Vector3 At; public float Range; public Vector3 Color; public float Outer; public Vector3 Dir; public float Inner; }
        private const int MostLamps = 12; private static readonly Shine[] _lamps = new Shine[MostLamps]; private static readonly List<KeyValuePair<float, Light>> _near = new List<KeyValuePair<float, Light>>(); private static float _lookAgain; private static int _lampCount; private static ComputeBuffer _lampList;

        private static ComputeShader _s; private static Material _layer; private static CommandBuffer _c; private static readonly RenderTexture[] _cells = new RenderTexture[2]; private static RenderTexture _sum, _glow, _banks, _wisps; private static ComputeBuffer _map; private static IntPtr _mapAt;
        private static int _turn, _cast; private static bool _known, _wasDark, _grid; private static Vector4 _haze, _look, _banksAt, _wispsAt; private static readonly float[] _bank = new float[2];
        private static Vector3 _lastEye; private static Vector4 _lastX, _lastY, _lastZ;
        /// The plugin writes into this one; named before the rays so that Unity brings it into the right state (NativeRays.Record).
        internal static ComputeBuffer Map => _shades ? _map : null;

        internal static void Install() { IslandCloud.Install(); Shader.SetGlobalTexture("_AirCells", Sea.Nothing); _nothing = new ComputeBuffer(1, 4); _nothing.SetData(new[] { -1e6f }); Shader.SetGlobalBuffer("_AirShade", _nothing); Shader.SetGlobalVector("_SunMaps", Vector4.zero); Shader.SetGlobalTexture("_AirSum", Sea.Nothing); Shader.SetGlobalTexture("_AirGlow", Sea.Nothing); Shader.SetGlobalTexture("_AirSky", Texture2D.blackTexture); Shader.SetGlobalTexture("_AirBanks", Texture2D.blackTexture); Shader.SetGlobalTexture("_AirWisps", Texture2D.blackTexture); Shader.SetGlobalVector("_AirOn", Vector4.zero); } // an empty slot crashes the driver
        private static void Off() { if (!Working) return; Working = Banks = _known = false; IslandCloud.Forget(); Shader.SetGlobalVector("_AirOn", Vector4.zero); }

        private static ComputeBuffer _nothing; private static bool _shades; private static Vector3 _shadeEye; private static Ask _ask;
        /// The two maps of where the sun reaches (air.hlsl): for the fog above the water, and for the sun on the sea (Sea.shader), also with that fog off and from below. False: there are none, and the sun reaches everywhere.
        private static bool Shades(Vector3 eye, float sea, uSkyManager sky)
        {
            Vector3 sun = sky != null ? sky.SunDir.normalized : Vector3.down; bool dark = sun.y < -0.12f; Vector3 way = dark && sky != null ? -sky.GetRealLightDirection().normalized : sun;
            if (sky == null || Settings.ModeHere != 1 || !Sea.Working || way.y <= -0.02f || eye.y < sea - 100) { if (_shades) { _shades = false; _cast = 0; SNM_Air(null); Shader.SetGlobalVector("_SunMaps", Vector4.zero); } return false; }
            if (_map == null) { _map = new ComputeBuffer(Side * Side * 2, 4); var none = new float[Side * Side * 2]; for (int i = 0; i < none.Length; i++) none[i] = -1e6f; _map.SetData(none); _mapAt = _map.GetNativeBufferPtr(); }
            Vector3 u = Heavens.SunAxis(sky); u = (u - way * Vector3.Dot(u, way)).normalized; Vector3 v = Vector3.Cross(way, u).normalized; float m0 = WideMetres / Side, m1 = NearMetres / Side; var ask = new Ask { U = u, V = v, W = way, Metre0 = m0, Metre1 = m1, Sea = sea, Side = Side, Map = _mapAt };
            float eu = Vector3.Dot(eye, u), ev = Vector3.Dot(eye, v); ask.X0 = Mathf.FloorToInt(eu / m0) - Side / 2; ask.Y0 = Mathf.FloorToInt(ev / m0) - Side / 2; ask.X1 = Mathf.FloorToInt(eu / m1) - Side / 2; ask.Y1 = Mathf.FloorToInt(ev / m1) - Side / 2; ask.W.w = Vector3.Dot(eye, way) + 1500;
            if (!_shades || (eye - _shadeEye).sqrMagnitude > 60 * 60 || dark != _wasDark) _cast = 0; _wasDark = dark; _shadeEye = eye; _shades = true;
            ask.Parts = _cast < 2 ? 16u : (uint)Mathf.RoundToInt(Mathf.Lerp(1, 8, Heavens.Rush)); SNM_Air(&ask); _cast++; _ask = ask;
            Shader.SetGlobalBuffer("_AirShade", _map); Shader.SetGlobalVector("_SunU", u); Shader.SetGlobalVector("_SunV", v); Shader.SetGlobalVector("_SunW", way); Shader.SetGlobalVector("_SunMaps", new Vector4(m0, m1, Side, _cast > 2 ? 1 : 0)); Shader.SetGlobalVector("_SunMid", new Vector4(ask.X0 + Side / 2, ask.Y0 + Side / 2, ask.X1 + Side / 2, ask.Y1 + Side / 2));
            return true;
        }

        private static RenderTexture Make(string name, RenderTextureFormat kind) { var t = new RenderTexture(Wide, High, 0, kind, RenderTextureReadWrite.Linear) { name = "Photic air, " + name, dimension = TextureDimension.Tex3D, volumeDepth = Deep, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; t.Create(); return t; }
        private static RenderTexture MakeMap(string name, RenderTextureFormat kind) { var t = new RenderTexture(MapSide, MapSide, 0, kind, RenderTextureReadWrite.Linear) { name = "Photic mist, " + name, enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; t.Create(); return t; }
        private static float Smooth(float from, float to, float x) => Mathf.SmoothStep(0, 1, (x - from) / (to - from));

        private static float Luck(long n) { uint k = unchecked((uint)n * 2654435761u); k ^= k >> 15; k *= 2246822519u; k ^= k >> 13; k *= 3266489917u; k ^= k >> 16; return (k & 0xffff) / 65535f; }
        /// How much mist there is, 0 to 1, by the clock. Only on some days, how often is the player's choice: mostly around sunrise after a calm, clear night, until the sun burns it off, now and then at dusk or in a calm night, and after rain. Never in wind.
        /// It comes and goes everywhere at once and takes an hour of the game's day or longer.
        public static float MistNow(double clock, double weather, float hour, float often)
        {
            if (often <= 0) return 0; const double day = 1200; long n = (long)Math.Floor(clock / day), night = (long)Math.Floor(clock / day + 0.5); // a day begins at midnight, a night at noon
            float Wind(double t) => Mathf.Max(0, Weather.Swing(t + 300) * Settings.CloudChange); float Clouds(double t) => Weather.Swing(t) * Settings.CloudChange; double skew = weather - clock;
            float Lucky(long k, float chance) => Smooth(0, 0.12f, chance - Luck(k)) * Mathf.Lerp(0.5f, 1, Luck(k + 7919)); // how thick differs too
            double early = n * day + 0.2 * day + skew; float fit = (1 - Smooth(0.05f, 0.3f, Wind(early))) * Mathf.Lerp(1.25f, 0.6f, Smooth(-0.2f, 0.3f, Clouds(early - 150)));
            float dawn = Lucky(n * 3, often * 1.35f * fit) * Smooth(3, 5.8f, hour) * (1 - Smooth(7.2f, 10, hour));
            float dusk = 0.6f * Lucky(n * 3 + 1, often * 0.35f * fit) * Smooth(17, 19, hour) * (1 - Smooth(20, 22.5f, hour));
            float dark = 0.45f * Lucky(night * 3 + 2, often * 0.45f * fit) * Mathf.Max(Smooth(20, 22.5f, hour), 1 - Smooth(3, 5.5f, hour));
            float storm = Weather.Force ?? (Watch.InMenu ? Weather.Now : Weather.Storm(weather, Settings.Storms)), after = Weather.Force.HasValue ? 0 : 0.8f * Mathf.Min(1, often * 2) * Mathf.Clamp01(1.3f * (Weather.Storm(weather - 190, Settings.Storms) - storm));
            return Mathf.Max(Mathf.Max(dawn, dusk), Mathf.Max(dark, after)) * (1 - Smooth(0.08f, 0.4f, storm)) * (1 - Smooth(0.15f, 0.5f, Wind(weather)));
        }

        /// Called just before the player's camera draws, after the sky is painted.
        internal static void Tick(Camera cam, Vector3 eye, Vector4 corner, Vector4 right, Vector4 down, Vector4 x, Vector4 y, Vector4 z)
        {
            float sea = Ocean.GetOceanLevel(); var gi = Illumination.Main; var sky = uSkyManager.main;
            bool want = (Force ?? Settings.AirOn.On) && Heavens.Working && Sea.Working && gi != null && gi.Fog.Working && gi.Lamps.SunFade.w > -1000 && Sea.Above(eye) < 1.2f && sky != null && (Player.main == null || Player.main.displaySurfaceWater); // in the rooms of the Aurora the game shows neither sea nor fog
            bool shaded = Shades(eye, sea, sky); if (!want) { Off(); return; }
            if (_s == null)
            {
                _s = Plugin.Shader<ComputeShader>("Air.compute"); _c = new CommandBuffer { name = "Photic air" }; _cells[0] = Make("cells", RenderTextureFormat.RHalf); _cells[1] = Make("cells, before", RenderTextureFormat.RHalf); _sum = Make("added up", RenderTextureFormat.ARGBHalf); _banks = MakeMap("banks", RenderTextureFormat.RGHalf); _wisps = MakeMap("wisps", RenderTextureFormat.RHalf); _glow = Make("lamps", RenderTextureFormat.ARGBHalf);
                _lampList = new ComputeBuffer(MostLamps, 48);
            }
            Working = true; Banks = Settings.BankOn.On && !HideBanks && Player.main != null; _turn++;

            // ---- The day and the weather ----
            Vector3 sun = sky.SunDir.normalized, night = -sky.GetRealLightDirection().normalized; bool dark = sun.y < -0.12f; Vector3 way = dark ? night : sun;
            float change = Settings.AirChange, rain = Weather.Rain, cover = Heavens.Cover, low = 1 - Smooth(0.08f, 0.45f, sun.y), rush = Heavens.Rush;
            double clock = ForceTime ?? Watch.Clock; float times = Mathf.Max(0.3f, 1 + change * (0.8f * (cover - 0.45f) + 0.35f * low)), mist = ForceMist ?? MistNow(clock, clock + Watch.WeatherClock - Watch.Clock, sky.Timeline, Settings.AirOften);
            _haze = new Vector4(GamesHaze * Settings.AirAmount * times, Mathf.Max(Settings.AirHeight, 10), 0.003f * Settings.AirMist * mist, 9 * Settings.AirMistHeight);
            Rains(rain, sky);
            float high = Smooth(-0.02f, 0.08f, way.y), shadows = Settings.AirBeams * (dark ? 0.35f : 0.75f) * high;
            float mean = Mathf.Lerp(1, 0.3f, Smooth(0.25f, 1, cover) * Settings.CloudShadows); _look = new Vector4(mean, Mathf.Min(shadows, 2.5f), 0.3f, sea);

            // ---- Shadows: where the maps lie ----
            bool jump = !_known || (eye - _lastEye).sqrMagnitude > 60 * 60, any = shaded && high > 0 && Settings.AirBeams > 0; var ask = _ask; Vector3 u = ask.U, v = ask.V; float m0 = WideMetres / Side, m1 = NearMetres / Side;

            Lamps(gi, eye, sea); _grid = any || _lampCount > 0 || _haze.z > 0 && Settings.CloudShadows > 0; if (!_grid) _known = false; // fair night without mist: all by formula

            // ---- Work ----
            int cells = _turn & 1; var c = _c; c.Clear(); NativeRays.Time(c, NativeRays.Part.Air, false);
            c.SetGlobalVector("_AirOn", new Vector4(1, Near, Mathf.Log(Far / Near), _grid ? Deep : 0)); c.SetGlobalVector("_AirMore", new Vector4(Mathf.Max(0, eye.y - sea), _lampCount > 0 ? 1 : 0, eye.x, eye.z)); var round = Shader.GetGlobalTexture("_SkyMap"); if (round != null) c.SetGlobalTexture("_AirSky", round); c.SetGlobalVector("_AirX", x); c.SetGlobalVector("_AirY", y); c.SetGlobalVector("_AirZ", z); c.SetGlobalVector("_AirHaze", _haze); c.SetGlobalVector("_AirRain", _rain); c.SetGlobalVector("_AirVeil", new Vector4(_veil.x, _veil.y, _veil.z, Settings.RainClouds)); c.SetGlobalVector("_AirFlash", _flash); c.SetGlobalVector("_AirLook", _look);
            Color all = Heavens.Average; float grey = Smooth(0.5f, 0.95f, cover); c.SetGlobalVector("_AirAll", new Vector4(all.r, all.g, all.b, grey));
            float near = 1e9f; for (int i = 0; i < 2; i++)
            {
                // TRIAL(T-125): as one comes closer the cloud draws back behind the island (BankThick keeps the air around the eye clear), and it is gone ashore.
                float far = new Vector2(eye.x - Islands[i].x, eye.z - Islands[i].z).magnitude; near = Mathf.Min(near, far); _bank[i] = Banks && Settings.BankMist > 0 ? Smooth(0.45f * IslandCloud.Clear, 1.25f * IslandCloud.Clear, far) : 0; c.SetGlobalVector(i == 0 ? "_AirBankA" : "_AirBankB", new Vector4(Islands[i].x, sea, Islands[i].z));
            }
            if (near < 1100) Shore(eye, sea); else _shore = false; Vector4 land = Land; if (Settings.BankMist > 0) land = new Vector4(Mathf.Max(land.x, eye.x - 700), Mathf.Max(land.y, eye.z - 700), Mathf.Min(land.z, eye.x + 700), Mathf.Min(land.w, eye.z + 700)); // with the whole map loaded the islands only have to be hidden from afar
            bool cloud = _bank[0] + _bank[1] > 0; float newer = 0; if (cloud) newer = IslandCloud.Paint(c, eye, sea, (float)(clock * 0.35 % 200000), Islands, _bank, Settings.BankMist, new Vector4(all.r, all.g, all.b, grey)); else IslandCloud.Forget();
            c.SetGlobalVector("_AirBankSize", new Vector4(IslandCloud.Wide, cloud ? 1 : 0, newer, Banks && _shore ? 1 : 0)); c.SetGlobalVector("_AirLand", land);
            if (_haze.z > 0)
            {
                float blown = (float)(clock * 0.35 % 200000); c.SetComputeVectorParam(_s, "_AirWind", new Vector4(blown * 0.765f, blown * 0.644f, (float)(clock % 200000), Settings.AirVary)); // so slowly that only a time lapse shows it
                float Corner(float at, float metre) => (Mathf.Floor(at / metre) - MapSide / 2) * metre; // the maps lie still in the world
                _banksAt = new Vector4(Corner(eye.x, BankMetres), Corner(eye.z, BankMetres), 1f / (MapSide * BankMetres), 0); c.SetGlobalVector("_AirBanksAt", _banksAt); c.SetComputeTextureParam(_s, 3, "_BanksOut", _banks); c.DispatchCompute(_s, 3, MapSide / 8, MapSide / 8, 1); c.GenerateMips(_banks);
                _wispsAt = new Vector4(Corner(eye.x, 1), Corner(eye.z, 1), 1f / MapSide, 0); c.SetGlobalVector("_AirWispsAt", _wispsAt); c.SetComputeTextureParam(_s, 4, "_WispsOut", _wisps); c.DispatchCompute(_s, 4, MapSide / 8, MapSide / 8, 1); c.GenerateMips(_wisps);
                _banksAt.w = 62 * Settings.AirMistHeight; _wispsAt.w = _turn * 0.618034f % 1; c.SetGlobalVector("_AirBanksAt", _banksAt); c.SetGlobalVector("_AirWispsAt", _wispsAt); c.SetGlobalTexture("_AirBanks", _banks); c.SetGlobalTexture("_AirWisps", _wisps);
            }
            if (_haze.z > 0 || _lampCount > 0)
            {
                // Unity draws see-through things from far to near, by their middles: this one after all that are more than 3 m away and before the sea, whose middle is the eye.
                if (_layer == null) _layer = new Material(Plugin.Shader<Shader>("Mist.shader")) { hideFlags = HideFlags.HideAndDontSave }; _layer.SetFloat("_Inside", WaterFog.Inside ? 1 : 0);
                UnityEngine.Graphics.DrawProcedural(_layer, new Bounds(eye + (Vector3)z.normalized * 3, Vector3.one * 20000), MeshTopology.Triangles, 3, 1, cam, null, ShadowCastingMode.Off, false, 0);
            }
            if (!_grid) { NativeRays.Time(c, NativeRays.Part.Air, true); UnityEngine.Graphics.ExecuteCommandBuffer(c); _lastEye = eye; return; }
            float J(int b) { float f = 1, r = 0; int n = _turn % 1024 + 1; while (n > 0) { f /= b; r += f * (n % b); n /= b; } return r; }
            Vector4 V(float a, float b = 0, float d = 0, float e = 0) => new Vector4(a, b, d, e);
            float share = !_known || jump ? 1 : Mathf.Lerp(0.07f, 0.35f, Mathf.Max(rush, Lightning.Bright > 0 ? 0.5f : 0));
            c.SetComputeVectorParam(_s, "_AirSize", V(Wide, High, Deep, share)); c.SetComputeVectorParam(_s, "_AirCorner", corner); c.SetComputeVectorParam(_s, "_AirRight", right); c.SetComputeVectorParam(_s, "_AirDown", down); c.SetComputeVectorParam(_s, "_AirEye", eye);
            c.SetComputeVectorParam(_s, "_AirJitter", share >= 1 ? V(0, 0, 0.5f, 0) : V(J(2) - 0.5f, J(3) - 0.5f, J(5), any && _cast > 2 ? 1 : 0));
            c.SetComputeVectorParam(_s, "_AirOldEye", eye - _lastEye); c.SetComputeVectorParam(_s, "_AirOldX", _lastX); c.SetComputeVectorParam(_s, "_AirOldY", _lastY); c.SetComputeVectorParam(_s, "_AirOldZ", _lastZ);
            c.SetComputeVectorParam(_s, "_AirU", u); c.SetComputeVectorParam(_s, "_AirV", v); c.SetComputeVectorParam(_s, "_AirW", way); c.SetComputeVectorParam(_s, "_AirMap", V(m0, m1, Side)); c.SetComputeVectorParam(_s, "_AirMid", V(ask.X0 + Side / 2, ask.Y0 + Side / 2, ask.X1 + Side / 2, ask.Y1 + Side / 2));
            if (_lampCount > 0) { c.SetComputeIntParam(_s, "_AirLampCount", _lampCount); c.SetComputeBufferParam(_s, 2, "_AirLamps", _lampList); c.SetComputeTextureParam(_s, 2, "_Out", _glow); c.DispatchCompute(_s, 2, Wide / 8, (High + 7) / 8, 1); c.SetGlobalTexture("_AirGlow", _glow); }
            c.SetComputeBufferParam(_s, 0, "_AirShade", _map ?? _nothing); c.SetComputeTextureParam(_s, 0, "_Old", _cells[1 - cells]); c.SetComputeTextureParam(_s, 0, "_Cells", _cells[cells]);
            c.DispatchCompute(_s, 0, Wide / 4, (High + 3) / 4, Deep / 4);
            c.SetComputeTextureParam(_s, 1, "_Now", _cells[cells]); c.SetComputeTextureParam(_s, 1, "_Out", _sum); c.DispatchCompute(_s, 1, Wide / 8, (High + 7) / 8, 1); c.SetGlobalTexture("_AirSum", _sum); c.SetGlobalTexture("_AirCells", _cells[cells]);
            NativeRays.Time(c, NativeRays.Part.Air, true); UnityEngine.Graphics.ExecuteCommandBuffer(c);
            _known = true; _lastEye = eye; _lastX = x; _lastY = y; _lastZ = z;
        }
        /// Up to here land at the islands is shown (least x and z, greatest x and z). Ground comes and goes in whole blocks of 128 m, 350 to 600 m away; this end follows slowly, so that land comes out of the haze and goes back into it.
        public static Vector4 Land { get; private set; } private static Vector4 _landTo; private static bool _shore; private static float _landNext; private static Vector3 _landEye;
        private static void Shore(Vector3 eye, float sea)
        {
            if (!_shore || (eye - _landEye).sqrMagnitude > 60 * 60) { Land = new Vector4(eye.x, eye.z, eye.x, eye.z); _landNext = 0; } _shore = true; _landEye = eye;
            if (Time.unscaledTime > _landNext) { _landNext = Time.unscaledTime + 0.25f; _landTo = ViewDistance.GroundEnds(new Vector3(eye.x, sea, eye.z), Land); }
            float dt = Time.unscaledDeltaTime; float To(float at, float to, float sign) { float more = (to - at) * sign; return Mathf.MoveTowards(at, to, dt * (more < 0 ? 45 : more > 140 ? 300 : 12)); } // much at once: just arrived
            Land = new Vector4(To(Land.x, _landTo.x, -1), To(Land.y, _landTo.y, -1), To(Land.z, _landTo.z, 1), To(Land.w, _landTo.w, 1));
        }
        /// What the game's own see-through things fade by. They know one density for every height and one colour for every direction, so mist cannot be in it: the smoke high up on the Aurora turned into bright clouds.
        internal static void ForOthers()
        {
            if (!Working) return; float veil = _rain.x * 0.6f; Shader.SetGlobalFloat(ShaderPropertyID._SkyFogDensity, _haze.x + veil); if (veil <= 0) return; // 0.6: for things as high as the Aurora, as the veil gets thinner upwards
            // The only far ones are the Aurora's smoke and fires: they get the colour that the veil has there, or they stand before it as spots.
            var ship = CrashedShipExploder.main; Vector3 to = (ship != null ? ship.transform.position : new Vector3(1000, 0, 0)) - _lastEye; float far = to.magnitude, gone = Mathf.Exp(-veil * far), hazy = 1 - Mathf.Exp(-_haze.x * far); to.y += 60;
            Shader.SetGlobalColor(ShaderPropertyID._SkyFogColor, (Heavens.Horizon * (hazy * gone) + VeilLight(to) * (1 - gone)) / Mathf.Max(1 - (1 - hazy) * gone, 1e-4f));
        }

        private const float RainHigh = 120; private static Vector4 _rain, _veil, _flash; private static float _drift;
        // The many drops between here and the distance. They take the same share of everything behind them, sky and clouds too, and bring one grey for all, so sea, sky and ship melt into each other.
        private static void Rains(float rain, uSkyManager sky)
        {
            float full = rain / 0.75f; // a full storm: the Aurora a shadow, its fires a glimmer. Heavy rain: faint. Light rain: a soft horizon. Down at the water splashes and spray make it four times as thick, or the sea would stay clear up to a hard line
            _drift = (_drift + Time.deltaTime * 6) % 100000; // by real time: on the game's clock the curtains would race in a time lapse
            _rain = new Vector4((0.0005f * full + 0.0027f * full * full) * Settings.RainVeil, RainHigh, 0.25f * Smooth(0.2f, 0.6f, rain) * (1 - Heavens.Rush), _drift);
            Color all = Heavens.Average; float grey = all.r * 0.2126f + all.g * 0.7152f + all.b * 0.0722f; _veil = Color.Lerp(all, new Color(0.97f, 1, 1.04f) * grey, 0.7f) * VeilBright;
            var from = Lightning.From; bool bolt = Lightning.Bright > 0 && Shader.GetGlobalVector("_Bolt").w > 0; _flash = new Vector4(from.x, from.z, Lightning.Bright * Mathf.Clamp(3 / Lightning.Far, 0.5f, 1.6f), bolt ? Weather.CloudBase / (Lightning.Far * 1000) : 0);
        }
        /// Light of the veil in a direction, as RainLight in Air.hlsl has it.
        private static Color VeilLight(Vector3 d)
        {
            Color c = _veil; if (_flash.z <= 0) return c; d.Normalize(); float f = d.x * _flash.x + d.z * _flash.y, near = Mathf.Clamp01((f + 0.1f * d.y) / 1.005f), glow = 0.02f + 0.22f * Mathf.Pow(near, 6);
            if (_flash.w > 0 && f > 0.3f) { float x = (d.z * _flash.x - d.x * _flash.y) / f / 0.11f; glow += 0.3f * Mathf.Exp(-x * x) * (1 - Smooth(0.3f * _flash.w, 1.5f * _flash.w, d.y / f)) * Mathf.Exp(Mathf.Min(d.y / f, 0) * 12); }
            return c + new Color(0.62f, 0.72f, 1) * (glow * _flash.z);
        }
        private const float VeilBright = 0.5f; // a little brighter than the clouds; at twice that the streaks of rain were lost before it

        // Lamps in the open near the camera. Those in rooms are left out, because nothing here knows walls that close.
        private static void Lamps(Illumination gi, Vector3 eye, float sea)
        {
            _lampCount = 0; if (Settings.AirLamps <= 0) return;
            if (Time.unscaledTime > _lookAgain || Time.unscaledTime < _lookAgain - 1)
            {
                _lookAgain = Time.unscaledTime + 0.4f; _near.Clear();
                foreach (var l in gi.Lamps.Near)
                {
                    if (l == null || !l.isActiveAndEnabled || l.transform.position.y < sea + Mathf.Min(0, Sea.Here) - 0.3f || RayLamps.Fill(l)) continue; var v = gi.Lamps.VerdictOf(l); if (v != null && (v.Is == RayLamps.Role.Doubled || v.Is == RayLamps.Role.Fake)) continue;
                    float far = (l.transform.position - eye).magnitude; if (far > 150 + l.range) continue; var sub = l.GetComponentInParent<SubRoot>(); if (sub != null && l.type == LightType.Point) continue; _near.Add(new KeyValuePair<float, Light>(far - l.range, l));
                }
                _near.Sort((a, b) => a.Key.CompareTo(b.Key));
            }
            float times = Settings.AirLamps * Settings.LampsAll * 2;
            foreach (var n in _near)
            {
                var l = n.Value; if (_lampCount == MostLamps) break; if (l == null || !l.isActiveAndEnabled || l.intensity <= 0) continue; var c = l.color.linear * (Mathf.GammaToLinearSpace(l.intensity) * times); bool spot = l.type == LightType.Spot;
                _lamps[_lampCount++] = new Shine { At = l.transform.position, Range = l.range, Color = new Vector3(c.r, c.g, c.b), Dir = l.transform.forward, Outer = spot ? Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad) : -2, Inner = spot ? Mathf.Cos(l.spotAngle * 0.35f * Mathf.Deg2Rad) : -2 };
            }
            if (_lampCount > 0) _lampList.SetData(_lamps, 0, 0, _lampCount);
        }
    }
}
