using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Photic
{
    /// Small copies of the game's textures, and the material values the ray tracer needs. Entries are counted and reused.
    public class RayMaterials
    {
        private const int MapSize = 128, AlbedoLayers = 1024, GlowLayers = 256;

        private class Layers
        {
            public Texture Maps; public int Depth; public Action<Texture, int> Fill;
            private readonly Dictionary<int, int> _of = new Dictionary<int, int>();
            private readonly List<int> _texture = new List<int>(), _uses = new List<int>();
            private int _next;

            public int Take(Texture t)
            {
                int id = t.GetInstanceID();
                if (_of.TryGetValue(id, out int at)) { _uses[at]++; return at; }
                if (_uses.Count < Depth) { at = _uses.Count; _uses.Add(0); _texture.Add(0); }
                else
                {
                    // Full: reuse a layer nothing needs any more. Unused ones are kept until then, in case they come back.
                    int tried = 0;
                    while (tried < _uses.Count && _uses[_next] > 0) { _next = (_next + 1) % _uses.Count; tried++; }
                    if (tried == _uses.Count) return -1;
                    at = _next;
                    _next = (_next + 1) % _uses.Count;
                    _of.Remove(_texture[at]);
                }
                _uses[at] = 1; _texture[at] = id; _of[id] = at;
                Fill(t, at); return at;
            }
            public void Drop(int at) { if (at >= 0) _uses[at]--; }
            public int InUse { get { int n = 0; foreach (int u in _uses) if (u > 0) n++; return n; } }
        }

        // The same textures as the game has them, still packed, up to 512 across. For what is seen directly in a mirror or through a pane that bends light; the small copies would be a blur there.
        // 44 MB for the first kind, 87 for the second. Long ones lie side by side in their layer until it is full: they repeat anyway, so a ray only has to look at a smaller part (bits 17 and 20 on of the number say how small, along each side). Small ones and rare formats stay with the small copies.
        private const int SharpSize = 512, SharpLayers = 256; private static readonly TextureFormat[] SharpKinds = { TextureFormat.DXT1, TextureFormat.DXT5 };
        private readonly Layers[] _sharp = new Layers[2]; internal readonly Texture[] SharpPair = new Texture[2]; public readonly IntPtr SharpMaps, SharpMaps2; private readonly Dictionary<string, int> _dull = new Dictionary<string, int>();
        public string SharpInfo => $"{_sharp[0].InUse} + {_sharp[1].InUse} sharp textures; not sharp: {string.Join(", ", System.Linq.Enumerable.Select(_dull, d => d.Value + " " + d.Key))}";
        private int TakeSharp(Texture t)
        {
            if (t == null) return -1; var x = t as Texture2D; int kind = x == null ? -1 : Array.IndexOf(SharpKinds, x.format);
            string why = x == null ? "no picture" : kind < 0 ? x.format.ToString() : !Mathf.IsPowerOfTwo(x.width) || !Mathf.IsPowerOfTwo(x.height) || Mathf.Max(x.width, x.height) > Mathf.Min(x.width, x.height) * 4 ? $"{x.width}x{x.height}" : Mathf.Max(x.width, x.height) < SharpSize ? "small" : 1 << (x.mipmapCount - 1) != Mathf.Max(x.width, x.height) ? "no smaller sizes" : Mathf.Max(QualitySettings.masterTextureLimit, x.streamingMipmaps ? x.loadedMipmapLevel : 0) > Skipped(x) ? $"not whole (limit {QualitySettings.masterTextureLimit}, streams {x.streamingMipmaps}, has from size {x.loadedMipmapLevel} of {x.width})"
                : !UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(x.graphicsFormat) ? "not a colour" : null;
            if (why != null) { _dull.TryGetValue(why, out int n); _dull[why] = n + 1; return -1; }
            int at = _sharp[kind].Take(t); if (at < 0) return -1; int skip = Skipped(x); return at | kind << 16 | Steps(SharpSize / (x.width >> skip)) << 17 | Steps(SharpSize / (x.height >> skip)) << 20;
        }
        private static int Steps(int times) { int n = 0; while (1 << n < times) n++; return n; }
        private static int Skipped(Texture t) => Steps(Mathf.Max(t.width, t.height) / SharpSize); // so many of its sizes are too big
        /// For tests: the sharp copies, made as small as the small ones, must look the same.
        public string CompareSharp()
        {
            int n = 0, bad = 0, longs = 0; double worst = 0; string which = ""; var was = RenderTexture.active; var a = RenderTexture.GetTemporary(MapSize, MapSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); var b = RenderTexture.GetTemporary(a.descriptor); var read = new Texture2D(MapSize, MapSize, TextureFormat.RGBA32, false);
            Color32[] Get(RenderTexture r) { RenderTexture.active = r; read.ReadPixels(new Rect(0, 0, MapSize, MapSize), 0, 0); return read.GetPixels32(); }
            foreach (var e in _entries.Values)
            {
                var m = Table[e.Index]; if (m.Sharp < 0 || m.Albedo < 0 || n >= 150) continue; n++; int kind = m.Sharp >> 16 & 1; if (m.Sharp >> 17 != 0) longs++; var one = new Texture2D(MapSize, MapSize, SharpKinds[kind], false, false);
                UnityEngine.Graphics.CopyTexture(SharpPair[kind], m.Sharp & 65535, 2, one, 0, 0); UnityEngine.Graphics.Blit(one, a, new Vector2(1f / (1 << (m.Sharp >> 17 & 7)), 1f / (1 << (m.Sharp >> 20 & 7))), Vector2.zero); UnityEngine.Graphics.CopyTexture(Albedo, m.Albedo, 0, b, 0, 0); var p = Get(a); var q = Get(b); Object.Destroy(one);
                double sum = 0; for (int i = 0; i < p.Length; i++) sum += Math.Abs(p[i].r - q[i].r) + Math.Abs(p[i].g - q[i].g) + Math.Abs(p[i].b - q[i].b); sum /= p.Length * 3; if (sum > 12) bad++; if (sum > worst) { worst = sum; which = e.Name; }
            }
            RenderTexture.active = was; RenderTexture.ReleaseTemporary(a); RenderTexture.ReleaseTemporary(b); Object.Destroy(read); return $"{n} sharp textures compared, {longs} of them long, {bad} differ, worst {worst:0.0} of 255 ({which})";
        }
        private void DropSharp(int at) { if (at >= 0) _sharp[at >> 16 & 1].Drop(at & 65535); }
        // Same textures as in Convert, so that the two always fit together.
        private void Sharpen(Material m, ref NativeRays.Material o)
        {
            Texture Of(string name) => m.HasProperty(name) ? m.GetTexture(name) : null; o.Sharp = o.SharpGlow = o.SharpCap = -1;
            if (IsGround(m)) { bool capped = Capped(m); o.Sharp = TakeSharp(Of(capped ? "_SideTexture" : "_MainTex")); if (capped) o.SharpCap = TakeSharp(Of("_CapTexture")); return; }
            if (o.CapAlbedo >= 0) o.SharpCap = TakeSharp(Of("_SpecTex"));
            if (o.Albedo >= 0) o.Sharp = TakeSharp(Of("_MainTex")); if (o.GlowMap >= 0 && (o.Ground & 8) == 0) o.SharpGlow = TakeSharp(Of("_Illum"));
        }

        private class Entry { public float Size; public int Index, Uses; public string Name; public Material On; public Vector3 Shine; }

        private readonly Layers _albedo = new Layers(), _glow = new Layers();
        private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();
        private readonly Stack<int> _free = new Stack<int>();
        private RenderTexture _scratch;

        public NativeRays.Material[] Table = new NativeRays.Material[512];
        public int Count { get; private set; }
        internal readonly List<int> Changed = new List<int>(); // entries of the table the plugin does not know yet
        public int InUse => _entries.Count;
        public int TexturesInUse => _albedo.InUse + _glow.InUse;
        // Read once: asking Unity for these makes the main thread wait for the render thread.
        public readonly IntPtr AlbedoMaps, GlowMaps;
        public Texture Albedo => _albedo.Maps;
        public Texture Glow => _glow.Maps;

        public RayMaterials()
        {
            _albedo.Maps = Make(AlbedoLayers, "Photic colours"); _albedo.Depth = AlbedoLayers;
            _glow.Maps = Make(GlowLayers, "Photic glows"); _glow.Depth = GlowLayers;
            foreach (var l in new[] { _albedo, _glow }) l.Fill = (t, at) =>
            {
                // Unity does not make the smaller sizes for a texture array, so make them here and copy each one in.
                var small = Scratch(); UnityEngine.Graphics.Blit(t, small); small.GenerateMips(); for (int mip = 0; MapSize >> mip > 0; mip++) UnityEngine.Graphics.CopyTexture(small, 0, mip, l.Maps, at, mip);
            };
            for (int k = 0; k < 2; k++)
            {
                var l = _sharp[k] = new Layers { Depth = SharpLayers }; var maps = new Texture2DArray(SharpSize, SharpSize, SharpLayers, SharpKinds[k], true, false) { filterMode = FilterMode.Trilinear, name = "Photic sharp textures " + k, hideFlags = HideFlags.HideAndDontSave };
                maps.Apply(false, true); l.Maps = SharpPair[k] = maps; l.Fill = (t, at) => { int skip = Skipped(t); if (t.width == t.height) { for (int mip = 0; SharpSize >> mip > 0; mip++) UnityEngine.Graphics.CopyTexture(t, 0, mip + skip, l.Maps, at, mip); return; }
                    for (int mip = 0; ; mip++) { int w = t.width >> mip + skip, h = t.height >> mip + skip, all = SharpSize >> mip; if (w < 4 || h < 4) break; for (int y = 0; y < all; y += h) for (int x = 0; x < all; x += w) UnityEngine.Graphics.CopyTexture(t, 0, mip + skip, 0, 0, w, h, l.Maps, at, mip, x, y); } };
            }
            SharpMaps = SharpPair[0].GetNativeTexturePtr(); SharpMaps2 = SharpPair[1].GetNativeTexturePtr();
            AlbedoMaps = _albedo.Maps.GetNativeTexturePtr();
            GlowMaps = _glow.Maps.GetNativeTexturePtr();
        }

        public void Dispose()
        {
            foreach (var t in new[] { (RenderTexture)_albedo.Maps, (RenderTexture)_glow.Maps, _scratch }) if (t != null) { t.Release(); Object.Destroy(t); }
            foreach (var t in SharpPair) if (t != null) Object.Destroy(t);
        }

        private static RenderTexture Make(int layers, string name)
        {
            var t = new RenderTexture(MapSize, MapSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            { useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, name = name, hideFlags = HideFlags.HideAndDontSave };
            if (layers > 1) { t.dimension = TextureDimension.Tex2DArray; t.volumeDepth = layers; }
            t.Create();
            return t;
        }
        private RenderTexture Scratch() => _scratch != null ? _scratch : _scratch = Make(1, "Photic scratch");

        // Grass is left out too: the game sways it while drawing, so our copy would be in the wrong place and shade the ground.
        public static bool IsSolid(Material m) => m != null && (Opaque(m) || GlowsThrough(m) || OnlyGlows(m));

        // The shell around a giant floater: everywhere about a fifth solid, just at the limit from which rays take see-through things for solid. So they met it in patches, and the ball inside lit the rock only through the gaps.
        private static bool IsClear(Material m) => m.name.StartsWith("Floater_large_shell", StringComparison.Ordinal);
        /// Whether rays meet it.
        public static bool IsTraced(Material m) => IsSolid(m) && !IsClear(m);

        private static bool IsGrass(Material m) => m.shader.name.EndsWith("Terrain Grass");
        // Shaders that keep glow in one channel of a texture they share with shine and gloss. The surface's own colour is what shines.
        private static bool HasSig(Material m) => m.HasProperty("_SIGstr") && m.HasProperty("_SIGMap") && m.GetTexture("_SIGMap") != null && Mathf.Max(GlowLevels.Sig(m).y, GlowLevels.Sig(m).w) > 0.02f && !IsGround(m);
        // Ion crystals glow without a glow picture: their shader draws moving squares in a colour of its own.
        private static bool IsCrystal(Material m) => m.IsKeywordEnabled("FX_IONCRYSTAL") && m.HasProperty("_SquaresColor") && m.HasProperty("_GlowStrength");
        /// Glowing grass: its light is counted, but rays pass through it.
        public static bool OnlyGlows(Material m) => m != null && IsGrass(m) && HasSig(m);

        public static bool Glows(Material m) => m != null && (HasSig(m) || IsCrystal(m)) || m != null && Mathf.Max(Replaced.OwnColour(m).x, Replaced.OwnColour(m).y) >= 0.05f && m.HasProperty("_Illum") && m.GetTexture("_Illum") != null || m != null && m.IsKeywordEnabled("MARMO_EMISSION") && m.HasProperty("_Illum") && m.HasProperty("_GlowStrength")
            && GlowLevels.Strongest(m) >= 0.05f;

        // See-through things that glow, such as fins and air bladders, are traced as if cut out. Not decals: they lie in the same place as the wall behind them.
        private static bool GlowsThrough(Material m) => Glows(m) && m.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) < 0 && m.shader.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) < 0
            && !(m.HasProperty("_EnableSimpleGlass") && m.GetFloat("_EnableSimpleGlass") > 0) && m.name.IndexOf("decal", StringComparison.OrdinalIgnoreCase) < 0;

        private static bool Opaque(Material m) => m.renderQueue < 3000 && !(m.shader.name.EndsWith("Terrain Grass") ||
            m.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 || m.shader.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0
            || (m.HasProperty("_EnableSimpleGlass") && m.GetFloat("_EnableSimpleGlass") > 0) || m.GetTag("RenderType", false) == "Transparent");

        /// Returns the material's place in the table and counts one more use of it.
        public int Take(Material m, bool alive, bool creature = false, float size = 0)
        {
            int id = m.GetInstanceID();
            if (_entries.TryGetValue(id, out var e)) { e.Uses++; return e.Index; }
            int at = _free.Count > 0 ? _free.Pop() : Count++;
            if (at >= Table.Length) Array.Resize(ref Table, Table.Length * 2);
            Replaced.Found(m, alive); TextureSharpness.Found(m); RawShine.Found(m); Glossy.Found(m); GlowLevels.Found(m);
            _entries[id] = new Entry { Index = at, Uses = 1, Size = size, On = m, Name = (IsGround(m) ? "Ground " : "") + m.name.Replace(" (Instance)", "") };
            Table[at] = Convert(m); if (!IsGround(m)) { _entries[id].Shine = ShineOf(m); Shine(_entries[id]); if ((Table[at].Ground & ThreeColours) != 0) _painted.Add(_entries[id]); } Soften(alive, creature, ref Table[at]); Sharpen(m, ref Table[at]);
            Table[at].Strength = GlowStrengths.Lit(_entries[id].Name); Table[at].Nearby = Nearby(size); Changed.Add(at);
            return at;
        }

        public void Drop(int materialId)
        {
            var e = _entries[materialId];
            if (--e.Uses > 0) return;
            _albedo.Drop(Table[e.Index].Albedo);
            _glow.Drop(Table[e.Index].GlowMap); DropSharp(Table[e.Index].Sharp); DropSharp(Table[e.Index].SharpGlow); DropSharp(Table[e.Index].SharpCap);
            _albedo.Drop(Table[e.Index].CapAlbedo); ((Table[e.Index].Ground & ThreeColours) != 0 ? _albedo : _glow).Drop(Table[e.Index].CapGlow); _painted.Remove(e);
            _entries.Remove(materialId);
            _free.Push(e.Index);
        }

        // TRIAL(T-128) What a surface throws back by its shine. Metal has a dark colour of its own and lives from its shine: the alien buildings throw back about 4 % by their colour and 18 % by their shine.
        // For rays it counts as light thrown everywhere, on average over all angles; the picture of the shine is CapAlbedo. See WithShine in scene.hlsli.
        private static Vector3 ShineOf(Material m)
        {
            if (!HasShine(m)) return Vector3.zero; Color c = m.HasProperty("_SpecColor") ? m.GetColor("_SpecColor").linear : Color.white; float f = m.HasProperty("_Fresnel") ? m.GetFloat("_Fresnel") : 0, sum = 0;
            for (int i = 0; i < 32; i++) { float facing = (i + 0.5f) / 32; sum += 2 * facing * Mathf.Pow(Mathf.Clamp01(1.25f - f * facing), 5) / 32; } // the game's own way from dull straight on to shiny at a flat angle
            return new Vector3(c.r, c.g, c.b) * (sum * Glossy.Strength(m));
        }
        private static bool HasShine(Material m) => m.IsKeywordEnabled("MARMO_SPECMAP") && m.HasProperty("_SpecInt") && m.HasProperty("_SpecTex") && m.GetTexture("_SpecTex") != null;
        private bool Shine(Entry e) { var s = e.Shine * Settings.RayShine; var t = new Vector4(s.x, s.y, s.z, 0); if (Table[e.Index].CapTint == t) return false; Table[e.Index].CapTint = t; return true; }
        internal void ApplyShine() { foreach (var e in _entries.Values) if (e.On != null && !IsGround(e.On) && Shine(e)) Changed.Add(e.Index); }

        // TRIAL(T-129) Vehicles and some base parts have three colours of paint, which the player can change at any time. CapGlow: the picture of where each goes; Cap.x and y: the second and third colour.
        private const int ThreeColours = 1024;
        private readonly List<Entry> _painted = new List<Entry>(); private float _repaint;
        private static float Packed(Color c) { float P(float v) => Mathf.Round(Mathf.Pow(Mathf.Clamp01(v), 1 / 2.2f) * 255); return P(c.r) * 65536 + P(c.g) * 256 + P(c.b); }
        private static bool Paint(Material m, ref NativeRays.Material o)
        {
            Vector4 tint = m.GetColor("_Color").linear; float two = Packed(m.GetColor("_Color2").linear), three = Packed(m.GetColor("_Color3").linear); if (o.Tint == tint && o.Cap.x == two && o.Cap.y == three) return false;
            o.Tint = tint; o.Cap = new Vector4(two, three, 0, 0); return true;
        }
        internal void Repaint()
        {
            if (Time.unscaledTime < _repaint) return; _repaint = Time.unscaledTime + 0.5f; foreach (var e in _painted) if (e.On != null && Paint(e.On, ref Table[e.Index])) Changed.Add(e.Index);
        }

        private int _levels;
        public void ApplyStrengths()
        {
            bool levels = _levels != GlowStrengths.Levels; _levels = GlowStrengths.Levels;
            foreach (var e in _entries.Values)
            {
                float s = GlowStrengths.Lit(e.Name); bool again = levels && e.On != null && !IsGround(e.On) && (GlowLevels.Holds(e.On) || GlowStrengths.Level(e.Name, out _) || GlowStrengths.Tint(e.Name) != Vector3.one); if (s == Table[e.Index].Strength && !again) continue;
                Table[e.Index].Strength = s; if (again) Emission(e.On, ref Table[e.Index]); Changed.Add(e.Index);
            }
        }
        // How strongly it glows, by day and at night. The textures are chosen in Convert.
        private static void Emission(Material m, ref NativeRays.Material o)
        {
            Glowing(m, ref o); var t = GlowStrengths.Tint(m.name); if (t != Vector3.one) { o.Glow.x *= t.x; o.Glow.y *= t.y; o.Glow.z *= t.z; }
        }
        private static void Glowing(Material m, ref NativeRays.Material o)
        {
            GlowLevels.Get(m, out var parts, out var sig, out var crystal, out bool both);
            if (HasSig(m)) { float d = Mathf.Max(sig.y, sig.w * 0.001f, 1e-6f); o.Glow = new Vector4(d, d, d, sig.w / d); }
            if (IsCrystal(m)) { float d = Mathf.Max(crystal.x, crystal.y * 0.001f); var c = m.GetColor("_SquaresColor").linear * (m.GetFloat("_GlowStrength") * 0.25f * d); o.Glow = new Vector4(c.r, c.g, c.b, d > 0 ? crystal.y / d : 1); }
            else if (GlowPicture(m) != null)
            {
                float day = parts.x, night = parts.y;
                // The colour carries the strength by day, w how much stronger or weaker it is at night. Things that only glow at night keep a trace by day.
                float scale = Mathf.Max(day, night * 0.001f); var color = (Vector4)m.GetColor("_GlowColor").linear;
                if (!both) { o.Glow = color * scale; o.Glow.w = scale > 0 ? night / scale : 1; return; }
                // Both glows in one: the picture times cap.rgb and the thing's own colour times cap.w, all times Glow. See Lookup in scene.hlsli.
                float allDay = Mathf.Max(day, 0) + parts.z, allNight = Mathf.Max(night, 0) + parts.w, all = Mathf.Max(allDay, allNight * 0.001f, 1e-6f); var c = color * (Mathf.Max(day, night * 0.001f, 0) / all);
                o.Cap = new Vector4(c.x, c.y, c.z, Mathf.Max(parts.z, parts.w * 0.001f) / all); o.Glow = new Vector4(all, all, all, allNight / all);
            }
        }
        // The light of a glowing skin builds up over the first metres. In something as big as a Ghost Leviathan, whose skin is see-through, that must take longer than the way to its own insides.
        private static float Nearby(float size) { float r = Mathf.Min(size * 0.06f * Settings.GlowInner, 12); return r * r; }
        internal void ApplyNearby() { foreach (var e in _entries.Values) if (e.Size > 0) { float n = Nearby(e.Size); if (n == Table[e.Index].Nearby) continue; Table[e.Index].Nearby = n; Changed.Add(e.Index); } }
        public string NameAt(int index) { foreach (var e in _entries.Values) if (e.Index == index) return e.Name; return "?"; }

        // TRIAL(T-169): where the game's own shader is given no picture, it takes white: the thing then has, or glows in, the plain color of its material. Common in mods; in the game itself some thirty dark or yellow panels.
        private static Texture GlowPicture(Material m) { if (!m.IsKeywordEnabled("MARMO_EMISSION") || !m.HasProperty("_Illum")) return null; var t = m.GetTexture("_Illum"); return t != null ? t : Texture2D.whiteTexture; }

        private static bool Capped(Material m) => Relief.Is(m) ? m.IsKeywordEnabled("CAPPED") : m.HasProperty("_CapTexture"); // our own ground shader has the properties of both
        private static bool IsGround(Material m) => m.shader.name.StartsWith("UWE/Terrain/Triplanar") || Relief.Is(m);
        /// One of the layers the game paints over the ground, in exactly the same place.
        public static bool IsLayer(Material m) => m != null && IsGround(m) && m.HasProperty("_IsOpaque") && m.GetFloat("_IsOpaque") < 0.5f;

        // What flowing lava gives off, in linear light. Its glow comes from a formula of eight moving pictures (Flow in Ground.hlsl). This is the mean of it over a large piece; it changes by 2 % at most
        // while the lava flows, so its light never flickers. The white picture as GlowMap only says that it glows.
        private static readonly Vector4 LavaGlow = new Vector4(0.52f, 0.038f, 0.004f, 1);
        // Terrain has its own shaders, with other names for everything. Its glow, such as that of lava, sits in a texture together with shine and gloss.
        private NativeRays.Material ConvertGround(Material m)
        {
            bool capped = Capped(m); float F(string name, float other) => m.HasProperty(name) ? m.GetFloat(name) : other;
            Color C(string name) => m.HasProperty(name) ? m.GetColor(name).linear : Color.white;
            int Map(Layers to, string name) { var t = m.HasProperty(name) ? m.GetTexture(name) : null; return t != null ? to.Take(t) : -1; }
            bool glows = m.IsKeywordEnabled("UWE_SIG"); float side = glows ? F(capped ? "_SideEmissionScale" : "_EmissionScale", 1) : 0, top = glows && capped ? F("_CapEmissionScale", 1) : 0;
            string sig = capped ? "_SideSIGMap" : "_SIGMap"; var map = m.HasProperty(sig) ? m.GetTexture(sig) : null;
            if (Relief.Flows(m)) return new NativeRays.Material
            {
                Ground = 1 | (IsLayer(m) ? 4 : 0) | 512, Albedo = Map(_albedo, "_MainTex"), CapAlbedo = -1, CapGlow = -1, GlowMap = _glow.Take(Texture2D.whiteTexture), GlowTexture = Texture2D.whiteTexture.GetInstanceID(),
                Tint = C("_Color"), CapTint = LavaGlow, Glow = Vector4.one, ST = new Vector4(F("_TriplanarScale", 0.1f), 0.1f, F("_BorderBlendRange", 0.5f), F("_BorderBlendOffset", 0))
            };
            return new NativeRays.Material
            {
                Ground = (capped ? 2 : 1) | (IsLayer(m) ? 4 : 0), Albedo = Map(_albedo, capped ? "_SideTexture" : "_MainTex"), CapAlbedo = capped ? Map(_albedo, "_CapTexture") : -1,
                GlowMap = side > 0 ? Map(_glow, sig) : -1, CapGlow = top > 0 ? Map(_glow, "_CapSIGMap") : -1, GlowTexture = map != null ? map.GetInstanceID() : 0,
                Tint = C("_Color"), CapTint = new Vector4(C("_CapColor").r, C("_CapColor").g, C("_CapColor").b, side), Glow = Vector4.one,
                ST = new Vector4(F(capped ? "_SideScale" : "_TriplanarScale", 0.1f), F("_CapScale", 0.1f), F("_BorderBlendRange", 0.5f), F("_BorderBlendOffset", 0)),
                Cap = new Vector4(F("_CapBorderBlendRange", 0.1f), F("_CapBorderBlendOffset", 0), F("_CapBorderBlendAngle", 1), top)
            };
        }

        // Whether light gets through: 16 = a leaf that sways (Convert), 64 = one that does not, 32 = flesh and skin. A creature's fins belong to the same material as its body, so soft.hlsli tells them apart by what lies behind.
        public const int SoftKinds = 16 | 32 | 64;
        /// Solid, but the game changes its shape while it draws it, by up to a hand or two. Rays know it at rest, see Lifted in gi.hlsl.
        public const int Bends = 256;
        private static void Soften(bool alive, bool creature, ref NativeRays.Material o)
        {
            if (!alive || (o.Ground & 3) != 0) return;
            if (creature) o.Ground |= 32; else if ((o.Ground & 16) == 0) o.Ground |= o.Cutoff > 0 ? 64 : 32;
        }

        private NativeRays.Material Convert(Material m)
        {
            if (IsGround(m)) return ConvertGround(m);
            var o = new NativeRays.Material { Albedo = -1, GlowMap = -1, CapAlbedo = -1, CapGlow = -1, Tint = Vector4.one, ST = new Vector4(1, 1, 0, 0) };
            var main = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
            if (main != null)
            {
                o.Albedo = _albedo.Take(main);
                Vector2 s = m.GetTextureScale("_MainTex"), f = m.GetTextureOffset("_MainTex");
                o.ST = new Vector4(s.x, s.y, f.x, f.y);
                if (m.HasProperty("_Color")) o.Tint = m.GetColor("_Color").linear;
            }
            else if (m.HasProperty("_MainTex") && m.HasProperty("_Color")) o.Tint = m.GetColor("_Color").linear;
            else o.Tint = new Color(0.55f, 0.5f, 0.42f).linear;
            if (HasSig(m))
            {
                var sig = m.GetTexture("_SIGMap");
                o.Ground = 8; o.GlowMap = _glow.Take(sig); o.GlowTexture = sig.GetInstanceID() ^ (main != null ? main.GetInstanceID() * 31 : 0); o.CapAlbedo = o.CapGlow = -1;
                // Grass fades from one colour at the root to another at the tip, with two of each.
                if (m.HasProperty("_BotColor2")) o.Tint = (m.GetColor("_Color").linear + m.GetColor("_Color2").linear + m.GetColor("_BotColor").linear + m.GetColor("_BotColor2").linear) * 0.25f;
                if (IsGrass(m)) o.Cutoff = Mathf.Max(0.05f, m.GetFloat("_Cutoff"));
            }
            var glow = GlowPicture(m);
            if (IsCrystal(m)) { o.GlowMap = _glow.Take(Texture2D.whiteTexture); o.GlowTexture = Texture2D.whiteTexture.GetInstanceID(); }
            else if (glow != null)
            {
                o.GlowMap = _glow.Take(glow); o.GlowTexture = glow.GetInstanceID(); GlowLevels.Get(m, out _, out _, out _, out bool both);
                if (both) { o.Ground |= 128; o.GlowTexture ^= m.GetInstanceID() * 31; o.CapAlbedo = o.CapGlow = -1; }
            }
            Emission(m, ref o);
            if (HasShine(m)) o.CapAlbedo = _albedo.Take(m.GetTexture("_SpecTex"));
            if (main != null && (o.Ground & (8 | 128)) == 0 && m.IsKeywordEnabled("UWE_3COLOR") && m.HasProperty("_Color3") && m.HasProperty("_MultiColorMask") && m.GetTexture("_MultiColorMask") != null && (o.CapGlow = _albedo.Take(m.GetTexture("_MultiColorMask"))) >= 0)
            {
                o.Ground |= ThreeColours; Paint(m, ref o);
            }
            if (m.IsKeywordEnabled("MARMO_ALPHA_CLIP") || (m.HasProperty("_EnableCutOff") && m.GetFloat("_EnableCutOff") > 0))
                o.Cutoff = Mathf.Max(0.05f, m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : 0.5f);
            if (o.Cutoff <= 0 && !Opaque(m)) o.Cutoff = 0.2f;
            if (m.IsKeywordEnabled("UWE_WAVING") || m.IsKeywordEnabled("FX_KELP")) 
            {
                o.Ground |= 16; // whatever sways is thin enough for light to shine through: leaves, fins, soft coral
                if (o.Cutoff <= 0 && m.HasProperty("_MyCullVariable") && m.GetFloat("_MyCullVariable") == 2) o.Ground |= Bends; // closed all around: a trunk, a stem
            }
            return o;
        }
    }
}
