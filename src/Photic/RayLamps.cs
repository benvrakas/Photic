using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Photic
{
    /// The game's lamps near the camera, and the sun, in the form the ray tracer wants them.
    public class RayLamps
    {
        private const int Most = 64, Judged_ = 256; // on the card; looked at
        private const float LookEvery = 0.25f, Reach = 160f;
        private readonly List<Light> _near = new List<Light>();
        private readonly Dictionary<int, Setting> _kind = new Dictionary<int, Setting>(); // which slider a lamp listens to
        private readonly HashSet<int> _fills = new HashSet<int>();
        private static Setting Kind(Light l)
        {
            if (BaseLamps.Dead(l)) return null; // dark
            var stick = l.GetComponentInParent<LEDLight>(); if (stick != null && stick.deployed) return InBase(l) ? Settings.BaseInside : Settings.LampsHand; // a light stick that was put down lights the room
            if (l.GetComponentInParent<PlayerTool>() != null || (Player.main != null && Player.main.GetVehicle() == null && l.transform.IsChildOf(Player.main.transform))) return Settings.LampsHand;
            if (l.GetComponentInParent<Vehicle>() != null) return Settings.LampsVehicle;
            var sub = l.GetComponentInParent<SubRoot>();
            if (sub != null && sub.isCyclops) return Settings.LampsVehicle;
            return !BaseLamps.Holds(l) ? Settings.LampsOther : InBase(l) ? Settings.BaseInside : Settings.BaseOutside;
        }
        // In a room of a base, not on its hull.
        internal static bool InBase(Component l)
        {
            var home = l.GetComponentInParent<Base>(); if (home == null || home.IsCellEmpty(home.WorldToGrid(l.transform.position))) return false;
            var built = l.GetComponentInParent<Constructable>(); return built == null || built.allowedInBase;
        }
        /// Beside the beam of a flashlight or a vehicle the game hangs a second lamp that shines all around, so that things nearby are not black. It lights things here too, but not the water:
        /// it hangs right at the eye, and laid a grey veil over the whole picture, also far outside the beam.
        public static bool Fill(Light l) { if (l.type != LightType.Point || l.transform.parent == null) return false; var kind = Kind(l); if (kind != Settings.LampsHand && kind != Settings.LampsVehicle) return false; foreach (var o in l.transform.parent.GetComponentsInChildren<Light>(true)) if (o.type == LightType.Spot && (o.transform.position - l.transform.position).sqrMagnitude < 4) return true; return false; }
        // The game has over 2,000 lamps, and most are not lamps: they stand in for light it can't work out. One in the middle of a glowing plant, one in front of a
        // glowing panel, one named "bounce". With path tracing the glow itself gives that light, so those would count twice. Each lamp is judged by how much the glowing
        // surfaces around it give off. Nothing is changed on the game's own lamps: they are only left out here. Test "lamps" lists them all.
        public enum Role { Lamp, Doubled, Fake, Flames }
        public class Verdict { public Role Is; public float Glow, Own, Around; public Vector3 Offset, Half; public bool Asked, Beam, Sure, Alone, Natural, Moving, Bare; public Vector3 Keep, Want = Vector3.one, Goal = Vector3.one; } // Natural: a lamp of a plant or a cave; Keep: the share of its light that is used now
        /// The game also hangs spotlights in empty water or air, only for the mood, such as nine of 150 m over the Sea Emperor. It paints no cone there. What they light stays as it is, but a real beam
        /// would begin with a hard tip in the middle of nowhere, so theirs is weaker and fades in (volume.hlsl). A lamp is: a cone the game paints itself, a mesh of the same thing close by (2 m at most
        /// in all of the game's files), anything that can move or be built, or a glowing surface close by, which Answer() finds out: the panels in alien halls are things of their own.
        private const float LampReach = 2.5f, LampGlow = 0.1f; // measured in the alien halls: 0.17 to 4.6 beside panels, 0 elsewhere
        private static bool HasLamp(Light l)
        {
            if (l.GetComponentInParent<VFXVolumetricLight>() != null || Indoors(l) || l.GetComponentInParent<PlayerTool>() != null || l.GetComponentInParent<Creature>() != null || l.GetComponentInParent<Rigidbody>() != null) return true;
            var whole = l.GetComponentInParent<UniqueIdentifier>(); var root = whole != null ? whole.transform : l.transform.parent != null ? l.transform.parent : l.transform;
            root.GetComponentsInChildren(true, _shapes); var at = l.transform.position; foreach (var r in _shapes) if (!(r is ParticleSystemRenderer) && r.bounds.SqrDistance(at) < LampReach * LampReach) return true;
            return false;
        }
        /// One bit for each of Lamps: a light without a lamp.
        internal uint Bare0, Bare1;
        private readonly Dictionary<int, Verdict> _verdicts = new Dictionary<int, Verdict>();
        private const float Enough = 0.15f; // share of the lamp's own light that the glow around it must have
        /// For tests: count every lamp.
        public bool KeepAll; public string Judged(Light l) => _verdicts.TryGetValue(l.GetInstanceID(), out var v) ? $"{v.Is}, own {v.Own:0.00}, glow around {v.Glow:0.00}, alone {v.Alone}{(v.Natural ? $", natural, keeps {v.Keep.ToString("0.00")}" : "")}" : "not judged";
        public Verdict VerdictOf(Light l) => _verdicts.TryGetValue(l.GetInstanceID(), out var v) ? v : null;
        public static float Around(Light l) => Mathf.Clamp(l.range * 0.3f, 1.5f, 4);
        // About a hundred kinds of lamp in the game are only a light: put by hand among plants, in caves, or on an invisible box in the Aurora. The glow or the fire they stand
        // in for belongs to something else, up to several metres away, so it is looked for further out. What has none is spread over an area, so that no orb shows.
        private static float AroundAlone(Light l) => Mathf.Clamp(l.range * 0.75f, 4, 16);
        // A lamp in the middle of a big plant is far from the glowing dots on its skin: the whole plant counts, as far as its lamp reaches.
        private static float AroundWhole(Light l)
        {
            float around = Around(l); if (Indoors(l)) return around; var whole = l.GetComponentInParent<UniqueIdentifier>(); if (whole == null || whole.transform == l.transform) return around;
            whole.GetComponentsInChildren(true, _shapes); var at = l.transform.position; bool any = false; var all = new Bounds();
            foreach (var r in _shapes) { if (r is ParticleSystemRenderer) continue; if (any) all.Encapsulate(r.bounds); else { all = r.bounds; any = true; } }
            if (!any || all.SqrDistance(at) > 1) return around; var far = Vector3.Max(all.max - at, at - all.min); float size = Mathf.Max(far.x, Mathf.Max(far.y, far.z));
            return Mathf.Max(around, Mathf.Min(size * 1.1f, l.range)); // in something as big as the Aurora it stays with what the lamp reaches
        }
        private static bool Indoors(Light l) => l.GetComponentInParent<SubRoot>() != null || l.GetComponentInParent<Vehicle>() != null;
        private static readonly List<Renderer> _shapes = new List<Renderer>();
        private static bool Alone(Light l)
        {
            if (Indoors(l) || l.GetComponentInParent<Creature>() != null) return false;
            var root = l.transform.parent == null || l.GetComponent<UniqueIdentifier>() != null ? l.transform : l.transform.parent;
            root.GetComponentsInChildren(true, _shapes); var at = l.transform.position; // also what is hidden now: from far away a plant shows a simpler shape
            foreach (var r in _shapes) if (!(r is ParticleSystemRenderer) && r.bounds.SqrDistance(at) < 1) return false;
            return true;
        }
        private readonly Vector4[] _places = new Vector4[Judged_], _glow = new Vector4[Judged_]; private readonly Verdict[] _asked = new Verdict[Judged_]; private readonly Light[] _askedOf = new Light[Judged_];
        // Lamps in nature stand in for a glow too, but often for more than what glows there: the pale lamps in blood kelp are not its red seeds, and by night the glow around may be gone. So these are not
        // left out: they give what the glow around them does not, colour by colour. Of the glow only a part counts, because much of it shines away from what the lamp lights, and what lies right beside it gets little.
        private const float Counts = 0.35f;
        private static readonly string[] Built = { "precursor", "gun_", "aurora", "ship", "wreck", "exoroom", "teleporter", "prison", "base", "elevator" }, Plants = { "coral", "kelp", "plant", "mushroom", "koosh", "tree", "flower", "jelly", "vine" };
        private static bool Natural(Light l, Verdict v)
        {
            if (Indoors(l) || Named(l, Built) || l.GetComponentInParent<Creature>() != null) return false;
            string biome = LargeWorld.main != null ? (LargeWorld.main.GetBiome(l.transform.position) ?? "").ToLowerInvariant() : ""; if (biome.Contains("precursor") || biome.Contains("ship") || biome.Contains("prison") || biome.Contains("base")) return false;
            return v.Alone || Named(l, Plants) || Replaced.Grown(l.transform);
        }
        private static readonly string[] FakeNames = { "bounce", "ambient", "_amb" }, FireNames = { "fire", "flame", "spark", "elec", "explo", "portal", "meteor" };
        private static bool Named(Light l, string[] names) { var t = l.transform; for (int i = 0; i < 3 && t != null; i++, t = t.parent) { string n = t.name.ToLowerInvariant(); if (names.Any(n.Contains) && !n.Contains("firefly")) return true; } return false; }
        private void Judge()
        {
            int n = 0; ParticleSystemRenderer[] fires = null;
            foreach (var l in _near)
            {
                int id = l.GetInstanceID();
                if (!_verdicts.TryGetValue(id, out var v))
                {
                    _verdicts[id] = v = new Verdict { Beam = l.type == LightType.Spot || l.GetComponentInParent<PlayerTool>() != null }; // no glowing surface throws a beam
                    if (l.type == LightType.Spot) v.Bare = !HasLamp(l);
                    if (!v.Beam)
                    {
                        v.Alone = Alone(l); v.Around = v.Alone ? AroundAlone(l) : AroundWhole(l); bool fire = !Indoors(l) && Named(l, FireNames);
                        if (Named(l, FakeNames)) v.Is = Role.Fake;
                        else if (Fire(l, v)) { v.Is = Role.Flames; v.Sure = Named(l, FireNames); }
                        else if ((v.Sure = fire) || v.Alone) // what is named after a fire keeps its lamp, also next to a glowing panel
                        {
                            if (fires == null) fires = Particles.All.Where(r => r != null && r.enabled && FireNames.Any(r.name.ToLowerInvariant().Contains)).ToArray();
                            if (FireNear(l, v, fires)) { v.Is = Role.Flames; v.Sure = true; } else { v.Alone = true; v.Half = Vector3.one * Mathf.Min(2.5f, l.range * 0.15f); }
                        }
                        v.Natural = v.Is == Role.Lamp && !v.Sure && Natural(l, v);
                    }
                }
                if (v.Asked && v.Alone && !v.Sure && v.Is == Role.Lamp && TwinIsDoubled(l)) v.Is = Role.Doubled;
                if (v.Bare && l.isActiveAndEnabled) { var b = l.transform.position; _places[n] = new Vector4(b.x, b.y, b.z, -LampReach); _askedOf[n] = l; _asked[n++] = v; if (n == Judged_) break; continue; }
                if (v.Beam || v.Sure || v.Is == Role.Doubled && !v.Natural || v.Is == Role.Fake || !l.isActiveAndEnabled || l.intensity <= 0) continue; // once known it stays so: a glow that is turned down must not bring the lamp back
                var c = l.color.linear; float own = Mathf.Max(c.r, c.g, c.b) * Mathf.GammaToLinearSpace(l.intensity) * l.range * l.range * 0.04f; if (own > v.Own) v.Own = own; // some flicker or fade in: the brightest counts
                var p = l.transform.position; _places[n] = new Vector4(p.x, p.y, p.z, l.GetComponentInParent<Creature>() != null ? v.Around : -v.Around); _askedOf[n] = l; _asked[n++] = v; if (n == Judged_) break; // creatures that only swim by do not count
            }
            if (n == 0) return;
            _toAsk = n; _tries = 0; Answer();
        }
        private int _toAsk, _tries;
        // The render thread may be at work just then. Waiting for it held the game up for as much as 4 ms, so it is asked again in the next frame.
        private void Answer()
        {
            int n = _toAsk; if (n == 0 || !NativeRays.GlowNear(_places, n, Night, _glow, ++_tries > 10)) return; _toAsk = 0; for (int i = 0; i < n; i++) if (_askedOf[i] == null) return; // a lamp that is gone: the next look asks again
            for (int i = 0; i < n; i++) { var v = _asked[i]; v.Asked = true; v.Glow = Mathf.Max(v.Glow, _glow[i].w * Settings.NormalGlow / Mathf.PI); if (v.Beam) { if (v.Glow > LampGlow) v.Bare = false; continue; } if (v.Glow > v.Own * Enough) v.Is = Role.Doubled; if (v.Natural) v.Want = Rest(_askedOf[i], v, _glow[i]); }
            for (int i = 0; i < n; i++) { var v = _asked[i]; if (!v.Natural) continue; v.Goal = v.Alone ? OfTwins(_askedOf[i], v.Want) : v.Want; for (int k = 0; k < 3; k++) if (Mathf.Abs(v.Goal[k] - v.Keep[k]) > 0.06f) v.Moving = true; }
            if (_verdicts.Count > 4000) _verdicts.Clear();
        }
        private static Vector3 Rest(Light l, Verdict v, Vector4 glow)
        {
            var c = l.color.linear; float most = Mathf.Max(c.r, Mathf.Max(c.g, c.b)); var rest = Vector3.one; if (most <= 0 || v.Own <= 0) return rest;
            for (int k = 0; k < 3; k++) if (c[k] > most * 0.03f) rest[k] = Mathf.Clamp01(1 - glow[k] * (Settings.NormalGlow / Mathf.PI * Counts) / (v.Own * c[k] / most)); return rest;
        }
        private Vector3 OfTwins(Light l, Vector3 rest)
        {
            var parent = l.transform.parent; if (parent == null || parent.GetComponent<UniqueIdentifier>() == null) return rest; parent.GetComponentsInChildren(true, _twins); if (_twins.Count > 12) return rest; var c = l.color;
            foreach (var t in _twins) if (t != l && _verdicts.TryGetValue(t.GetInstanceID(), out var v) && v.Natural && Mathf.Abs(t.color.r - c.r) + Mathf.Abs(t.color.g - c.g) + Mathf.Abs(t.color.b - c.b) < 0.1f) rest = Vector3.Min(rest, v.Want);
            return rest;
        }
        // The biggest plants have a ring of lamps far out around them. They all stand in for the same glow, so when one of them counts double, the others of its colour do too.
        private static readonly List<Light> _twins = new List<Light>();
        private bool TwinIsDoubled(Light l)
        {
            var parent = l.transform.parent; if (parent == null || parent.GetComponent<UniqueIdentifier>() == null) return false; parent.GetComponentsInChildren(true, _twins); if (_twins.Count > 12) return false; var c = l.color;
            foreach (var t in _twins) if (t != l && _verdicts.TryGetValue(t.GetInstanceID(), out var v) && v.Is == Role.Doubled && Mathf.Abs(t.color.r - c.r) + Mathf.Abs(t.color.g - c.g) + Mathf.Abs(t.color.b - c.b) < 0.1f) return true;
            return false;
        }
        // Particles around it that shine by themselves: flames, sparks, a portal. Gives the box they fill.
        private static readonly List<ParticleSystemRenderer> _bits = new List<ParticleSystemRenderer>();
        private static bool Fire(Light l, Verdict v)
        {
            var root = l.transform.parent != null ? l.transform.parent : l.transform; root.GetComponentsInChildren(false, _bits); var at = l.transform.position; bool any = false; var all = new Bounds();
            foreach (var r in _bits)
            {
                if (!r.enabled) continue; var b = r.bounds; if (b.extents.sqrMagnitude < 0.01f || b.SqrDistance(at) > 1 || b.extents.magnitude > l.range) continue;
                if (any) all.Encapsulate(b); else { all = b; any = true; }
            }
            if (!any) return false;
            v.Half = Vector3.Min(all.extents * 0.6f, Vector3.one * Mathf.Min(1.5f, l.range * 0.3f)); v.Offset = Vector3.ClampMagnitude(all.center - at, l.range * 0.3f); return true;
        }

        // Flames that belong to something else than the lamp. Only reddish lamps stand in for fire.
        private static bool FireNear(Light l, Verdict v, ParticleSystemRenderer[] fires)
        {
            if (l.color.r < l.color.b * 1.5f) return false; var at = l.transform.position; float reach = Mathf.Clamp(l.range * 0.4f, 2, 6); bool any = false; var all = new Bounds();
            foreach (var r in fires)
            {
                var b = r.bounds; if (b.extents.sqrMagnitude < 0.01f || b.extents.magnitude > l.range || (b.center - at).sqrMagnitude > reach * reach) continue;
                if (any) all.Encapsulate(b); else { all = b; any = true; }
            }
            if (!any) return false;
            v.Half = Vector3.Min(all.extents * 0.7f, Vector3.one * Mathf.Min(3, l.range * 0.25f)); v.Offset = Vector3.ClampMagnitude(all.center - at, reach); return true;
        }

        private readonly Dictionary<Light, float> _far = new Dictionary<Light, float>(); // from the eye to where its light begins
        private float _nextLook;
        internal readonly List<Light> WithShadows = new List<Light>(); // every kind, however many
        public readonly NativeRays.Lamp[] Lamps = new NativeRays.Lamp[Most];
        public int Count { get; private set; } public int LeftOut { get; private set; }
        /// Path tracing: all light is ours. Otherwise the game draws its lamps itself, and what they light has to bounce.
        internal bool Whole; public IReadOnlyList<Light> Near => _near;
        public Vector4 Water, SunDir, SunWet, SunColor, SunFade; public float CastDepth, ClearWater, Night;
        public Vector3 Loss;            // of the water at the camera, per metre, before the player's own settings
        public Vector2 SkyShares;       // strength of the two images of the surroundings
        public float ClearHere;         // metres without loss there
        private readonly float[] _here = new float[WaterMap.Values]; private Vector3 _lastEye; private float _lastTime = -1;

        internal void Update(Vector3 eye, WaterMap map)
        {
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + LookEvery;
                _near.Clear(); _kind.Clear(); _fills.Clear(); WithShadows.Clear();
                foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    if (l.shadows != LightShadows.None) WithShadows.Add(l);
                    if ((l.type == LightType.Point || l.type == LightType.Spot) && (l.transform.position - eye).sqrMagnitude < (Reach + l.range * 1.5f) * (Reach + l.range * 1.5f)) _near.Add(l);
                }
                if (_near.Count > Most) { _far.Clear(); foreach (var l in _near) _far[l] = (l.transform.position - eye).magnitude - l.range; _near.Sort((a, b) => _far[a].CompareTo(_far[b])); }
                if (_near.Count > Judged_) _near.RemoveRange(Judged_, _near.Count - Judged_);
                Judge();
            }
            else Answer();
            Count = 0; LeftOut = 0; Bare0 = Bare1 = 0;
            foreach (var l in _near)
            {
                if (l == null || !l.isActiveAndEnabled || l.intensity <= 0) continue;
                int id = l.GetInstanceID(); Verdict v = null; var keep = Vector3.one;
                if (Whole && !KeepAll && Settings.GlowOn.On && _verdicts.TryGetValue(id, out v))
                {
                    if (v.Natural)
                    {
                        // Only while it is on its way, because the fog starts afresh around a lamp that changes.
                        if (v.Moving) { float step = Time.unscaledDeltaTime * 1.2f; for (int k = 0; k < 3; k++) v.Keep[k] = Mathf.MoveTowards(v.Keep[k], v.Goal[k], step); v.Moving = v.Keep != v.Goal; }
                        keep = Vector3.Lerp(v.Is == Role.Doubled ? Vector3.zero : Vector3.one, v.Keep, Settings.LampsFill); if (Mathf.Max(keep.x, Mathf.Max(keep.y, keep.z)) < 0.03f) { LeftOut++; continue; }
                    }
                    else if (v.Is == Role.Doubled || v.Is == Role.Fake) { LeftOut++; continue; }
                }
                if (Count >= Most) break;
                if (!_kind.TryGetValue(id, out var kind)) { _kind[id] = kind = Kind(l); if (Fill(l)) _fills.Add(id); }
                float times = (kind != null ? kind : Settings.GlowOn.On ? 0 : Settings.LampsOther) * Settings.LampsAll; if (times <= 0) continue;
                var c = l.color.linear * (Mathf.GammaToLinearSpace(l.intensity) * times); // how Unity itself combines them with this game's settings
                bool spot = l.type == LightType.Spot, soft = Whole && !KeepAll, wide = v != null && !v.Beam && (v.Is == Role.Flames || v.Alone);
                if (spot && _verdicts.TryGetValue(id, out var its) && its.Bare) { if (Count < 32) Bare0 |= 1u << Count; else Bare1 |= 1u << (Count - 32); }
                Lamps[Count++] = new NativeRays.Lamp
                {
                    At = l.transform.position + (wide ? v.Offset : Vector3.zero), Range = soft ? -l.range : l.range, Color = Vector3.Scale(new Vector3(c.r, c.g, c.b), keep), Dir = spot ? l.transform.forward : wide ? v.Half : Vector3.zero,
                    Outer = spot ? Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad) : -2, Inner = spot ? Mathf.Cos(l.spotAngle * 0.35f * Mathf.Deg2Rad) : _fills.Contains(id) ? -3 : -2
                };
            }
            Sun(eye, map);
        }

        /// What a lamp of the list gives at a point after the water on the way, and the direction to it. faded: with its loss by distance.
        internal Vector3 At(int i, Vector3 p, out Vector3 to, bool faded = true)
        {
            var l = Lamps[i]; to = l.At - p; float dd = to.sqrMagnitude, far = Mathf.Sqrt(dd); to /= Mathf.Max(far, 1e-4f); float y = Mathf.Min(dd / (l.Range * l.Range * 2.25f), 1), a = faded ? (1 - y * y) * (1 - y * y) / (1 + 56.25f * y) : 1; // LampFade in cache.hlsli
            if (y >= 1) return Vector3.zero; if (l.Outer > -1.5f) a *= Mathf.SmoothStep(0, 1, (-Vector3.Dot(to, l.Dir) - l.Outer) / Mathf.Max(l.Inner - l.Outer, 1e-4f)); if (a <= 0) return Vector3.zero;
            float wet = p.y < SunFade.w ? Mathf.Max(0, far - ClearWater) : 0; return Vector3.Scale(l.Color * a, new Vector3(Mathf.Exp(-Water.x * wet), Mathf.Exp(-Water.y * wet), Mathf.Exp(-Water.z * wet)));
        }
        /// Where sunlight goes at a point, and how much of it is left there.
        internal Vector3 SunWay(Vector3 p) => p.y < SunFade.w ? (Vector3)SunWet : (Vector3)SunDir;
        internal Vector3 SunAt(Vector3 p)
        {
            Vector3 c = SunColor; if (p.y >= SunFade.w) return c; float path = (SunFade.w - p.y) / Mathf.Max(-SunWet.y, 0.1f); return Vector3.Scale(c * SunWet.w, new Vector3(Mathf.Exp(-path * SunFade.x), Mathf.Exp(-path * SunFade.y), Mathf.Exp(-path * SunFade.z)));
        }

        /// The way light takes below a flat sea, by Snell's law: steeper than above, and never flatter than about 41 degrees.
        internal static Vector3 Flat(Vector3 d, float k) { d = d.normalized; return new Vector3(d.x / k, -Mathf.Sqrt(Mathf.Max(1 - (1 - d.y * d.y) / (k * k), 1e-4f)), d.z / k); }
        /// The way sunlight takes under water, on average over the present waves, and how much of it gets in: everything that the sun does below the surface follows from this. A low sun is mostly mirrored away by a flat sea; waves turn their sides to it, let more in and send it on flatter.
        /// w: strength across its way. The same light comes down on more or less ground than that, so that flat ground stays as bright as it was, less what the sea throws back. A sun overhead counts as let in whole.
        internal static Vector4 Bent(Vector3 d)
        {
            const float k = Settings.Dense; d = d.normalized; if (!Settings.SunBends.On) return new Vector4(d.x, d.y, d.z, 1);
            float wide = Mathf.Sqrt(d.x * d.x + d.z * d.z), side = 0, down = 0; if (d.y >= -1e-3f) { var flat = Flat(d, k); return new Vector4(flat.x, flat.y, flat.z, 0); }
            var let = LetIn(wide, -d.y, Sea.Steep, k); side = let.x; down = let.y; float x = wide > 1e-4f ? d.x / wide : 0, z = wide > 1e-4f ? d.z / wide : 0, top = (k - 1) / (k + 1);
            return new Vector4(x * side, -down, z * side, let.z / (1 - top * top) * -d.y / down);
        }
        // Mean way (along, down) and share of the light that comes in at a slant (wide, high = cosine and sine of the sun's height), over slopes spread evenly around level by steep (rms along one axis). Counted by the area each slope turns to the sun; what is thrown back by Fresnel's law.
        internal static Vector3 LetIn(float wide, float high, float steep, float k)
        {
            const int Along = 40, Across = 3; float all = 0, got = 0, side = 0, down = 0; steep = Mathf.Max(steep, 0.001f);
            for (int i = -Along; i <= Along; i++) for (int j = 0; j <= Across; j++)
            {
                float a = i * 3.5f / Along, b = j * 3f / Across, mx = a * steep, mz = b * steep, area = high + wide * mx; if (area <= 0) continue; // the light runs along x: a slope that falls away from the sun is turned from it
                float length = Mathf.Sqrt(1 + mx * mx + mz * mz), c = Mathf.Min(area / length, 1), inner = Mathf.Sqrt(1 - (1 - c * c) / (k * k)), s = (c - k * inner) / (c + k * inner), p = (k * c - inner) / (k * c + inner), through = 1 - (s * s + p * p) / 2;
                float share = area * Mathf.Exp(-(a * a + b * b) / 2) * (j == 0 ? 1 : 2), turn = (c / k - inner) / length; all += share; share *= through; got += share; side += share * (wide / k - turn * mx); down += share * (high / k - turn);
            }
            float n = Mathf.Sqrt(side * side + down * down); return new Vector3(side / n, down / n, got / all);
        }
        private void Sun(Vector3 eye, WaterMap map)
        {
            SunDir = new Vector4(0, -1, 0, Count); SunWet = new Vector4(0, -1, 0, 1); Water = SunColor = SunFade = Vector4.zero; ClearWater = 0;
            Night = Watch.Menu ? 0 : 1 - Mathf.Clamp01(Shader.GetGlobalFloat(ShaderPropertyID._UweLocalLightScalar));
            var biomes = WaterBiomeManager.main;
            var water = biomes != null ? biomes.GetComponent<WaterscapeVolume>() : null; // they sit on the same object
            if (water == null || water.sky == null || !biomes.GetSettings(eye, false, out var s) && s == null) return;
            // Biomes end in steps of 4 m, along jagged lines. Taking the water of just the one at the camera made the colour of everything jump, and
            // back again a few metres on. So it is blended by place, as in the fog, and follows over about a second.
            Vector3 loss = s.GetExtinctionAndScatteringCoefficients(); float clear = s.startDistance;
            if (map != null && map.At(eye, _here)) { loss = new Vector3(_here[0], _here[1], _here[2]); clear = _here[3]; }
            bool jump = _lastTime < 0 || Time.unscaledTime - _lastTime > 1 || (eye - _lastEye).sqrMagnitude > 20 * 20;
            float step = jump ? 1 : 1 - Mathf.Exp(-(Time.unscaledTime - _lastTime) / 0.8f);
            _lastTime = Time.unscaledTime; _lastEye = eye;
            Loss = Vector3.Lerp(Loss, loss, step); ClearHere = Mathf.Lerp(ClearHere, clear, step);
            ClearWater = ClearHere * Settings.WaterClear;
            // After sunset the game's lamp for the sun shines on from above, as moonlight, while its sun goes on below the horizon. It is dark for a while in between: Heavens sees to that for its own sky; the game's moonlight still holds much of the orange day until its sun is 8 degrees down.
            Vector3 d = water.sky.GetLightDirection(); float left = Heavens.Working ? 1 : d.y < 0 ? Mathf.SmoothStep(0, 1, -d.y / 0.08f) : Mathf.SmoothStep(0, 1, (d.y - 0.13f) / 0.07f); if (d.y >= 0) d = water.sky.GetRealLightDirection();
            Color c = water.sky.GetLightColor() * (Settings.Now(Settings.Sun, Night) * left);
            Vector3 fade = Loss * (water.sunAttenuation * Settings.SunDepth); loss = Loss * Settings.WaterLoss; // as in the game's own shader for sunlight
            Water = new Vector4(loss.x, loss.y, loss.z, water.colorCastDistanceFactor); CastDepth = water.colorCastDepthFactor;
            SunDir = new Vector4(d.x, d.y, d.z, Count); SunWet = Bent(d);
            SunColor = new Vector4(c.r, c.g, c.b, 0);
            // Doors in the Aurora switch the sea off for who walks in: its rooms reach below the sea's surface, but there is no water in them.
            bool sea = Player.main == null || Player.main.displaySurfaceWater;
            SunFade = new Vector4(fade.x, fade.y, fade.z, sea ? water.waterOffset : -100000);
        }
    }
}
