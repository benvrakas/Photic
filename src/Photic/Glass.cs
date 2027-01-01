using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Traced reflections on windows, cockpits, other panes and the water in pools and flooded rooms. The game gives glass one fixed, blurry image per biome
    /// and pool water nothing. Glass.shader draws where the panes are, the plugin sends one ray per point (sea.hlsl, GLASS), and Glass.shader adds the result
    /// a frame later. Ambient switches the game's fixed image off for the same things.
    /// The glass of bases, alien containments and fish tanks also bends the view where it has air on one side and water on the other. A pane that is above the waves has air on both sides, so nothing happens there.
    public static class Glass
    {
        private class Pane { public Of Of; public Setting Gains, Bent; public bool Even; /* flat, though without a second pane */ public bool Within; /* the side of a window that faces the room */ public Renderer On; public int[] Parts; public Material[] Skin; public float[] Plain; public int Seen; public Side Side; public Base Home; public WaterPark Park; public Matrix4x4 To; public Vector4 Shape, Now; public bool Inner; public float Gap; public Vector3 Axis; public Vehicle Craft; public SubRoot Ship; public Matrix4x4 Last, Was; public int LastAt = -9, How; public float Front; public float Over, Gain, Bend; public Vector4 Seed; public Vector3 EyeAt; public float Step; public int EyeWhen = -9, Id; }
        /// What a pane parts. Roof: the glass of a containment towards the outside of the base.
        public enum Side { None, Window, Tank, Roof, FishTank, Craft }
        // Whose glass it is, for the strength of its mirror image. Pod: lifepod and rocket; Wreck: windows of wrecks and abandoned bases; Thing: machines, lockers, laboratory glass and whatever else is see-through.
        private enum Of { Base, Craft, Pod, Wreck, Alien, Thing }
        /// Tests only: the vehicle the camera is in, without the player.
        public static Component Inside;
        private static readonly Dictionary<int, Pane> _panes = new Dictionary<int, Pane>(); private static readonly List<int> _gone = new List<int>();
        private static readonly List<Material> _look = new List<Material>(); private static int _round;
        private static Material _glass; private static readonly Dictionary<int, Material> _waters = new Dictionary<int, Material>();
        /// For tests.
        public static bool On = true; public static int Drawn { get; private set; }
        public static int Known => _panes.Count; public static RenderTexture Where => _place; public static RenderTexture Mirror => _mirror[_newest];
        public static IEnumerable<Renderer> All { get { foreach (var p in _panes.Values) if (p.On != null) yield return p.On; } }

        public static Side SideOf(Renderer r) => _panes.TryGetValue(r.GetInstanceID(), out var p) ? p.Side : Side.None;

        // 0 = neither, 1 = glass, 2 = the water in pools and flooded rooms.
        private static int Kind(Material m)
        {
            if (m == null || m.renderQueue <= 2500) return 0;
            if (m.IsKeywordEnabled("MARMO_SIMPLE_GLASS")) return 1;
            string shader = m.shader.name; if (shader == "FX/WBOIT-WaterPlane" || shader == "FX/WBOIT-WaterBase" || shader == Pools.Name) return 2;
            return shader == "MarmosetUBER" && m.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
        }
        /// Asked by Ambient while the game dresses an object, so before we have looked round.
        public static bool IsPane(Renderer r) => Is(r);
        /// For Pools.cs: every plane of water in pools and flooded rooms, and whether what they mirror is traced.
        internal static void Waters(List<Renderer> to) { foreach (var p in _panes.Values) if (p.On != null && Array.Exists(p.Skin, s => s != null && _waters.ContainsValue(s))) to.Add(p.On); }
        internal static bool IsWater(Material m) => Kind(m) == 2;
        internal static bool Traced => _camera != null;
        internal static bool Is(Renderer r) { r.GetSharedMaterials(_look); foreach (var m in _look) if (Kind(m) == 1) return true; return false; }

        /// Called for every object, spread over many frames.
        private static Transform _rideOn; private static Vector3 _rideAt; private static Quaternion _rideLook; private static int _rideWhen = -9;
        // How the vehicle around the eye has moved since the last picture. Its glass and what that mirrors came along; without this, earlier frames were looked up where the glass would be if it stood in the water, and the reflections jerked. Counted from the eye, because far from the middle of the world the numbers are too coarse.
        private static bool Rode(Transform t, bool large, ref NativeRays.Frame f)
        {
            bool same = t != null && t == _rideOn && _rideWhen == Time.frameCount - 1 && f.PrevEye.w > 0; f.CraftX = f.CraftY = f.CraftZ = f.CraftMore = Vector4.zero; if (t == null) { _rideOn = null; return false; }
            if (same)
            {
                var turn = _rideLook * Quaternion.Inverse(t.rotation); Vector3 eye = f.Eye, then = f.PrevEye, shift = turn * (eye - t.position) + (_rideAt - then); var m = Matrix4x4.TRS(shift, turn, Vector3.one);
                f.CraftX = m.GetRow(0); f.CraftY = m.GetRow(1); f.CraftZ = m.GetRow(2); f.CraftMore = new Vector4(large ? 15 : 3, 0, 0, 0); // things mirrored from nearer than that are taken to be part of it
            }
            _rideOn = t; _rideAt = t.position; _rideLook = t.rotation; _rideWhen = Time.frameCount; return same;
        }
        /// For Wet.cs: panes whose outside is in the open. Home: the base they belong to; Craft: the vehicle; Out, w = 1: the way out, 2: a place on the inside, 0: not known.
        internal struct Outer { public Renderer On; public int[] Parts; public Base Home; public Transform Craft; public Vector4 Out; }
        internal static void Outside(List<Outer> to, Vector3 eye, float far)
        {
            to.Clear(); foreach (var p in _panes.Values)
            {
                if (p.Side != Side.Craft && (p.Side != Side.Window || p.Inner) || p.On == null || !p.On.enabled || !p.On.isVisible || p.On.bounds.SqrDistance(eye) > far * far) continue;
                // A window faces from its inner to its outer pane; a dome or canopy bulges outwards.
                Vector4 way = p.Axis; way.w = 1; if (p.Axis == Vector3.zero) { way = Vector4.zero; var f = p.On.GetComponent<MeshFilter>(); if (f != null && f.sharedMesh != null) { var b = f.sharedMesh.bounds; var s = Vector3.Scale(b.extents, p.On.transform.lossyScale); if (Mathf.Min(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)) > 0.15f) { way = p.On.transform.TransformPoint(b.center); way.w = 2; } } }
                to.Add(new Outer { Out = way, On = p.On, Parts = p.Parts, Home = p.Home, Craft = p.Craft != null ? p.Craft.transform : p.Ship != null ? p.Ship.transform : null });
            }
        }
        /// How bright what lies on the glass is, for the picture's movement (Moves); null while nothing needs it.
        internal static RenderTexture Shine => _movesIn != null ? _shine : null;
        internal static bool Has(int id) => _panes.ContainsKey(id);
        internal static void Look(Renderer r)
        {
            r.GetSharedMaterials(_look); int n = 0; for (int i = 0; i < _look.Count; i++) if (Kind(_look[i]) != 0) n++;
            int id = r.GetInstanceID(); if (n == 0) { _panes.Remove(id); return; }
            if (Player.main != null && r.transform.IsChildOf(Player.main.transform)) return; // the diving mask and what the player holds
            if (!_panes.TryGetValue(id, out var p) || p.Parts.Length != n) { _panes[id] = p = new Pane { On = r, Parts = new int[n], Skin = new Material[n], Plain = new float[n] }; Sort(p); Belongs(p); r.GetSharedMaterials(_look); } // Sort uses the same list for other things
            p.Seen = _round; n = 0; for (int i = 0; i < _look.Count && n < p.Parts.Length; i++) { int kind = Kind(_look[i]); if (kind != 0) { p.Parts[n] = i; p.Plain[n] = kind == 1 && !_look[i].IsKeywordEnabled("WBOIT") && _look[i].HasProperty("_Color") ? 1 - Mathf.Clamp01(_look[i].color.a) : 1; p.Skin[n++] = Skin(_look[i], kind); } }
        }
        // Where in the pattern of used glass a pane lies: another place for each, and the same one every time the world is loaded.
        private static Vector4 SeedOf(Renderer r)
        {
            var owner = r.GetComponentInParent<Vehicle>(); var id = owner != null ? owner.GetComponent<UniqueIdentifier>() : null; var at = owner != null ? Vector3.zero : r.transform.position * 2; int h = 17;
            void Mix(int v) { h = unchecked((h ^ v) * 16777619); h ^= h >> 13; } foreach (char c in r.name) Mix(c); if (id != null && id.Id != null) foreach (char c in id.Id) Mix(c); Mix(Mathf.RoundToInt(at.x)); Mix(Mathf.RoundToInt(at.y)); Mix(Mathf.RoundToInt(at.z));
            float Next() { Mix(7919); return (h & 0xffff) / 65536f * 40; } return new Vector4(Next(), Next(), Next(), owner != null ? 1.7f : 1); // a vehicle is small and one sits close to its glass
        }
        private static RenderTexture _dirt; private static readonly int Dirt = Shader.PropertyToID("_GlassDirt"), Seed = Shader.PropertyToID("_GlassSeed"), Worn = Shader.PropertyToID("_GlassWorn"), Wave = Shader.PropertyToID("_GlassWave");
        /// Tests only.
        public static RenderTexture DirtPicture => _dirt;
        // Painted once by the card, and again when the card lost it.
        private static void PaintDirt(CommandBuffer c)
        {
            if (_dirt == null) _dirt = new RenderTexture(2048, 2048, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "Photic glass, what lies on it", useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, hideFlags = HideFlags.HideAndDontSave };
            if (!_dirt.IsCreated()) { _dirt.Create(); c.SetRenderTarget(_dirt); c.DrawProcedural(Matrix4x4.identity, _glass, 6, MeshTopology.Triangles, 3); c.GenerateMips(_dirt); } c.SetGlobalTexture(Dirt, _dirt);
        }
        // TRIAL(T-175), "glass-border" decides: glass that is flat, as the roof of a large room, which is one shallow piece with slanted sides, is no dome: *Bend, Domes from Outside* does not count for it. Measured by the box around its shape.
        private static bool Flat(Renderer r)
        {
            var g = r.GetComponent<MeshFilter>(); if (g == null || g.sharedMesh == null) return false; var size = Vector3.Scale(g.sharedMesh.bounds.size, r.transform.lossyScale); for (int i = 0; i < 3; i++) size[i] = Mathf.Abs(size[i]);
            float thin = Mathf.Min(size.x, Mathf.Min(size.y, size.z)), wide = Mathf.Max(size.x, Mathf.Max(size.y, size.z)); return thin < 0.14f * (size.x + size.y + size.z - thin - wide);
        }
        private static readonly int Curve = Shader.PropertyToID("_GlassCurve");
        /// For tests: what a pane was taken for.
        public static string Told(Renderer r) { if (!_panes.TryGetValue(r.GetInstanceID(), out var p)) return "no pane"; var g = r.GetComponent<MeshFilter>(); return $"{p.Side}{(p.Inner ? ", inner pane" : "")}, faces {(p.Axis == Vector3.zero ? "every way, curved" : p.Axis.ToString("0.00"))}, bend {p.Bend:0.00}, counts as {(p.Even ? "flat" : "curved")}, curved glass {Settings.CurveOn.Value:0.00}, way {p.How}, sides {p.Now.x:0} {p.Now.y:0}, mesh {(g != null && g.sharedMesh != null ? g.sharedMesh.bounds.size.ToString("0.000") : "none")}"; }
        // Is it one of the panes that keep water out, or in?
        private static void Sort(Pane p)
        {
            p.Seed = SeedOf(p.On);
            var r = p.On; p.Side = Side.None; var fish = r.GetComponentInParent<Aquarium>();
            if (fish != null)
            {
                // The water fills the box of the glass.
                foreach (var g in fish.GetComponentsInChildren<MeshFilter>(true)) if (g.name == "Aquarium_glass" && g.sharedMesh != null) { p.Side = Side.FishTank; Box(p, g); if (g.gameObject.activeInHierarchy) break; }
                return;
            }
            p.Craft = r.GetComponentInParent<Vehicle>(); if (p.Craft != null) { p.Side = Side.Craft; return; }
            var ship = r.GetComponentInParent<SubRoot>(); if (ship != null && ship.isCyclops) { p.Ship = ship; if (r.name.StartsWith("Cyclops_submarine_exterior_glass", StringComparison.OrdinalIgnoreCase)) return; /* the covers of its lamps: as windows into air they turned into mirrors at flat angles, and the lamps behind them were gone */ foreach (var m in r.sharedMaterials) if (m != null && m.name.StartsWith("gloss", StringComparison.Ordinal)) p.Side = Side.Craft; return; } // the skin of its hull; what stands inside has other glass
            p.Home = r.GetComponentInParent<Base>(); if (p.Home == null || p.Home.isGhost) return;
            string piece = ""; for (var t = r.transform; t != null && t != p.Home.transform; t = t.parent) if (t.parent != null && t.parent.name.StartsWith("BaseCell", StringComparison.Ordinal)) piece = t.name;
            if (piece.IndexOf("WaterPark", StringComparison.Ordinal) >= 0) p.Side = piece.IndexOf("CeilingGlass", StringComparison.Ordinal) >= 0 ? Side.Roof : Side.Tank;
            else if (piece.IndexOf("Window", StringComparison.Ordinal) >= 0 || piece.IndexOf("Observatory", StringComparison.Ordinal) >= 0 || piece.IndexOf("Glass", StringComparison.Ordinal) >= 0 || piece.IndexOf("Hatch", StringComparison.Ordinal) >= 0) p.Side = Side.Window;
            // Windows have two panes with air between them, and only the outer one touches the sea. The inner one is flat, the outer one follows the round wall of the room. Taken by itself, the curved one would turn
            // into a mirror near its edges, seen from the water. So the two count as one flat window, which faces from the inner to the outer pane.
            if (p.Side != Side.Window) return; p.Even = Flat(r); bool inner = Named(r, "interior"); if (!inner && !Named(r, "exterior")) return;
            var top = r.transform; while (top.parent != null && !top.parent.name.StartsWith("BaseCell", StringComparison.Ordinal)) top = top.parent;
            Vector3 at = r.bounds.center; Renderer other = null; float least = 1.5f;
            foreach (var o in top.GetComponentsInChildren<Renderer>(true)) if (o != r && Named(o, inner ? "exterior" : "interior") && Is(o)) { float d = Vector3.Distance(o.bounds.center, at); if (d < least && d > 0.05f) { least = d; other = o; } }
            if (other == null) return; p.Inner = inner; p.Axis = (inner ? other.bounds.center - at : at - other.bounds.center).normalized; if (inner) p.Gap = least;
        }
        private static void Belongs(Pane p)
        {
            var r = p.On; bool Is(params string[] words) => Array.Exists(words, w => Named(r, w)); bool built = r.GetComponentInParent<Constructable>() != null; p.Within = Named(r, "inter"); // "interior" and the game's "interrior"
            if (p.Side == Side.Craft || p.Ship != null && !built) { p.Of = Of.Craft; return; }
            if (r.GetComponentInParent<Rocket>() != null || r.GetComponentInParent<EscapePod>() != null || Is("rocket")) { p.Of = Of.Pod; return; }
            if (Is("precursor")) { p.Of = Of.Alien; return; }
            r.GetSharedMaterials(_look); if (p.Side != Side.None || _look.Exists(IsWater)) { p.Of = Of.Base; return; }
            bool window = Is("window", "room", "corridor", "observatory", "hatch", "moon_pool"); if (!built && window && r.GetComponentInParent<Base>() != null) { p.Of = Of.Base; return; }
            bool wreck = Is("abandoned", "starship"); for (var t = r.transform; t != null && !wreck; t = t.parent) wreck = Array.Exists(Wrecks, w => t.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            p.Of = wreck && window && !built ? Of.Wreck : Of.Thing;
        }
        private static readonly string[] Wrecks = { "wreck", "abandoned", "aurora", "starship" };
        /// Whether the game shows a film around the player: the fall in the lifepod or the flight of the rocket.
        private static bool Film => LaunchRocket.isLaunching || uGUI.main != null && uGUI.main.intro != null && uGUI.main.intro.showing;
        private static Setting MirrorOf(Pane p, bool aboard, bool indoors)
        {
            if (Film) return Settings.MirrorFilm; var player = Player.main;
            if (p.Side == Side.FishTank) return Settings.MirrorTankIn; if (p.Side == Side.Tank || p.Side == Side.Roof) return player != null && player.currentWaterPark != null ? Settings.MirrorTankOut : Settings.MirrorTankIn;
            switch (p.Of)
            {
                case Of.Craft: return aboard || p.Ship != null && player != null && player.GetCurrentSub() == p.Ship ? Settings.MirrorCraftOut : Settings.MirrorCraftIn;
                case Of.Pod: return p.Within || player != null && player.currentEscapePod != null ? Settings.MirrorPodOut : Settings.MirrorPodIn;
                case Of.Wreck: return p.Within ? Settings.MirrorWreckOut : Settings.MirrorWreckIn;
                case Of.Alien: return Settings.MirrorAlien;
                case Of.Thing: return Settings.MirrorThing;
                default: return indoors ? Settings.MirrorBaseOut : Settings.MirrorBaseIn; // the water of pools goes with the windows
            }
        }
        /// For tests: the slider a pane's mirror image listens to.
        public static string CaseOf(Renderer r) => _panes.TryGetValue(r.GetInstanceID(), out var p) && p.Gains != null ? p.Gains.Key : "";
        /// For tests: the slider for how strongly a pane bends; empty where there is nothing to bend.
        public static string BendOf(Renderer r) => _panes.TryGetValue(r.GetInstanceID(), out var p) && p.Bent != null && p.Side != Side.None && p.Now.x != p.Now.y ? p.Bent.Key : "";
        /// For tests: the panes in view, by the slider their mirror image listens to.
        public static string Cases { get { var by = new SortedDictionary<string, SortedDictionary<string, int>>(); foreach (var p in _panes.Values) if (p.On != null && p.On.enabled && p.On.isVisible && p.Gains != null) { if (!by.TryGetValue(p.Gains.Key, out var l)) by[p.Gains.Key] = l = new SortedDictionary<string, int>(); l.TryGetValue(p.On.name, out int n); l[p.On.name] = n + 1; } var s = ""; foreach (var b in by) { s += (s == "" ? "" : "; ") + b.Key + ":"; foreach (var l in b.Value) s += $" {l.Value} {l.Key},"; } return s; } }
        private static bool Named(Renderer r, string word) { if (r.name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true; r.GetSharedMaterials(_look); foreach (var m in _look) if (m != null && m.name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
        private static void Box(Pane p, MeshFilter g) { var b = g.sharedMesh.bounds; p.To = Matrix4x4.Translate(-b.center) * g.transform.worldToLocalMatrix; p.Shape = new Vector4(b.extents.x, b.extents.y, b.extents.z, 1); }
        // The containment a pane belongs to; it is built after its walls, so this is asked again until it is there.
        private static void Fill(Pane p)
        {
            if (p.Side != Side.Tank && p.Side != Side.Roof || p.Park != null || (Time.frameCount + p.On.GetInstanceID()) % 30 != 0) return;
            float least = 1e9f; foreach (var w in p.Home.GetComponentsInChildren<WaterPark>()) { float d = (w.transform.position - p.On.bounds.center).sqrMagnitude; if (d < least) { least = d; p.Park = w; } }
            if (p.Park == null) return; float from = 0, to = 0; var frame = p.Park.transform; float radius = p.Park.externalRadius - 0.05f;
            if (p.Park is LargeRoomWaterPark)
            {
                // Long tanks in a row are one. Along the row it runs from the first to the last of them.
                foreach (var w in p.Home.GetComponentsInChildren<LargeRoomWaterPark>()) { var at = frame.InverseTransformPoint(w.transform.position); if (Mathf.Abs(at.y) < 1 && Mathf.Abs(at.z) < 1 && Quaternion.Angle(w.transform.rotation, frame.rotation) < 5) { from = Mathf.Min(from, at.x); to = Mathf.Max(to, at.x + w.wpLength); } }
            }
            p.To = Matrix4x4.Translate(new Vector3(-from, 0, 0)) * frame.worldToLocalMatrix; p.Shape = new Vector4(radius, 0, to - from, 2);
        }
        /// For tests: how many panes of each sort there are.
        public static string Sorted { get { var s = ""; foreach (Side k in Enum.GetValues(typeof(Side))) { int n = 0; foreach (var p in _panes.Values) if (p.Side == k) n++; s += $"{(s == "" ? "" : ", ")}{n} {k}"; } return s; } }
        internal static void LookedRound()
        {
            Pools.Show(); _gone.Clear(); foreach (var p in _panes) if (p.Value.On == null || p.Value.Seen != _round) _gone.Add(p.Key);
            foreach (int id in _gone) _panes.Remove(id); _round++;
        }
        private static Material Skin(Material theirs, int kind)
        {
            if (_glass == null) { _glass = new Material(Plugin.Shader<Shader>("Glass.shader")) { hideFlags = HideFlags.HideAndDontSave }; _glass.SetTexture("_SumLight", Sea.Nothing); _glass.SetTexture("_SumThrough", Sea.Nothing); _glass.SetTexture("_RippleMap", WaterFog.NoNet); _glass.SetTexture("_SeaBeams", Texture2D.blackTexture); } // an empty slot crashes the driver on DirectX 12
            if (kind == 1) return _glass;
            int id = theirs.GetInstanceID(); if (_waters.TryGetValue(id, out var ours) && ours != null) return ours;
            return _waters[id] = new Material(_glass) { hideFlags = HideFlags.HideAndDontSave, name = "Photic pool water" };
        }

        /// The vehicle around the eye, when it is not the Cyclops.
        public static Vehicle Aboard { get; private set; }
        // Where its hull and arms are in the picture (Glass.shader, pass 5). The view through its glass goes past them.
        private static RenderTexture _own; private static readonly List<Renderer> _ownParts = new List<Renderer>(); private static Vehicle _ownOf; private static float _ownUntil; private static readonly int Own = Shader.PropertyToID("_GlassOwn");
        private static bool MarkOwn(Camera cam, Vehicle craft)
        {
            Aboard = craft; if (craft == null || !Settings.Bends(Settings.CraftOut)) { _draw.SetGlobalTexture(Own, Texture2D.blackTexture); return false; }
            if (_own == null || _own.width != cam.pixelWidth || _own.height != cam.pixelHeight)
            {
                if (_own != null) { _own.Release(); UnityEngine.Object.Destroy(_own); }
                _own = new RenderTexture(cam.pixelWidth, cam.pixelHeight, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear) { name = "Photic glass, own vehicle", filterMode = FilterMode.Point }; _own.Create();
            }
            if (_ownOf != craft || Time.unscaledTime > _ownUntil)
            {
                _ownOf = craft; _ownUntil = Time.unscaledTime + 1; _ownParts.Clear();
                foreach (var r in craft.GetComponentsInChildren<Renderer>()) { if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue; r.GetSharedMaterials(_look); foreach (var m in _look) if (m != null && m.renderQueue <= 2500) { _ownParts.Add(r); break; } }
            }
            _draw.SetRenderTarget(_own); _draw.ClearRenderTarget(false, true, Color.clear); int drawn = cam.cullingMask;
            foreach (var r in _ownParts)
            {
                if (r != null && drawn != 0 && (drawn & 1 << r.gameObject.layer) == 0) continue; // every vehicle carries an invisible hull that keeps the sea out of it: where that cuts through the ground, a strip of the view stayed unbent
                if (r == null || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) continue; r.GetSharedMaterials(_look);
                for (int i = 0; i < _look.Count; i++) if (_look[i] != null && _look[i].renderQueue <= 2500) _draw.DrawRenderer(r, _glass, i, 5);
            }
            _draw.SetGlobalTexture(Own, _own); return true;
        }

        private static RenderTexture _place; private static readonly RenderTexture[] _mirror = new RenderTexture[2]; private static readonly IntPtr[] _ptr = new IntPtr[2]; private static IntPtr _placePtr;
        private static CommandBuffer _fill; private static RenderTexture _found; private static readonly RenderTargetIdentifier[] _both = new RenderTargetIdentifier[2];
        private static readonly int Id_ = Shader.PropertyToID("_GlassId"), Step_ = Shader.PropertyToID("_GlassStep");
        // How far the eye may move past a pane in the 24 pictures the smoothing needs: what it can bring out from behind a frame by then gets rays already.
        private static float Moved(Pane p, Vector3 eye)
        {
            var here = p.On.worldToLocalMatrix.MultiplyPoint3x4(eye); float far = p.EyeWhen == Time.frameCount - 1 ? p.On.localToWorldMatrix.MultiplyVector(here - p.EyeAt).magnitude * 24 : 1; p.Step = Mathf.Max(far, p.Step * 0.93f); p.EyeAt = here; p.EyeWhen = Time.frameCount; return p.Step;
        }
        private static CommandBuffer _move; private static RenderTexture _shine, _movesIn; private static readonly RenderTargetIdentifier[] _adds = new RenderTargetIdentifier[2];
        // DLSS, FSR, frame generation and motion blur need to know how the mirror images move, not only what is behind the glass. Kept on purpose as the correct way, although little of it can be seen.
        // How the mirror images move, for everything that puts pictures together from earlier ones (Glass.shader, pass 9). It has to come right after Upscaler's copy of Unity's motion.
        private static bool Moves(Camera cam, in NativeRays.Frame f)
        {
            var up = Upscaler.Main; var motion = up != null ? up.MotionPicture : null; bool on = motion != null && cam.targetTexture != null && Illumination.InFrame;
            if (_movesIn != motion || !on) { if (_move != null) cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _move); _movesIn = null; } if (!on) return false;
            if (_shine == null || _shine.width != motion.width || _shine.height != motion.height) { if (_shine != null) { _shine.Release(); UnityEngine.Object.Destroy(_shine); } _shine = new RenderTexture(motion.width, motion.height, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "Photic glass, how bright its reflections are", filterMode = FilterMode.Point }; _shine.Create(); }
            _move = _move ?? new CommandBuffer { name = "Photic glass, how its reflections move" }; if (_movesIn == null) { cam.AddCommandBuffer(CameraEvent.BeforeImageEffects, _move); _movesIn = motion; } var c = _move; c.Clear();
            c.SetGlobalTexture("_GlassShine", _shine); c.SetGlobalTexture("_GlassPicture", cam.targetTexture); c.SetGlobalTexture("_GlassPlace", _place); c.SetGlobalTexture("_GlassMirror", _mirror[_next]);
            var now = _fogAim; c.SetGlobalVector("_GlassCorner", f.Corner); c.SetGlobalVector("_GlassRight", f.Right); c.SetGlobalVector("_GlassDown", f.Down); c.SetGlobalVector("_GlassNowX", now.X); c.SetGlobalVector("_GlassNowY", now.Y); c.SetGlobalVector("_GlassNowZ", now.Z);
            c.SetGlobalVector("_GlassPrevX", f.PrevX); c.SetGlobalVector("_GlassPrevY", f.PrevY); c.SetGlobalVector("_GlassPrevZ", f.PrevZ); Vector3 gone = f.Eye - f.PrevEye; c.SetGlobalVector("_GlassMoved", gone); c.SetGlobalVector("_GlassCraftX", f.CraftX); c.SetGlobalVector("_GlassCraftY", f.CraftY); c.SetGlobalVector("_GlassCraftZ", f.CraftZ); c.SetGlobalVector("_GlassCraftMore", f.CraftMore);
            c.SetRenderTarget(motion); c.DrawProcedural(Matrix4x4.identity, _glass, 9, MeshTopology.Triangles, 3); return true;
        }
        private static WaterFog.Aimed _fogAim;
        private static CommandBuffer _draw, _bend, _add; private static Camera _camera; private static int _next, _newest, _traced;
        private static readonly int Water = Shader.PropertyToID("_GlassWater"), Sides = Shader.PropertyToID("_GlassSides"), To = Shader.PropertyToID("_GlassTo"), From = Shader.PropertyToID("_GlassFrom"), Shape = Shader.PropertyToID("_GlassShape"), Behind = Shader.PropertyToID("_GlassBehind"), Bent = Shader.PropertyToID("_GlassBent"), Axis = Shader.PropertyToID("_GlassAxis"), Tint = Shader.PropertyToID("_GlassTint"), Veil = Shader.PropertyToID("_GlassVeil"), How = Shader.PropertyToID("_GlassHow"), Over = Shader.PropertyToID("_GlassOver"), Gain = Shader.PropertyToID("_GlassGain"), Marks = Shader.PropertyToID("_GlassMarks"), Bend = Shader.PropertyToID("_GlassBend");
        private static readonly HarmonyLib.AccessTools.FieldRef<WBOIT, Material> Laid = HarmonyLib.AccessTools.FieldRefAccess<WBOIT, Material>("compositeMaterial"); private static readonly RenderTargetIdentifier[] _layers = new RenderTargetIdentifier[2];
        private static readonly int Was = Shader.PropertyToID("_GlassWas");
        private static readonly List<Pane> _bends = new List<Pane>(), _wetFront = new List<Pane>(); // the second: panes with water on the eye's side, see BeforeGlass.cs

        // Where a box is in the picture, in points, with a little room around it.
        private static Rect OnScreen(Camera cam, Bounds b)
        {
            int w = cam.pixelWidth, h = cam.pixelHeight; float x0 = w, x1 = 0, y0 = h, y1 = 0; for (int k = 0; k < 8; k++) { var v = cam.WorldToViewportPoint(b.center + Vector3.Scale(b.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k >> 2) * 2 - 1))); if (v.z < 0.05f) return new Rect(0, 0, w, h); x0 = Mathf.Min(x0, v.x * w); x1 = Mathf.Max(x1, v.x * w); y0 = Mathf.Min(y0, v.y * h); y1 = Mathf.Max(y1, v.y * h); }
            return Rect.MinMaxRect(Mathf.Clamp(x0 - 4, 0, w), Mathf.Clamp(y0 - 4, 0, h), Mathf.Clamp(x1 + 4, 0, w), Mathf.Clamp(y1 + 4, 0, h));
        }
        internal static void Forget()
        {
            if (_camera != null) { _camera.RemoveCommandBuffer(CameraEvent.AfterLighting, _draw); _camera.RemoveCommandBuffer(CameraEvent.AfterLighting, _fill); _camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _bend); _camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, _add); if (_move != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _move); }
            _camera = null; _movesIn = null; _traced = 0; Drawn = 0; Aboard = null;
            foreach (var t in new[] { _place, _found, _mirror[0], _mirror[1], _shine }) if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); }
            BeforeGlass.Release(); _place = _found = _mirror[0] = _mirror[1] = _shine = null;
        }

        /// Lines up this frame's drawing, and tells the plugin what to trace with the next frame.
        internal static RenderTexture[] Place(Camera cam, int w, int h, bool on, WaterFog fog, ref NativeRays.Frame f)
        {
            if (!on || !On || _glass == null) { if (_place != null) Forget(); return null; }
            bool fine = false; foreach (var s in Settings.Panes) fine |= s.Int == 4 && Settings.Bends(s); if (fine) { w = cam.pixelWidth; h = cam.pixelHeight; } // by the settings and not by what is in view: making the pictures anew takes a moment
            if (_place == null || _place.width != w || _place.height != h || _camera != cam)
            {
                Forget(); _draw = _draw ?? new CommandBuffer { name = "Photic glass, nearest" }; _fill = _fill ?? new CommandBuffer { name = "Photic glass, where it is" }; _bend = _bend ?? new CommandBuffer { name = "Photic glass, bent view" }; _add = _add ?? new CommandBuffer { name = "Photic glass, reflections" };
                _place = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { name = "Photic glass, place", filterMode = FilterMode.Point }; _place.Create(); _placePtr = _place.GetNativeTexturePtr(); if (w == cam.pixelWidth && h == cam.pixelHeight) { _found = new RenderTexture(w, h, 0, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear) { name = "Photic glass, found in the picture", filterMode = FilterMode.Point }; _found.Create(); }
                for (int i = 0; i < 2; i++) { _mirror[i] = new RenderTexture(w, h * 2, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Photic glass, mirror", enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; _mirror[i].Create(); _ptr[i] = _mirror[i].GetNativeTexturePtr(); }
                _camera = cam; cam.AddCommandBuffer(CameraEvent.AfterLighting, _draw); cam.AddCommandBuffer(CameraEvent.AfterLighting, _fill); Illumination.Reorder = true; cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _bend); cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, _add);
            }
            _draw.Clear(); _fill.Clear(); _add.Clear(); int next = 0; Shader.SetGlobalFloat("_GlassHigh", 1 + 5 * Weather.Waves * Sea.NormalHeight); PaintDirt(_draw); float worn = Settings.Worn; foreach (var c in new[] { _draw, _add }) { c.SetGlobalVector(Worn, new Vector4(Settings.WornRough, Settings.WornSmudge, Settings.WornScratch, Settings.WornMarks) * worn); c.SetGlobalVector(Wave, new Vector4(Settings.WornWave * worn, Settings.WornDust * worn)); } var pilot = Player.main; bool marked = MarkOwn(cam, Inside != null ? Inside as Vehicle : pilot != null ? pilot.GetVehicle() : null); _both[0] = _place; _both[1] = _found != null ? _found : _place; if (_found != null) _draw.SetRenderTarget(_both, _place); else _draw.SetRenderTarget(_place); _draw.ClearRenderTarget(true, true, Color.clear); _draw.SetRenderTarget(_place); _draw.SetGlobalFloat("_GlassSky", Sea.SkyFromBelow); _draw.SetGlobalFloat("_GlassTall", h); _draw.SetGlobalVector(Sides, new Vector4(0, 0, 0, Ocean.GetOceanLevel()));
            if (_found != null) _fill.SetRenderTarget(_both, _place); else _fill.SetRenderTarget(_place); foreach (var c in new[] { _draw, _add }) c.SetGlobalFloat("_GlassHow", 0);
            _newest = _next; _next = 1 - _next; _traced = Math.Min(_traced + 1, 3); bool ready = _traced > 1; var shown = _mirror[Illumination.InFrame ? _next : _newest];

            Drawn = 0; float reach = 0; Vector3 eye = cam.transform.position; float least = 0.004f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            if (ready)
            {
                var a = fog.Aim_; bool dry = Player.main != null && Player.main.IsInsideWalkable(), lent = fog.Lend(_glass), wet = !dry && lent; _glass.SetFloat("_GlassFogged", lent ? 1 : 0); if (lent) fog.LendBeams(_glass); // no water between the eye and a pane in the same room
                _add.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); if (Shader.GetGlobalFloat("_GlassShow") == 6) _add.ClearRenderTarget(false, true, Color.black); _add.SetGlobalTexture("_GlassPlace", _place); _add.SetGlobalTexture("_GlassMirror", shown);
                _add.SetGlobalVector("_GlassEye", a.Eye - (Vector3)a.Move); _add.SetGlobalVector("_GlassX", a.LastX); _add.SetGlobalVector("_GlassY", a.LastY); _add.SetGlobalVector("_GlassZ", a.LastZ); _add.SetGlobalFloat("_GlassFog", wet ? 1 : 0); bool deep = wet && eye.y < Ocean.GetOceanLevel(); _add.SetGlobalFloat("_GlassDeep", deep ? Mathf.Max(Settings.Reflections, 0.001f) : 0); if (deep) f.SunColor.w = (int)f.SunColor.w | 16384;
                if (wet) foreach (var m in _waters.Values) if (m != null) fog.Lend(m);
            }
            // Where the eye is: in the dry of a base, in a containment, or outside.
            var player = Player.main; var sub = player != null ? player.GetCurrentSub() : null; var room = sub != null ? sub.GetComponent<Base>() : null; var park = player != null ? player.currentWaterPark : null; bool flooded = park == null && room != null && player.IsUnderwater(); float sea = Ocean.GetOceanLevel(); _bends.Clear(); _wetFront.Clear(); Rect frame = default; var ride = Inside != null ? Inside : player != null ? (Component)player.GetVehicle() : null; bool indoors = room != null || sub != null || ride != null; var around = ride != null ? ride : sub != null && sub.isCyclops ? sub : null; bool rode = Rode(around != null ? around.transform : null, around is SubRoot, ref f);
            if (ready)
            {
                _fogAim = fog.Aim_; bool moves = f.PrevEye.w > 0 && Moves(cam, f); if (!moves && _movesIn != null) { cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, _move); _movesIn = null; }
                if (moves) { _add.SetRenderTarget(_shine); _add.ClearRenderTarget(false, true, Color.clear); _adds[0] = BuiltinRenderTextureType.CameraTarget; _adds[1] = _shine; _add.SetRenderTarget(_adds, BuiltinRenderTextureType.CameraTarget); }
            }
            foreach (var p in _panes.Values)
            {
                if (p.On == null || !p.On.enabled || !p.On.isVisible || Pools.Covered(p.On)) continue;
                var b = p.On.bounds; float far = Mathf.Sqrt(b.SqrDistance(eye)); if (b.extents.magnitude < far * least) continue; Drawn++;
                Vector4 sides = new Vector4(0, 0, 0, sea);
                // A vehicle takes its windows along. What was traced a frame ago belongs to where the pane was then.
                bool moves = p.Side == Side.Craft; if (moves) { var here = p.On.localToWorldMatrix; p.Was = !Illumination.InFrame && p.LastAt == Time.frameCount - 1 ? p.Last * here.inverse : Matrix4x4.identity; p.Last = here; p.LastAt = Time.frameCount; }
                bool at = room != null && room == p.Home; bool aboard = moves && (p.Ship != null ? Inside == p.Ship || sub == p.Ship : ride != null && ride == p.Craft);
                var how = moves ? aboard ? Settings.CraftOut : Settings.CraftIn : p.Side == Side.Window ? at ? Settings.BaseOut : Settings.BaseIn : Settings.TankBend; var bend = p.Side == Side.Tank || p.Side == Side.Roof ? park != null ? Settings.BendTankOut : Settings.BendTankIn : p.Side == Side.FishTank ? Settings.BendTankIn : Settings.StrengthOf(how); p.How = Settings.Bends(how, bend) ? how.Int : 0; p.Bend = bend; p.Bent = bend; if (p.How > 1 && far > Settings.BendFar) p.How = 1;
                p.Gains = MirrorOf(p, aboard, indoors); p.Gain = p.Gains; p.Over = at || aboard ? 0 : 1;
                if (p.Side != Side.None && p.How > 0 && (!moves || p.Craft == null || !p.Craft.docked && !p.Craft.precursorOutOfWater))
                {
                    Fill(p); float air = flooded ? 1 : 0; bool home = room != null && room == p.Home, tank = p.Shape.w > 0;
                    if (moves) sides = aboard ? new Vector4(0, 2, 0, sea) : new Vector4(room != null && !flooded ? 0 : 2, 0, 0, sea);
                    else if (p.Side == Side.Window) sides = home && park == null ? new Vector4(air, 2, 0, sea) : home ? new Vector4(0, 2, 0, sea) : new Vector4(2, 0, 0, sea);
                    else if (p.Side == Side.FishTank) sides = new Vector4(air, 1, tank ? 1 : 0, sea);
                    else if (park != null) sides = new Vector4(1, p.Side == Side.Roof ? 2 : 0, 0, sea);
                    else sides = new Vector4(p.Side == Side.Roof && !home ? 2 : air, 1, tank ? 1 : 0, sea);
                    if (p.Inner) sides.z = -p.Gap; // the light only bends at the outer pane, that much further on
                    if (moves) p.Shape = new Vector4(marked && p.Craft != null && p.Craft == Aboard ? 1 : 0, 0, 0, aboard ? 3 : 0); // see _GlassShape
                    if (ready && sides.x != sides.y && !p.Inner) _bends.Add(p);
                }
                // Before a pane of the sea, not of the room or the vehicle around the eye.
                float front = p.Side == Side.None || p.Inner ? 0 : moves ? aboard || room != null && !flooded ? 0 : 2 : at || p.Side == Side.FishTank || p.Side == Side.Tank ? park != null || flooded ? 1 : 0 : 2;
                if (front > 0 && eye.y < sea + 1) { p.Front = front; _wetFront.Add(p); reach = Mathf.Max(reach, far + 2 * b.extents.magnitude); var part = OnScreen(cam, b); frame = _wetFront.Count == 1 ? part : Rect.MinMaxRect(Mathf.Min(frame.xMin, part.xMin), Mathf.Min(frame.yMin, part.yMin), Mathf.Max(frame.xMax, part.xMax), Mathf.Max(frame.yMax, part.yMax)); }
                Vector4 axis = p.Axis; axis.w = p.Axis != Vector3.zero ? 1 : 0;
                p.Id = _found != null && p.How == 2 && sides.x != sides.y && !p.Inner ? 1 + next++ % 60 : 0; _fill.SetGlobalFloat(Id_, p.Id); _fill.SetGlobalFloat(Step_, Moved(p, eye)); _draw.SetGlobalFloat(Over, p.Over);
                _fill.SetGlobalVector(Seed, p.Seed); if (ready) _add.SetGlobalVector(Seed, p.Seed); _fill.SetGlobalVector(Sides, sides); _fill.SetGlobalVector(Axis, axis); _fill.SetGlobalFloat(How, Mathf.Clamp(p.How - 1, 0, 2)); _fill.SetGlobalFloat(Over, p.Over); _fill.SetGlobalFloat(Bend, p.Bend); _fill.SetGlobalFloat(Curve, p.Even ? 1 : Settings.CurveOn); _fill.SetGlobalVector(Marks, new Vector4(fine && (p.How == 3 || p.How == 4 && Settings.BendRate.Int == 0) ? 1 : 0, p.Gain <= 0 ? 1 : 0, rode && aboard ? 1 : 0, p.How == 2 ? 1 : 0)); if (ready) { _add.SetGlobalFloat(Over, p.Over); _add.SetGlobalFloat(Bend, p.Bend); _add.SetGlobalFloat(Curve, p.Even ? 1 : Settings.CurveOn); _add.SetGlobalFloat(Gain, p.Gain); } _fill.SetGlobalVector(Shape, moves || sides.z > 0 ? p.Shape : Vector4.zero); if (sides.z > 0) { _fill.SetGlobalMatrix(To, p.To); _fill.SetGlobalMatrix(From, p.To.inverse); } if (ready) { _add.SetGlobalFloat("_GlassStays", moves && !(rode && aboard) ? 0 : 1); _add.SetGlobalVector(Sides, sides); _add.SetGlobalVector(Axis, axis); _add.SetGlobalMatrix(Was, moves ? p.Was : Matrix4x4.identity); } p.Now = sides;
                for (int i = 0; i < p.Parts.Length; i++)
                {
                    float water = p.Skin[i] == _glass ? 0 : 1;
                    _fill.SetGlobalFloat(Water, water); _fill.DrawRenderer(p.On, p.Skin[i], p.Parts[i], 0); _draw.SetGlobalFloat(Water, water); _draw.DrawRenderer(p.On, p.Skin[i], p.Parts[i], 7);
                    if (ready) { _add.SetGlobalFloat(Water, water); _add.DrawRenderer(p.On, p.Skin[i], p.Parts[i], 1); }
                }
            }
            // See-through things, the panes' own tint among them, wait in two layers that the game lays over the picture at the very end.
            var veils = cam.GetComponent<WBOIT>(); var laid = veils != null && veils.enabled ? Laid(veils) : null; bool layered = laid != null && veils.GetTextureA() != null && veils.GetTextureB() != null;
            var panes = ready && layered ? BeforeGlass.Wanted(cam, reach, eye) : null; if (panes == null) BeforeGlass.Rest(); bool through = false; foreach (var p in _bends) through |= p.Over == 0; // out of a cockpit or a room: what is before other panes bends along
            if (panes != null)
            {
                _fill.SetRenderTarget(panes); _fill.ClearRenderTarget(true, true, Color.clear); _fill.SetGlobalFloat(Water, 0); foreach (var p in _wetFront) { _fill.SetGlobalVector(Sides, new Vector4(p.Front, 0, 0, sea)); for (int i = 0; i < p.Parts.Length; i++) if (p.Skin[i] == _glass) _fill.DrawRenderer(p.On, _glass, p.Parts[i], 10); }
                if (!through) { BeforeGlass.Panes(_add, _glass, laid, veils.GetTextureA(), veils.GetTextureB()); BeforeGlass.Fill(_add, BuiltinRenderTextureType.CameraTarget, laid, veils.GetTextureA(), frame); }
            }
            _bend.Clear(); NativeRays.Time(_bend, NativeRays.Part.GlassDrawing, false); NativeRays.Time(_add, NativeRays.Part.GlassDrawing, true); // _bend runs right before _add
            if (_bends.Count > 0)
            {
                // They all look at the same picture: the one from before the first of them was drawn.
                _bend.GetTemporaryRT(Behind, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear); 
                // The see-through things have to bend as well, so they are laid over it here, and taken out of the layers where a pane bends.
                if (layered) _bend.Blit(BuiltinRenderTextureType.CameraTarget, Behind, laid); else _bend.Blit(BuiltinRenderTextureType.CameraTarget, Behind); _bend.SetGlobalTexture(Behind, Behind); if (panes != null && through) BeforeGlass.Fill(_bend, Behind, laid, veils.GetTextureA(), frame);
                // What the layers do to light from behind: the share they let through and what they add. For what a ray brings.
                foreach (int t in new[] { Tint, Veil }) { _bend.GetTemporaryRT(t, -2, -2, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); var plain = t == Tint ? Texture2D.whiteTexture : Texture2D.blackTexture; if (layered) _bend.Blit(plain, t, laid); else _bend.Blit(plain, t); if (panes != null && through) BeforeGlass.Over(_bend, t); _bend.SetGlobalTexture(t, t); }
                _bend.GetTemporaryRT(Bent, -1, -1, 24, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); _bend.SetRenderTarget(Bent); _bend.ClearRenderTarget(true, true, Color.clear);
                var a = fog.Aim_; _bend.SetGlobalTexture("_GlassPlace", _place); _bend.SetGlobalTexture("_GlassMirror", shown); _bend.SetGlobalFloat(Water, 0); _bend.SetGlobalFloat("_GlassSky", Sea.SkyFromBelow);
                _bend.SetGlobalVector("_GlassEye", a.Eye - (Vector3)a.Move); _bend.SetGlobalVector("_GlassX", a.LastX); _bend.SetGlobalVector("_GlassY", a.LastY); _bend.SetGlobalVector("_GlassZ", a.LastZ);
                _bend.SetGlobalTexture("_GlassFound", _found != null ? (Texture)_found : Texture2D.blackTexture);
                foreach (var p in _bends) { _bend.SetGlobalVector(Sides, p.Now); _bend.SetGlobalFloat(Over, p.Over); for (int i = 0; i < p.Parts.Length; i++) if (p.Skin[i] == _glass) _bend.DrawRenderer(p.On, _glass, p.Parts[i], 8); }
                foreach (var p in _bends)
                {
                    _bend.SetGlobalFloat(Id_, p.Id);
                    _bend.SetGlobalVector(Seed, p.Seed); _bend.SetGlobalMatrix(Was, p.Side == Side.Craft ? p.Was : Matrix4x4.identity); _bend.SetGlobalVector(Sides, p.Now); _bend.SetGlobalFloat(How, Mathf.Clamp(p.How - 1, 0, 2)); _bend.SetGlobalFloat(Over, p.Over); _bend.SetGlobalFloat(Bend, p.Bend); _bend.SetGlobalFloat(Curve, p.Even ? 1 : Settings.CurveOn); _bend.SetGlobalFloat(Gain, p.Gain); _bend.SetGlobalVector(Axis, new Vector4(p.Axis.x, p.Axis.y, p.Axis.z, p.Axis != Vector3.zero ? 1 : 0)); _bend.SetGlobalMatrix(To, p.To); _bend.SetGlobalMatrix(From, p.To.inverse); _bend.SetGlobalVector(Shape, p.Shape);
                    for (int i = 0; i < p.Parts.Length; i++) if (p.Skin[i] == _glass) { _bend.SetGlobalFloat("_GlassPlain", p.Plain[i]); _bend.DrawRenderer(p.On, _glass, p.Parts[i], 2); }
                }
                _bend.SetGlobalTexture(Bent, Bent); _bend.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); _bend.DrawProcedural(Matrix4x4.identity, _glass, 3, MeshTopology.Triangles, 3);
                if (layered) { _layers[0] = veils.GetTextureA(); _layers[1] = veils.GetTextureB(); _bend.SetRenderTarget(_layers, BuiltinRenderTextureType.CameraTarget); _bend.DrawProcedural(Matrix4x4.identity, _glass, 4, MeshTopology.Triangles, 3); _bend.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); }
                _bend.ReleaseTemporaryRT(Tint); _bend.ReleaseTemporaryRT(Veil); _bend.ReleaseTemporaryRT(Behind); _bend.ReleaseTemporaryRT(Bent);
            }
            f.GlassPlace = _placePtr; f.GlassOut = _ptr[_next]; f.GlassOld = _ptr[_newest]; return new[] { _place, _mirror[_next], _mirror[_newest] };
        }
    }
}
