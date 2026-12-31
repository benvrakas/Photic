using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Draws the sky: air, sun, planet, moon, stars and clouds (Heavens.compute, Heavens.shader). Knows nothing about the game, so it can be tried in the Unity editor.
    public class SkyPainter
    {
        /// Everything that decides how the sky looks. Lengths in kilometres.
        public struct Look
        {
            public float Air, Haze, Ozone, Bright;                                      // amounts, 1 = as on Earth; Bright: light of the sun
            public Vector3 Sun; public float SunSize, SunFace, Eclipse;                 // towards the sun; radius in degrees; brightness of its face; 1 = all of it is hidden
            public Vector3 Night; public Color NightLight, Glow;                        // where the light of the night comes from, its strength, and that of the night sky itself
            public Vector3 Planet; public float PlanetSize, PlanetBright, PlanetAir; public Texture PlanetPicture;
            public Vector3 Moon; public float MoonSize;                                 // sizes: radius in degrees
            public float Stars, Galaxy, Twinkle, StarTurn;
            public float Vivid, Cover, Thick, Base, Height, Size, Thin, CloudBright, Ambient, Shade; public Vector2 Wind; public float Time;
            public Color Flash; public Vector3 FlashFrom; public float FlashPower, FlashFar; public bool Brief; public float Rush; // Rush: 0 at the usual pace, 1 when hours pass within seconds, as in a time lapse or while sleeping; Brief: too short for the round picture, which takes 16 frames
        }
        /// Where the camera is and how the picture lies in front of it; the same as in Illumination.
        public struct View { public Vector3 Eye; public Vector4 Corner, Right, Down, X, Y, Z; public int Width, Height; public bool Clouds; }

        private readonly ComputeShader _s; public readonly Material Material; private readonly CommandBuffer _c = new CommandBuffer { name = "Photic sky" };
        private readonly RenderTexture _through, _many, _view, _shape, _fine, _dome, _domeNew, _shadow; private RenderTexture _now, _far; private readonly RenderTexture[] _clouds = new RenderTexture[2]; private readonly ComputeBuffer _sums;
        private const int DomeSize = 512, Part = 128, ShadowSize = 256; private const float ShadowMetres = 16000;
        private Vector4 _madeFor; private bool _shaped; private int _frame, _domeAt, _domeRuns, _seen; private View _last; private Vector2 _lastWind; private Vector4 _shadowAt;
        public RenderTexture Dome => _dome; public RenderTexture Clouds => _clouds[_frame & 1]; public ComputeBuffer Sums => _sums;
        public bool DomeReady => _domeRuns > 0;
        public static bool RoundAsBefore; // TRIAL(T-134): the round picture with too little shade in its clouds, for sky:round

        public SkyPainter(ComputeShader shader, Shader sky)
        {
            _s = shader; Material = new Material(sky) { hideFlags = HideFlags.HideAndDontSave };
            _through = Flat("light left", 256, 64); _many = Flat("scattered light", 32, 32); _view = Flat("by direction", 256, 128); _domeNew = Flat("round, new", DomeSize, DomeSize);
            _shadow = Flat("shadows of the clouds", ShadowSize, ShadowSize, RenderTextureFormat.RHalf); _dome = new RenderTexture(DomeSize, DomeSize, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Photic sky, round", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp }; _dome.Create();
            _shape = Deep("shape of the clouds", 128); _fine = Deep("edges of the clouds", 64); _sums = new ComputeBuffer(4, 16);
        }
        private static RenderTexture Flat(string name, int w, int h, RenderTextureFormat format = RenderTextureFormat.ARGBHalf)
        { var t = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear) { name = "Photic sky, " + name, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; t.Create(); return t; }
        private static RenderTexture Deep(string name, int n)
        { var t = new RenderTexture(n, n, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "Photic sky, " + name, dimension = TextureDimension.Tex3D, volumeDepth = n, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat }; t.Create(); return t; }
        public void Release() { foreach (var t in new[] { _through, _many, _view, _shape, _fine, _dome, _domeNew, _shadow, _now, _far, _clouds[0], _clouds[1] }) if (t != null) { t.Release(); Object.DestroyImmediate(t); } _sums.Release(); _c.Release(); Object.DestroyImmediate(Material); }
        /// Something moved in a jump, such as the time of day: the old pictures are of no use.
        public void Restart() { _seen = 0; _domeRuns = 0; _domeAt = 0; }

        /// Works out the sky for this camera. Everything ends up in global shader values, so that the sea and the fog can use it as well.
        public void Paint(in Look l, in View v)
        {
            var c = _c; c.Clear(); NativeRays.Time(c, NativeRays.Part.Sky, false); _frame++; int now = _frame & 1;
            float high = Mathf.Clamp(v.Eye.y / 1000, 0.002f, 1); var eye = new Vector4(v.Eye.x / 1000, high, v.Eye.z / 1000, 0); Vector3 sun = l.Sun.normalized, night = l.Night.normalized; const float rad = Mathf.Deg2Rad;
            // Eyes get used to the dusk, and the game's picture does not. So the light after sunset is lifted, and only that.
            float low = -Mathf.Asin(Mathf.Clamp(sun.y, -1, 1)) * Mathf.Rad2Deg, dusk = Mathf.SmoothStep(0, 1, (low + 1) / 6) * (1 - Mathf.SmoothStep(0, 1, (low - 9) / 9)), left = l.Bright * (1 - 0.985f * l.Eclipse) * (1 + 9 * dusk); bool dark = sun.y < -0.12f;
            Set("_SkyAir", new Vector4(l.Air, l.Haze, l.Ozone, high)); Set("_SkySun", new Vector4(sun.x, sun.y, sun.z, Mathf.Cos(Mathf.Max(l.SunSize, 0.01f) * rad))); /* so that the noon sun is white on the ground */ Set("_SkySunPower", new Vector4(left, left * 1.05f, left * 1.17f, dark ? 0 : 1));
            Set("_SkyMoon", night); Set("_SkyMoonPower", (Vector4)l.NightLight); Set("_SkyGlow", new Vector4(l.Glow.r, l.Glow.g, l.Glow.b, 1));
            Set("_CloudLayer", new Vector4(l.Base, Mathf.Max(l.Height, 0.05f), l.Cover, l.Thick)); Set("_CloudWind", new Vector4(l.Wind.x, l.Wind.y, 1 / Mathf.Max(l.Size, 0.1f), l.Thin));
            Set("_CloudLook", new Vector4(l.CloudBright, l.Ambient, l.Vivid * Mathf.SmoothStep(0, 1, (low + 14) / 11) * (1 - Mathf.SmoothStep(0, 1, (low - 5) / 9)), 0)); Set("_FlashColor", new Vector4(l.Flash.r, l.Flash.g, l.Flash.b, l.Flash.maxColorComponent > 0 ? 1 : 0)); var f = l.FlashFrom.normalized; Set("_FlashAt", l.Brief ? new Vector4(eye.x + l.FlashFrom.x * l.FlashFar, l.Base + l.Height * 0.2f, eye.z + l.FlashFrom.z * l.FlashFar, 1) : Vector4.zero); Set("_FlashDir", new Vector4(f.x, f.y, f.z, Mathf.Max(l.FlashPower, 0.1f)));
            var planet = l.Planet.normalized; Set("_PlanetAt", new Vector4(planet.x, planet.y, planet.z, Mathf.Sin(Mathf.Max(l.PlanetSize, 0.05f) * rad))); Set("_PlanetLook", new Vector4(l.PlanetBright, l.PlanetAir, 1, l.Bright / Mathf.Max(left, 1e-4f))); var moon = l.Moon.normalized; Set("_MoonLook", new Vector4(moon.x, moon.y, moon.z, l.MoonSize > 0 ? Mathf.Sin(l.MoonSize * rad) : 0));
            c.SetGlobalTexture("_PlanetPicture", l.PlanetPicture != null ? l.PlanetPicture : Texture2D.grayTexture);
            Set("_StarLook", new Vector4(l.Stars, l.Galaxy, l.Twinkle, l.Time % 1000)); var pole = new Vector3(0.25f, 0.75f, 0.6f).normalized; Set("_StarPole", new Vector4(pole.x, pole.y, pole.z, l.StarTurn)); Set("_SunLook", new Vector4(l.SunFace, l.SunFace * 0.96f, l.SunFace * 0.9f, 0));
            c.SetGlobalTexture("_CloudShape", _shape); c.SetGlobalTexture("_CloudFine", _fine); c.SetGlobalTexture("_SkyThrough", _through); c.SetGlobalTexture("_SkyMany", _many); c.SetGlobalTexture("_SkyView", _view); c.SetGlobalTexture("_CloudShadow", _shadow);

            if (!_shaped) { _shaped = true; c.SetComputeTextureParam(_s, 3, "_OutDeep", _shape); c.DispatchCompute(_s, 3, 16, 16, 16); c.SetComputeTextureParam(_s, 4, "_OutDeep", _fine); c.DispatchCompute(_s, 4, 16, 16, 16); }
            var air = new Vector4(l.Air, l.Haze, l.Ozone, 1);
            if (air != _madeFor) { _madeFor = air; c.SetComputeTextureParam(_s, 0, "_Out", _through); c.DispatchCompute(_s, 0, 32, 8, 1); c.SetComputeTextureParam(_s, 1, "_Out", _many); c.DispatchCompute(_s, 1, 4, 4, 1); }
            // Under water the sky is seen only through the waves: its parts take turns there, one half in each frame. Not while it changes fast.
            bool turns = !v.Clouds && _domeRuns > 0 && l.Rush <= 0 && l.Flash.maxColorComponent <= 0, first = !turns || now == 0, second = !turns || now == 1;
            if (first) { c.SetComputeTextureParam(_s, 2, "_Out", _view); c.DispatchCompute(_s, 2, 32, 16, 1); }

            // Shadows: around the camera, where the sea is, moved in whole points so that they don't swim.
            float metre = ShadowMetres / ShadowSize; _shadowAt = new Vector4(Mathf.Round(v.Eye.x / metre) * metre, Mathf.Round(v.Eye.z / metre) * metre, 1 / ShadowMetres, l.Cover > 0 && l.Thick > 0 ? l.Shade : 0);
            if (first) Set("_CloudShadowAt", _shadowAt); Set("_ShadeWay", dark ? night : sun); if (first) { c.SetComputeVectorParam(_s, "_OutSize", new Vector4(ShadowSize, ShadowSize)); c.SetComputeTextureParam(_s, 8, "_OutOne", _shadow); c.DispatchCompute(_s, 8, ShadowSize / 8, ShadowSize / 8, 1); }

            // The round picture: a sixteenth of it each frame, all of it at the start.
            Set("_Eye", eye); const int n = DomeSize / Part; int parts = _domeRuns == 0 ? n * n : Mathf.RoundToInt(Mathf.Lerp(1, 8, l.Rush)); float share = Mathf.Lerp(0.35f, 0.9f, l.Rush); c.SetComputeVectorParam(_s, "_OutSize", new Vector4(DomeSize, DomeSize)); c.SetComputeTextureParam(_s, 7, "_Out", _domeNew); c.SetComputeTextureParam(_s, 7, "_DomeOld", _dome);
            if (l.Brief) Set("_FlashColor", Vector4.zero);
            for (int i = 0; i < parts && second; i++)
            {
                int k = _domeAt * 7 % (n * n), x = k % n * Part, y = k / n * Part; c.SetComputeVectorParam(_s, "_Turn", new Vector4(0, 0, _domeRuns * 3 % 64, 0)); c.SetComputeVectorParam(_s, "_DomePart", new Vector4(x, y, _domeRuns == 0 ? 1 : share, RoundAsBefore ? 1 : 0));
                c.DispatchCompute(_s, 7, Part / 8, Part / 8, 1); c.CopyTexture(_domeNew, 0, 0, x, y, Part, Part, _dome, 0, 0, x, y); if (++_domeAt == n * n) { _domeAt = 0; _domeRuns++; }
            }
            if (l.Brief) Set("_FlashColor", new Vector4(l.Flash.r, l.Flash.g, l.Flash.b, 1));
            if (second) c.GenerateMips(_dome); c.SetGlobalTexture("_SkyMap", _dome);
            c.SetComputeTextureParam(_s, 9, "_DomeOld", _dome); c.SetComputeBufferParam(_s, 9, "_OutSums", _sums); if (second) c.DispatchCompute(_s, 9, 1, 1, 1);

            // The clouds as the camera sees them, at half size, a quarter of the pixels each frame.
            bool show = v.Clouds && (l.Cover > 0 || l.Thin > 0); int w = Mathf.Max(8, v.Width / 4) * 2, h = Mathf.Max(8, v.Height / 4) * 2;
            if (show)
            {
                if (_clouds[0] == null || _clouds[0].width != w || _clouds[0].height != h)
                {
                    foreach (var t in new[] { _now, _far, _clouds[0], _clouds[1] }) if (t != null) { t.Release(); Object.DestroyImmediate(t); }
                    _now = Flat("clouds, new", w / 2, h / 2); _far = Flat("clouds, how far", w / 2, h / 2, RenderTextureFormat.RFloat); _far.filterMode = FilterMode.Point; for (int i = 0; i < 2; i++) _clouds[i] = Flat("clouds", w, h); _seen = 0;
                }
                int q = _frame & 3; var turn = new Vector4(q == 0 || q == 3 ? 0 : 1, q == 0 || q == 2 ? 0 : 1, _frame % 64, _seen > 0 ? 1 : 0); Vector2 blown = (l.Wind - _lastWind) * 1000; if (blown.sqrMagnitude > 1e6f) turn.w = 0;
                c.SetComputeVectorParam(_s, "_Turn", turn); c.SetComputeVectorParam(_s, "_Corner", v.Corner); c.SetComputeVectorParam(_s, "_Right", v.Right); c.SetComputeVectorParam(_s, "_Down", v.Down);
                c.SetComputeVectorParam(_s, "_OldX", _last.X); c.SetComputeVectorParam(_s, "_OldY", _last.Y); c.SetComputeVectorParam(_s, "_OldZ", _last.Z); c.SetComputeVectorParam(_s, "_OldEye", v.Eye - _last.Eye + new Vector3(blown.x, 0, blown.y));
                c.SetComputeVectorParam(_s, "_OutSize", new Vector4(w / 2, h / 2)); c.SetComputeTextureParam(_s, 5, "_Out", _now); c.SetComputeTextureParam(_s, 5, "_OutFar", _far); c.DispatchCompute(_s, 5, (w / 2 + 7) / 8, (h / 2 + 7) / 8, 1);
                c.SetComputeVectorParam(_s, "_OutSize", new Vector4(w, h)); c.SetComputeTextureParam(_s, 6, "_Now", _now); c.SetComputeTextureParam(_s, 6, "_Far", _far); c.SetComputeTextureParam(_s, 6, "_Old", _clouds[1 - now]); c.SetComputeTextureParam(_s, 6, "_Out", _clouds[now]); c.DispatchCompute(_s, 6, (w + 7) / 8, (h + 7) / 8, 1);
                c.SetGlobalTexture("_CloudPicture", _clouds[now]); _seen++;
            }
            else { _seen = 0; c.SetGlobalTexture("_CloudPicture", Texture2D.blackTexture); }
            // x.w: without a picture of the clouds, the round one stands in; that is enough behind water.
            Set("_CloudX", v.X); Set("_CloudY", v.Y); Set("_CloudZ", new Vector4(v.Z.x, v.Z.y, v.Z.z, show ? 1 : 0)); if (!show) Set("_CloudX", new Vector4(0, 0, 0, l.Cover > 0 || l.Thin > 0 ? 1 : 0));
            _last = v; _lastWind = l.Wind; NativeRays.Time(c, NativeRays.Part.Sky, true); UnityEngine.Graphics.ExecuteCommandBuffer(c);
        }
        private void Set(string name, Vector4 v) { _c.SetGlobalVector(name, v); }
    }
}
