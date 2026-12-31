using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Splashes, spray, trails, foam, puffs of dust and smoke. The game draws many of them at one fixed brightness, whatever light there is, and the others with its own lamps, which know no shadows.
    /// Here their materials get our shader (Effects.shader): the game's own colours, but every pixel takes the light that is there, from the grid of our fog, and is fogged like the water around it.
    /// Things that shine by themselves (fire, sparks, beams, screens) are left alone.
    public static class EffectLight
    {
        private static readonly string[] Lit = { "smoke", "ink_", "splash", "water", "bubble", "dust", "sand", "silt", "mud", "debris", "foam", "drip", "blob", "spray", "steam", "seaglide_1st_tube", "ahes_01", "dots_cloud", "cloud_01", "vegetation_01_sheet_alpha", "glass_frags" };
        private static readonly string[] Own = { "elec", "fire", "flame", "spark", "glow", "beam", "scan", "laser", "holo", "flare", "lava", "energy", "nofog", "explo", "map", "screen", "ember", "light", "ghost", "forcefield" }; // "Lit" at the end of a name is cut off before
        private static readonly string[] Puffy = { "smoke", "ink_", "dust", "sand", "ahes", "cloud" }; // every picture is a round puff, with a bright and a dark side
        private static readonly string[] Loose = { "dots_cloud", "sand_" }; // TRIAL(T-127): not these: loose grains all over the card. As a ball each card had a bright top and a dark bottom (KI-103). flat-effects:sand-fall decides
        private const string Thin = "waterBlob_01_sheet_premul_underwaterClipClose"; // the Seaglide's trail lets nearly all of the picture through, so in weak light nothing was left of it. It gets five times as much of it as other wisps
        private const string Theirs = "UWE/Particles/UBER", BigSmoke = "FX/WBOIT-fireball-Triplanar-VertexLit"; private static Shader _plain, _flat, _theirs, _smoke, _theirSmoke; // particles, those that Flat.cs draws anew; the smoke of big fires, on meshes
        private static Shader Ours => Flat.On ? _flat : _plain; private static bool IsOurs(Shader s) => s != null && (s == _plain || s == _flat);
        private class Skin { public Material On; public Shader Was; public bool Puffy, Known, Smoke; }
        private static readonly Dictionary<int, Skin> _skins = new Dictionary<int, Skin>(); private static readonly HashSet<int> _others = new HashSet<int>(), _met = new HashSet<int>(); private static readonly HashSet<string> _seen = new HashSet<string>();
        private static bool _on, _lent, _loaded; private static float _next, _nextAll, _nextFire;
        private static readonly int A = Shader.PropertyToID("_FxA"), B = Shader.PropertyToID("_FxB"), C = Shader.PropertyToID("_FxC"), Tiles = Shader.PropertyToID("_FxTiles");
        private static readonly Vector4[] _fires = new Vector4[16], _fireColors = new Vector4[16]; private static readonly List<Bounds> _burning = new List<Bounds>(); private static readonly HashSet<Renderer> _fireMeshes = new HashSet<Renderer>();
        public static string State => $"{_skins.Count} materials lit, {(_on ? "on" : "off")}, {_burning.Count} fires above the water";
        /// What has been given our light so far, for logs.
        public static IEnumerable<string> Seen => _seen;
        /// For tests: whether an effect gets our light.
        public static bool Has(ParticleSystemRenderer r) => _on && Find(r.sharedMaterial) != null; public static string Kind(Material m) => Find(m) != null ? "lit" : "";
        /// The game's shader for particles, also where ours stands in for it.
        internal static bool Uber(Material m) => m != null && m.shader != null && (IsOurs(m.shader) || m.shader.name == Theirs);
        /// The fog's grid must hold light in units of surfaces too (volume.hlsl, AddUp).
        internal static bool Wanted => _on;

        private static Skin Find(Material m)
        {
            if (m == null) return null; int id = m.GetInstanceID(); if (_skins.TryGetValue(id, out var s)) return s; if (_others.Contains(id)) return null;
            // The shader first: asking all materials of the game for their names held it up for 20 ms.
            var shader = m.shader; bool smoke = shader != null && shader == _smoke; if (!smoke && shader != null && (shader == _theirSmoke || shader.name == BigSmoke)) { _theirSmoke = shader; smoke = true; }
            if (smoke) { var c = m.GetColor("_Color"); if (c.maxColorComponent - Mathf.Min(c.r, Mathf.Min(c.g, c.b)) > 0.1f) { _others.Add(id); return null; } return _skins[id] = new Skin { On = m, Was = _theirSmoke, Smoke = true, Known = true }; } // coloured: lit by its fire, stays as it is
            bool copy = IsOurs(shader); // made by the game from a material that had our shader already
            if (!copy && (shader == null || shader != _theirs && shader.name != Theirs)) { _others.Add(id); return null; } if (!copy) _theirs = shader;
            bool Key(string k) => m.IsKeywordEnabled(k); string name = m.name.Replace(" (Instance)", ""), plain = name.EndsWith("Lit", StringComparison.Ordinal) ? name.Substring(0, name.Length - 3) : name; bool In(string[] all) => all.Any(n => plain.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
            if (!copy && (!Key("WBOIT") || Key("FX_TRIPLANAR") || Key("FX_NOFOG") || !In(Lit) || In(Own))) { _others.Add(id); return null; }
            return _skins[id] = new Skin { On = m, Was = copy ? _theirs : shader, Puffy = In(Puffy) && !In(Loose) };
        }
        private static void Dress(Skin s)
        {
            var m = s.On; var ours = s.Smoke ? _smoke : Ours; if (m == null || m.shader == ours) return; Dress(m, ours);
        }
        private static void Dress(Material m, Shader ours)
        {
            int queue = m.renderQueue; m.shader = ours; if (m.renderQueue != queue) m.renderQueue = queue; float K(string k) => m.IsKeywordEnabled(k) ? 1 : 0;
            m.SetVector(A, new Vector4(K("FX_SOFTEDGES"), K("FX_NEARCLIP"), K("FX_UNDERWATER"), K("FX_UNDERFLOOD"))); m.SetVector(B, new Vector4(K("FX_ADDFOG"), K("FX_DEFORM"), K("FX_SCROLL"), K("FX_MULMAP"))); m.SetVector(C, new Vector4(K("FX_ALPHAPOW"), K("FX_REFRACTMAP"), K("FX_FRESNELCLIP"), K("FX_TRAILNOISE")));
        }
        /// For Flat.cs: gives the material of a system our shader at once. False when it is none of those that get our light.
        internal static bool Accept(ParticleSystemRenderer r) { var s = Find(r.sharedMaterial); if (s == null || s.Smoke) return false; if (_on && !_lent) Dress(s); return true; }
        /// For Flat.cs: a material that is none of ours, such as fire, as a copy with its shader; the game's own stays untouched.
        internal static Material Copy(Material m) { if (_copies.TryGetValue(m.GetInstanceID(), out var c) && c != null) return c; c = new Material(m) { name = m.name, hideFlags = HideFlags.HideAndDontSave }; Dress(c, _flat); return _copies[m.GetInstanceID()] = c; }
        private static readonly Dictionary<int, Material> _copies = new Dictionary<int, Material>();
        private static void Undress() { foreach (var s in _skins.Values) if (s.On != null && (s.Smoke ? s.On.shader == _smoke : IsOurs(s.On.shader))) { int queue = s.On.renderQueue; s.On.shader = s.Was; if (s.On.renderQueue != queue) s.On.renderQueue = queue; } }
        internal static void PutBack() { if (!_on) return; _on = false; SmokeShade.PutBack(); Flat.PutBack(); foreach (var r in Particles.All) if (r != null) Find(r.sharedMaterial); if (!_lent) Undress(); _lent = false; } // the materials stay known: getting the list of all in the game takes 20 ms
        /// Called once for every see-through thing in the world, with its materials: smoke on meshes, and the fires that light it.
        internal static void Look(Renderer r, List<Material> all)
        {
            if (!(r is MeshRenderer)) return; foreach (var m in all) if (m != null) { var s = Find(m); if (s != null) { if (_on && !_lent) Dress(s); } else if (m.name.StartsWith("x_FirePlane", StringComparison.Ordinal)) _fireMeshes.Add(r); }
        }
        /// Another camera is about to draw: it has the game's fog and light, and so must these things.
        internal static void Others(Camera cam) { if (_on && !_lent && cam != Watch.Camera && cam.GetComponent<WaterscapeVolumeOnCamera>() != null) { _lent = true; Undress(); } }

        /// Once per frame, before the picture is drawn, when the fog knows its camera.
        internal static void Tick(bool on, WaterFog fog)
        {
            if (WaitScreen.IsWaiting) _loaded = true; else if (_loaded) { _loaded = false; _nextAll = 0; _others.Clear(); _met.Clear(); } // a world has been loaded, with new materials
            if (!on || !Settings.EffectsOn.On) { PutBack(); return; } if (_plain == null) { _plain = Plugin.Shader<Shader>("Effects.shader"); _flat = Plugin.Shader<Shader>("Flat.shader"); _smoke = Plugin.Shader<Shader>("Smoke.shader"); } float now = Time.unscaledTime; bool begin = !_on || _lent; _on = true; _lent = false;
            Share(fog, now); // before the first material gets the shader: an empty slot crashes the driver
            begin |= Flat.Tick(true);
            if (now >= _nextAll) { _nextAll = float.MaxValue; foreach (var m in Resources.FindObjectsOfTypeAll<Material>()) Find(m); begin = true; }
            if (now >= _next || now < _next - 1)
            {
                _next = now + 0.25f; if (_others.Count > 4000) _others.Clear(); if (_met.Count > 4000) _met.Clear();
                foreach (var r in Particles.All)
                {
                    if (r == null || !_met.Add(r.GetInstanceID())) continue; var s = Find(r.sharedMaterial); if (s == null) { _met.Remove(r.GetInstanceID()); continue; } Dress(s); if (_seen.Count < 300) _seen.Add($"{r.transform.root.name}/{r.name} [{s.On.name}]");
                    if (s.Known) continue; s.Known = true; var sheet = r.GetComponent<ParticleSystem>().textureSheetAnimation; bool cut = sheet.enabled; s.On.SetVector(Tiles, new Vector4(cut ? sheet.numTilesX : 1, cut ? sheet.numTilesY : 1, s.Puffy && r.renderMode != ParticleSystemRenderMode.Mesh && !(r.renderMode == ParticleSystemRenderMode.Stretch && Mathf.Abs(r.lengthScale) >= 3) ? 1 : 0, s.On.name.StartsWith(Thin, StringComparison.Ordinal) ? 5 : 1));
                }
            }
            if (begin) foreach (var s in _skins.Values) Dress(s);
            Flat.Follow(Watch.Camera);
        }
        private static void Share(WaterFog fog, float now)
        {
            var aim = fog.Aim_; var grid = fog.Writes; var lamps = Illumination.Main.Lamps; SmokeShade.Tick(Watch.Camera != null ? Watch.Camera.transform.position : Vector3.zero, -(Vector3)lamps.SunDir, _fires); Shader.SetGlobalTexture("_FxSumLight", grid[0]); Shader.SetGlobalTexture("_FxSumThrough", grid[1]); Shader.SetGlobalTexture("_FxLight", grid[4]);
            Shader.SetGlobalVector("_FxDepth", aim.Depth); Shader.SetGlobalVector("_FxMove", aim.Move); Shader.SetGlobalVector("_FxLastX", aim.LastX); Shader.SetGlobalVector("_FxLastY", aim.LastY); Shader.SetGlobalVector("_FxLastZ", aim.LastZ); Shader.SetGlobalVector("_FxOn", new Vector4(1, Settings.EffectsBright));
            Shader.SetGlobalVector("_FxSunDir", lamps.SunDir); Shader.SetGlobalVector("_FxSunWet", lamps.SunWet); Shader.SetGlobalVector("_FxSunColor", lamps.SunColor); Shader.SetGlobalVector("_FxSunFade", lamps.SunFade); Shader.SetGlobalVector("_FxCast", new Vector4(lamps.Water.w, lamps.CastDepth));
            Shader.SetGlobalVector("_FxSky", Heavens.Working ? Heavens.Average : RenderSettings.ambientSkyColor.linear * RenderSettings.ambientIntensity);
            if (now < _nextFire && now > _nextFire - 1) return; _nextFire = now + 0.5f; _burning.Clear();
            // Fires above the water light the smoke over them, the Aurora's most of all. Each stands for all that burn within its size.
            foreach (var r in Particles.All)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || r.transform.position.y < Ocean.GetOceanLevel()) continue; var m = r.sharedMaterial; if (m == null || m.name.IndexOf("fire", StringComparison.OrdinalIgnoreCase) < 0 || !Uber(m)) continue;
                var b = r.bounds; if (b.extents.magnitude < 1) continue; int i = _burning.FindIndex(o => (o.center - b.center).sqrMagnitude < Mathf.Max(400, o.extents.sqrMagnitude)); if (i < 0) _burning.Add(b); else { var o = _burning[i]; o.Encapsulate(b); _burning[i] = o; }
            }
            _fireMeshes.RemoveWhere(r => r == null);
            foreach (var r in _fireMeshes) if (r.enabled && r.gameObject.activeInHierarchy && r.transform.position.y > Ocean.GetOceanLevel()) { var b = r.bounds; b.extents *= 0.5f; if (!_burning.Exists(o => (o.center - b.center).sqrMagnitude < 400)) _burning.Add(b); } // half: its smoke belongs to the mesh
            var eye = Watch.Camera != null ? Watch.Camera.transform.position : Vector3.zero; float Seen(Bounds b) => b.extents.sqrMagnitude / (b.SqrDistance(eye) + 100); _burning.Sort((a, b) => Seen(b).CompareTo(Seen(a))); // the ones that look largest
            for (int i = 0; i < 16; i++) { bool any = i < _burning.Count; _fires[i] = any ? new Vector4(_burning[i].center.x, _burning[i].center.y, _burning[i].center.z, _burning[i].extents.magnitude * 0.7f) : new Vector4(0, -9999, 0, 1); _fireColors[i] = any ? new Vector4(0.7f, 0.25f, 0.06f) : Vector4.zero; }
            Shader.SetGlobalVectorArray("_FxFire", _fires); Shader.SetGlobalVectorArray("_FxFireColor", _fireColors);
        }

        // ---- Asking the card: all the silt there is, and light at single places for tests (LightPoints in native/PhoticNative/silt.hlsl) ----
        private const int Places = 64; private static readonly Vector4[] _data = new Vector4[Places + 1]; private static bool _waiting; private static RenderTexture _answer; private static IntPtr _answerPtr;
        internal static RenderTexture Answer { get { Make(); return _answer; } } internal static IntPtr AnswerPtr { get { Make(); return _answerPtr; } }
        private static void Make() { if (_answer != null) return; _answer = new RenderTexture(Places + 1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Point, name = "Photic effect light" }; _answer.Create(); _answerPtr = _answer.GetNativeTexturePtr(); }
        /// All the silt in the box: light taken per metre, summed over its cells.
        internal static float AllSilt => _data[Places].x;
        internal static unsafe void Fill(ref NativeRays.Volume v)
        {
            fixed (float* to = v.Ask) { for (int i = 0; i < Places * 4; i++) to[i] = 0; var ask = KickedUp.Probe; if (ask != null) for (int i = 1; i < Places && i <= ask.Length; i++) { var p = ask[i - 1]; to[i * 4] = p.x; to[i * 4 + 1] = p.y; to[i * 4 + 2] = p.z; to[i * 4 + 3] = 1; } }
            if (_waiting || _answer == null) return; _waiting = true; AsyncGPUReadback.Request(_answer, 0, r => { _waiting = false; if (!r.hasError) r.GetData<Vector4>().CopyTo(_data); });
        }
        internal static float SiltAt(int i) => _data[i + 1].w - 1; internal static Vector3 LightHere(int i) => _data[i + 1]; // for KickedUp.Probe
    }
}
