using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Puts our own sky (SkyPainter) in place of the game's: its skybox, its stars, its flat clouds and the round picture that the sea mirrors.
    /// The game still decides where the sun and the planet stand. For the rocket's flight into space its own sky comes back, because that scene is built on it.
    public static class Heavens
    {
        /// For tests: null follows the settings.
        public static bool? Force;
        public static bool Working { get; private set; }
        public static SkyPainter Painter { get; private set; }
        internal static IntPtr DomeAt { get; private set; }
        /// Light of the sun above the air at a setting of 1.
        public const float NormalSun = 9;
        /// Share of the sun's light that the clouds let through at the camera, and the light near the horizon.
        public static float SunShare { get; private set; } = 1; public static Color Horizon { get; private set; }
        public static Color Average { get; private set; }
        private static SkyPainter.Look _last; public static string State { get { var l = _last; return !Working ? "the game's own sky" : $"own sky, storm {Weather.Now:0.00}, clouds {Cover:0.00}, sun through them {SunShare:0.00}, daylight {LampShare:0.00}, sun {l.Sun}, planet {l.PlanetSize:0.0} degrees at {l.Planet.normalized}, eclipse {l.Eclipse:0.00}, average {Average}, horizon {Horizon}"; } }
        /// How much of the sky the clouds cover now, with the weather.
        public static float Cover { get; private set; }

        private static Material _theirs; private static uSkyManager.NightModes _night; private static VFXClouds[] _far = new VFXClouds[0]; private static float _look; private static int _looks; private static double _lastTime = -1; private static bool _reading; private static int _read;
        private static readonly AccessTools.FieldRef<uSky.uSkyLight, Light> SunLamp = AccessTools.FieldRefAccess<uSky.uSkyLight, Light>("_sun_Light");

        internal static void Install(Harmony h)
        {
            // An empty slot crashes the driver on DirectX 12, and the sea and the fog ask for the sky whether it is ours or not.
            foreach (var t in new[] { "_SkyThrough", "_SkyMany", "_SkyView", "_CloudPicture", "_PlanetPicture" }) Shader.SetGlobalTexture(t, Texture2D.blackTexture);
            Shader.SetGlobalTexture("_CloudShadow", Texture2D.whiteTexture); foreach (var t in new[] { "_CloudShape", "_CloudFine" }) Shader.SetGlobalTexture(t, Sea.Nothing); Off();
            HarmonyMethod Mine(string name) => new HarmonyMethod(typeof(Heavens), name);
            h.Patch(AccessTools.Method(typeof(uSky.uSkymapRenderer), "GetSkyTexture"), postfix: Mine(nameof(Round)));
            h.Patch(AccessTools.Method(typeof(uSky.uSkymapRenderer), "Update"), prefix: Mine(nameof(NotNeeded)));
            h.Patch(AccessTools.Method(typeof(uSky.uSkyLight), "SunAndMoonLightUpdate"), postfix: Mine(nameof(Shade)));
            h.Patch(AccessTools.Method(typeof(DayNightCycle), nameof(DayNightCycle.GetLocalLightScalar)), postfix: Mine(nameof(DayBehindClouds)));
            h.Patch(AccessTools.Method(typeof(uSkyManager), "PlanetPos"), postfix: Mine(nameof(Path)));
            h.Patch(AccessTools.Method(typeof(uSkyManager), "Eclipse"), postfix: Mine(nameof(Covered)));
            h.Patch(AccessTools.Method(typeof(uSkyManager), "InitSunAndMoon"), postfix: Mine(nameof(AimMoon)));
            h.Patch(AccessTools.Method(typeof(WaterscapeVolume), "PreRender"), postfix: Mine(nameof(MoonOnSea)));
            h.Patch(AccessTools.Method(typeof(uSkyManager), "UpdateGlobalShaderProperties"), postfix: Mine(nameof(Haze)));
        }
        // What a cloud takes from the sun is not lost: about half of it still comes down, from the whole sky. The game has only the one lamp for daylight, so the lamp keeps that part. Storm clouds are too thick for it.
        public static float LampShare => Working ? Mathf.Lerp(SunShare, 1, 0.45f) * (1 - 0.35f * Mathf.Min(1, Weather.Now)) : 1;
        private static void Off() { Shader.SetGlobalVector("_SkyGlow", Vector4.zero); Shader.SetGlobalVector("_CloudShadowAt", Vector4.zero); Shader.SetGlobalFloat("_SkyShare", 1); Lightning.Off(); }
        private static bool NotNeeded() => !Working;
        private static void Round(ref RenderTexture __result) { if (Working && Painter.DomeReady) __result = Painter.Dome; }
        // Clouds in front of the sun dim it for everything the game lights with it, and for us, who take the light from the game.
        // The game's lamp is both sun and moon. It turns orange and brightens long before sunrise, still shining steeply from above; ours gives the sun's light only while the sun is up, and the moon's only once the dusk is over.
        private static void Shade(uSky.uSkyLight __instance)
        {
            if (!Working) return; var lamp = SunLamp(__instance); var sky = uSkyManager.main; if (lamp == null || sky == null) return; _bare = lamp.intensity; _bareColor = lamp.color; float light = _bare, up = sky.SunDir.y;
            if (up > 0) light *= Mathf.SmoothStep(0, 1, up / 0.08f);
            else { MoonNow(sky, out _, out float shine, out _); light = sky.Exposure * __instance.MoonIntensity * Mathf.Max(sky.GetDirectLightFraction(), 0.01f) * Mathf.SmoothStep(0, 1, (-up - 0.04f) / 0.1f) * shine; lamp.color = __instance.LightColor.Evaluate(0); }
            _shaded = lamp.intensity = light * LampShare;
        }
        // The moon that stands in the sky lights the night, as much as its phase and its height allow. A little light is always there, from the whole sky, so nights without a moon stay playable: it comes from above and throws no beams.
        private const float LeastNight = 0.18f;
        private static void MoonNow(uSkyManager sky, out Vector3 to, out float shine, out float crisp)
        {
            Vector3 moon = MoonAt(sky, Watch.Clock); float lit = 0.5f - 0.5f * Vector3.Dot(moon, sky.SunDir), own = Mathf.Pow(Mathf.Clamp01(lit), 1.3f) * Mathf.SmoothStep(0, 1, moon.y / 0.25f) * Mathf.Clamp01(Settings.MoonSize * 4);
            shine = LeastNight + (1 - LeastNight) * own; crisp = (1 - LeastNight) * own / shine; to = (moon * own + Vector3.up * (LeastNight * (1 - own) * (1 - own))).normalized;
        }
        /// Share of the light that comes from the sun's or the moon's disc, and not from the whole sky: only that makes beams and a net of light.
        public static float Crisp { get { var sky = uSkyManager.main; if (!Working || sky == null || sky.SunDir.y > 0) return 1; MoonNow(sky, out _, out _, out float crisp); return crisp; } }
        private static void AimMoon(uSkyManager __instance)
        {
            if (!Working || __instance.SunLight == null || __instance.endSequenceSunHelper != null || __instance.SunDir.y > 0) return; MoonNow(__instance, out var to, out _, out _); __instance.SunLight.transform.rotation = Quaternion.LookRotation(-to, SunAxis(__instance));
        }
        // The game lets the light on the sea come from where its sun is, also when that is below the horizon.
        private static void MoonOnSea(Camera camera)
        {
            var sky = uSkyManager.main; if (!Working || sky == null || sky.SunDir.y > 0) return; var way = sky.GetRealLightDirection(); Shader.SetGlobalVector(ShaderPropertyID._UweFogWsLightDirection, way); Shader.SetGlobalVector(ShaderPropertyID._UweFogVsLightDirection, -camera.worldToCameraMatrix.MultiplyVector(way));
        }
        // But the game tells day from night by this lamp, for solar panels and for everything that glows brighter in the dark. A cloud is no night.
        private static float _bare, _shaded; private static Color _bareColor;
        private static void DayBehindClouds(Light ___sunAndCausticsLight, ref float __result)
        {
            if (!Working || ___sunAndCausticsLight == null || Mathf.Abs(___sunAndCausticsLight.intensity - _shaded) > 1e-3f * _bare) return; var c = _bareColor; __result = Mathf.Clamp01(_bare * (c.r + c.g + c.b) / 3 * 1.2f - 0.15f); // the game's own sum
        }
        private static void Haze() { if (Working && _read > 0) Shader.SetGlobalColor(ShaderPropertyID._SkyFogColor, Horizon); AirFog.ForOthers(); }

        private static bool Wanted(uSkyManager sky) => (Force ?? Settings.SkyOn.On) && Illumination.Main != null && Illumination.Main.Show != Illumination.View.Off && sky != null && sky.SkyboxMaterial != null
            && sky.rocketTrajectoryHelper == null && sky.spaceTransition <= 0 && Watch.HasClock;

        /// Called just before the player's camera draws.
        internal static void Paint(Camera cam, Vector3 eye, Vector4 corner, Vector4 right, Vector4 down, Vector4 x, Vector4 y, Vector4 z)
        {
            var sky = uSkyManager.main; bool want = Wanted(sky);
            if (want != Working)
            {
                if (want)
                {
                    if (Painter == null) { Painter = new SkyPainter(Plugin.Shader<ComputeShader>("Heavens.compute"), Plugin.Shader<Shader>("Heavens.shader")); DomeAt = Painter.Dome.GetNativeTexturePtr(); }
                    Painter.Restart(); _theirs = sky.SkyboxMaterial; _night = sky.NightSky; _look = 0; _lastTime = -1; _read = 0;
                }
                else
                {
                    if (RenderSettings.skybox == Painter.Material) RenderSettings.skybox = _theirs; if (sky != null) sky.NightSky = _night; Show(true); Mist(1); Off(); SunShare = 1; if (_menuSky != null && _menuSky == sky) { sky.Timeline = _menuHour; _menuSky = null; Watch.Again(); }
                }
                Working = want;
            }
            if (!Working) return;
            // A room without a sky has none at all; that stays so.
            if (RenderSettings.skybox != null && RenderSettings.skybox != Painter.Material) RenderSettings.skybox = Painter.Material;
            sky.NightSky = uSkyManager.NightModes.Off; // its stars
            if (Time.unscaledTime > _look) { bool known = _far.Length > 0 && _mist.Length > 0 && Array.TrueForAll(_far, f => f != null) && Array.TrueForAll(_mist, r => r != null); _look = Time.unscaledTime + (known ? 60 : ++_looks < 4 ? 5 : 90); if (!known) { _far = UnityEngine.Object.FindObjectsOfType<VFXClouds>(); Show(false); var mist = GameObject.Find("x_Clouds(Clone)"); _mist = mist != null ? Array.FindAll(mist.GetComponentsInChildren<Renderer>(true), r => r.name.StartsWith("x_IslandClouds", StringComparison.Ordinal)) : new Renderer[0]; } }
            Mist(Mathf.Clamp01(LampShare / 0.85f));

            double time = Watch.Clock; if (_lastTime < 0 || Math.Abs(time - _lastTime) > 20) { Painter.Restart(); _read = 0; } _lastTime = time;
            Weather.Tick(); var l = LookNow(sky, time); Cover = l.Cover; l.Rush = Hurry(l);
            Lightning.Tick(l.Cover, l.Base); if (Lightning.Bright > 0 && l.Flash.maxColorComponent <= 0) { l.Flash = Lightning.Glow; l.FlashFrom = Lightning.From; l.FlashFar = Lightning.Far; l.Brief = true; }
            var p = Player.main; bool rooms = p != null && (p.IsInsideWalkable() || !p.displaySurfaceWater); // TRIAL(T-116): out of a room below the sea a glass roof or a hole in a wreck can still show the open sky
            bool under = Sea.Above(eye) > (rooms ? 12 : 1.5f); // from below the round picture is enough, because the waves blur the sky anyway. By the wave at the eye: in the trough of a storm it is metres below the still sea and yet in the air, and the sky was black (KI-100)
            Painter.Paint(l, new SkyPainter.View { Eye = eye, Corner = corner, Right = right, Down = down, X = x, Y = y, Z = z, Width = cam.pixelWidth, Height = cam.pixelHeight, Clouds = !under });
            Shader.SetGlobalFloat("_SkyShare", LampShare);
            if (!_reading && SystemInfo.supportsAsyncGPUReadback) { _reading = true; AsyncGPUReadback.Request(Painter.Sums, Read); }
            _last = l;
        }
        /// How much faster than usual the sky changes: 0 for the game's day and its storms, 1 when an hour passes within a second or a storm closes in within a few. Dies away over most of a second, so that the round picture comes to rest.
        internal static float Rush => _last.Rush; internal static Vector3 SunAxis(uSkyManager sky) => Quaternion.Euler(0, sky.SunDirection, sky.NorthPoleOffset) * Vector3.right; // what the sun turns around
        private static float _rush; private static float Hurry(in SkyPainter.Look l)
        {
            float dt = Mathf.Max(Time.unscaledDeltaTime, 0.001f), turned = Vector3.Angle(l.Sun, _last.Sun) / dt, grown = (Mathf.Abs(l.Cover - _last.Cover) + Mathf.Abs(l.Thick - _last.Thick) * 0.5f + Mathf.Abs(l.Haze - _last.Haze) * 0.3f) / dt;
            _rush = _last.Sun == Vector3.zero ? 0 : Mathf.Max(Mathf.Clamp01(Mathf.Max((turned - 1.5f) / 4, (grown - 0.06f) / 0.15f)), _rush - dt / 0.7f); return Mathf.Clamp01(_rush);
        }
        private static void Read(AsyncGPUReadbackRequest r)
        {
            _reading = false; if (r.hasError || !Working) return; var s = r.GetData<Vector4>(); Vector4 all = s[0], low = s[1]; float share = s[2].x; if (float.IsNaN(all.x + low.x + share)) return;
            float step = _read++ < 3 ? 1 : 1 - Mathf.Exp(-Time.unscaledDeltaTime / Mathf.Lerp(0.6f, 0.05f, _last.Rush)); Average = Color.Lerp(Average, new Color(all.x, all.y, all.z), step); Horizon = Color.Lerp(Horizon, new Color(low.x, low.y, low.z), step); SunShare = Mathf.Lerp(SunShare, Mathf.Clamp(share, 0.05f, 1), step);
        }
        // The game's mist around the islands always shines as on a fair day.
        private static Renderer[] _mist = new Renderer[0]; private static MaterialPropertyBlock _dim; private static float _dimmed = 1;
        private static bool _hidden; private static void Mist(float light)
        {
            bool hide = Working && AirFog.Banks; if (hide || _hidden) foreach (var r in _mist) if (r != null) r.enabled = !hide; _hidden = hide; if (hide) return; // our own haze hides the islands
            if (Mathf.Abs(light - _dimmed) < 0.01f && Time.unscaledTime < _look - 0.2f) return; _dimmed = light; _dim = _dim ?? new MaterialPropertyBlock();
            foreach (var r in _mist) if (r != null) { if (light >= 0.995f) { r.SetPropertyBlock(null); continue; } float c = light * light; _dim.SetColor(ShaderPropertyID._Color, new Color(c, c, c * 1.04f, light)); r.SetPropertyBlock(_dim); }
        }
        private static void Show(bool on) { foreach (var f in _far) if (f != null) foreach (var r in f.GetComponentsInChildren<Renderer>(true)) r.enabled = on; }

        // The game keeps its planet at one height and sends it around the horizon almost three times a day, which no orbit can do. Ours turns with the sky like everything else, so it rises and sets,
        // and falls behind the sun as it is orbited. From that alone follow its phases and, when it passes right in front of the sun, eclipses. The orbit is tilted a little, so it often passes above or below.
        // The game asks for the place here too, so its own darkness during an eclipse comes at the right moment.
        private static void Path(uSkyManager __instance, ref Vector3 __result)
        {
            if (Working && Settings.PlanetPath.On && __instance.endSequencePlanetHelper == null) __result = PlanetAt(__instance, Watch.PlanetClock) * __instance.planetDistance;
        }
        // The game's own darkness begins and ends at no edge, and is half over while our wide planet still hides all of the sun. This is the share of the sun's disc behind the planet as they are drawn; the lamp, the sky, the water and the game all ask for it here. At night it doesn't matter where the planet is.
        private static void Covered(uSkyManager __instance, ref float __result)
        {
            if (!Working || !Settings.PlanetPath.On || __instance.endSequencePlanetHelper != null) return; Vector3 sun = __instance.SunDir;
            __result = Hidden(Vector3.Angle(PlanetAt(__instance, Watch.PlanetClock), sun), SunWide, PlanetWide(__instance)) * Mathf.SmoothStep(0, 1, (sun.y + 0.2f) / 0.15f);
        }
        // Radius in the sky, in degrees.
        private static float SunWide => 0.8f * Settings.SunSize; private static float PlanetWide(uSkyManager sky) => Mathf.Asin(Mathf.Clamp(sky.planetRadius / Mathf.Max(sky.planetDistance, 1), 0.001f, 0.9f)) * Mathf.Rad2Deg * Settings.PlanetSize;
        /// Share of a disc of radius r that another of radius over hides, their middles being apart.
        internal static float Hidden(float apart, float r, float over)
        {
            r = Mathf.Max(r, 0.01f); if (apart >= r + over) return 0; if (apart <= Mathf.Abs(over - r)) return over >= r ? 1 : over * over / (r * r);
            float a = (apart * apart + r * r - over * over) / (2 * apart), b = apart - a, half = Mathf.Sqrt(Mathf.Max(r * r - a * a, 0)); return Mathf.Clamp01((r * r * Mathf.Acos(Mathf.Clamp(a / r, -1, 1)) - a * half + over * over * Mathf.Acos(Mathf.Clamp(b / over, -1, 1)) - b * half) / (Mathf.PI * r * r));
        }
        /// For the main menu: an hour and a day, others with every start, on which this camera shows the planet with the sun on it. The menu always looks at a low sun otherwise, and next to that the planet only turns its dark side to us.
        internal static void ShowPlanet(uSkyManager sky, Camera cam, ref double day)
        {
            var good = new List<KeyValuePair<float, double>>(); float up = Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2), side = up * cam.aspect;
            for (float hour = 6.5f; hour <= 17.5f; hour += 0.25f)
            {
                Vector3 sun = SunAt(sky, hour); if (sun.y < 0.12f || sun.y > 0.5f) continue; // around noon the bright air hides the planet
                for (int n = 10; n < 200; n++)
                {
                    Vector3 to = PlanetAt(sky, n * 1200.0, hour), v = cam.transform.InverseTransformDirection(to); if (v.z <= 0 || Vector3.Dot(to, sun) > -0.2f) continue;
                    float x = v.x / v.z / side, y = v.y / v.z / up; if (Mathf.Abs(x) < 0.75f && y > 0.55f && y < 0.95f) good.Add(new KeyValuePair<float, double>(hour, n * 1200.0)); // above the game's name
                }
            }
            Plugin.Log.LogInfo($"menu: the planet shows well at {good.Count} times, view {cam.fieldOfView:0}, usual hour {sky.Timeline:0.0}"); if (good.Count == 0) return;
            var one = good[new System.Random().Next(good.Count)]; if (_menuSky != sky) { _menuSky = sky; _menuHour = sky.Timeline; } sky.Timeline = one.Key; day = one.Value;
        }
        private static uSkyManager _menuSky; private static float _menuHour;
        public static Vector3 PlanetAt(uSkyManager sky, double time) => PlanetAt(sky, time, sky.Timeline);
        private static Vector3 PlanetAt(uSkyManager sky, double time, float hour)
        {
            double turns = time / 1200 / Settings.PlanetDays; float behind = (float)(turns % 1) * 360 + 130, side = 18 * Mathf.Sin((float)(turns / 1.17 % 1) * 2 * Mathf.PI) * Mathf.Deg2Rad;
            return AlongSun(sky, behind, 0, hour) * new Vector3(Mathf.Sin(side), 0, -Mathf.Cos(side));
        }
        public static Vector3 SunAt(uSkyManager sky) => SunAt(sky, sky.Timeline);
        private static Vector3 SunAt(uSkyManager sky, float hour) => AlongSun(sky, 0, 0, hour) * Vector3.back;
        // Our moon runs along the sun's path and falls behind it a little every day, so it goes through all its phases in eight days.
        private static Vector3 MoonAt(uSkyManager sky, double time) => AlongSun(sky, (float)(time / 1200 / 8 % 1) * 360 + 40, 14, sky.Timeline) * Vector3.back;
        private static Quaternion AlongSun(uSkyManager sky, float behind, float tilt, float hour) => Quaternion.Euler(0, sky.SunDirection, sky.NorthPoleOffset + tilt) * Quaternion.Euler(hour * 15 - 90 - behind, 0, 0);

        private static SkyPainter.Look LookNow(uSkyManager sky, double time)
        {
            Vector3 sun = sky.SunDir, at = _theirs.GetVector(ShaderPropertyID._PlanetPos); float eclipse = sky.Eclipse(), late = Mathf.Clamp01(-sun.y * 6 - 0.3f), night = Settings.Night;
            float cover = Weather.Cover(Watch.WeatherClock);
            Vector3 moon = MoonAt(sky, time); MoonNow(sky, out _, out float shine, out _);
            float wind = (float)(time * 0.012 * Settings.CloudSpeed % 20000); Color flash = VFXSunbeam.main != null ? VFXSunbeam.main.GetCloudsColor() : Color.black;
            return new SkyPainter.Look
            {
                Air = Settings.SkyAir, Haze = Weather.Haze, Ozone = 1, Bright = NormalSun * Settings.SkyBright, Sun = sun, SunSize = SunWide, SunFace = 14, Eclipse = eclipse,
                Night = -sky.GetRealLightDirection(), NightLight = new Color(0.035f, 0.05f, 0.08f) * (late * night * shine), Glow = new Color(0.0009f, 0.0014f, 0.0026f) * night,
                Planet = at, PlanetSize = PlanetWide(sky), PlanetBright = Settings.PlanetBright, PlanetAir = 1, PlanetPicture = sky.planetTexture,
                Moon = moon, MoonSize = 4 * Settings.MoonSize, Stars = Settings.Stars, Galaxy = Settings.Galaxy, Twinkle = 1, StarTurn = sky.Timeline / 24 * 2 * Mathf.PI, Time = Time.time,
                Cover = cover, Thick = Weather.CloudDense, Base = Weather.CloudBase / 1000, Height = 2.4f * Weather.CloudHeight, Size = 5 * Settings.CloudSize, Thin = Settings.CloudThin, CloudBright = Settings.CloudBright, Ambient = 1, Shade = Settings.CloudShadows,
                Wind = new Vector2(wind, wind * 0.31f), Vivid = Settings.SunsetColor, Flash = flash == Color.black ? Color.clear : flash.linear * 2, FlashFrom = sky.secondaryLightDir, FlashPower = sky.secondaryLightPow
            };
        }
    }
}
