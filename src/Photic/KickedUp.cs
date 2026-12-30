using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Dust from the seabed, kicked up by whatever moves fast close above it. Each cloud is one entry in a short list; the fog on the card (native/PhoticNative/volume.hlsl) adds them
    /// to the water, so headlights, the sun, shadows and glowing things light them without any more work. The simulated silt in docs/volumetrics-plan.md is to take over one day.
    public static class KickedUp
    {
        public const int Most = 128; // half of them for dust, the rest for Plumes.cs; also in volume.hlsl and plugin.cpp
        private class Cloud { public Vector3 At, Speed; public float Size, Grow, Mass, Age, Seed, Seed2; public object By; public Vector3 Tone; }
        private static readonly List<Cloud> _clouds = new List<Cloud>(); private static float _looked; private static Vector3 _playerWas; private static bool _known;
        private static readonly RaycastHit[] _hits = new RaycastHit[8]; private static readonly List<Component> _movers = new List<Component>(); private static float _listed = -10;
        private static readonly Dictionary<Component, Vector3> _was = new Dictionary<Component, Vector3>();
        public static int Count => _clouds.Count; public static int Own { get { int n = 0; foreach (var c in _clouds) if (c.By == null) n++; return n; } } // without a mover: from tests, landings and steps
        public static string State => $"{_clouds.Count} dust clouds" + (_clouds.Count > 0 ? $", newest {_clouds[_clouds.Count - 1].Size:0.0} m wide, thickest takes {_clouds.ConvertAll(Thick).ToArray().Max():0.00} per metre" : "");

        /// For tests: up to 63 places at which to measure the silt, and what was found there a few frames later (light taken per metre; below 0: inside rock).
        public static bool Endless; // the ground never runs out of dust: to measure what emptying and refilling costs
        public static Vector3[] Probe; public static float Probed(int i) => EffectLight.SiltAt(i); public static Vector3 ProbedLight(int i) => EffectLight.LightHere(i); public static string Moving => Silt.State;

        // Everything that can stir up dust says so itself when it appears. Looking through the whole world for it took many milliseconds at once.
        private static readonly HashSet<Component> _alive = new HashSet<Component>();
        private static void Here(Component __instance) => _alive.Add(__instance);
        private static void Gone(Component __instance) { _alive.Remove(__instance); _bodies.Remove(__instance); }
        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(Creature), nameof(Creature.OnEnable)), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Here))); h.Patch(AccessTools.Method(typeof(Creature), nameof(Creature.OnDisable)), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Gone)));
            h.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.Awake)), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Here))); h.Patch(AccessTools.Method(typeof(SubControl), "Start"), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Here)));
            h.Patch(AccessTools.Method(typeof(Exosuit), "OnLand"), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Landed)));
            h.Patch(AccessTools.Method(typeof(SeaTreaderSounds), "OnStep"), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Stepped))); // TRIAL(T-95): goes when it is proven
            h.Patch(AccessTools.Method(typeof(VFXSurfaceTypeManager), "Play", new[] { typeof(VFXSurfaceTypes), typeof(VFXEventTypes), typeof(Vector3), typeof(Quaternion), typeof(Transform) }), postfix: new HarmonyMethod(typeof(KickedUp), nameof(Struck)));
        }
        private static void Landed(Exosuit __instance) => From(__instance.transform.position + Vector3.up, 4, 5, 1.6f, Vector3.zero, null);
        private static void Stepped(Transform legTr) { if (CreatureDust.Before && legTr != null) From(legTr.position + Vector3.up * 2, 6, 7, 2.2f, Vector3.zero, null); }
        // Everything that hits the ground and shows sparks or splinters: drill, knife, propulsion cannon.
        private static void Struck(VFXSurfaceTypes surfaceType, Vector3 position) { float loose = Loose(surfaceType); if (loose > 0.3f && position.y < Ocean.GetOceanLevel() - 0.5f) Add(position, 0.4f, 0.25f * loose, Vector3.up * 0.2f, typeof(VFXSurfaceTypeManager), position - Vector3.up * 0.5f); }

        /// An animal: how long it is, and how it moves. Rough: 0 glides, 1 darts and thrashes. It is measured, so that no list of kinds is needed.
        public sealed class Body
        {
            public float Long, Rough, High = 99, Jerk; public Vector3 Way, Was; public Rigidbody Rb; public SandShark Digs; public bool Known, School; public float Looked;
            public bool Buried => Digs != null && Digs.onGroundTracker != null && Digs.onGroundTracker.onSurface;
            /// How much of its speed the water around it takes on, how much that loosens the ground, and how wide it reaches.
            public float Push => Mathf.Lerp(0.3f + 0.4f * Big, 1, Rough); public float Loosens => Settings.SiltCreatures * Mathf.Lerp(0.2f, 1, Rough) * Mathf.Lerp(0.25f, 1, Mathf.InverseLerp(Small, 3.2f, Long)); public float Wide => Mathf.Clamp(Long * 0.3f, 0.7f, 5); private float Big => Mathf.InverseLerp(3, 12, Long);
        }
        internal const float Small = 1.4f; // metres; whatever is shorter raises nothing
        private static readonly Dictionary<Component, Body> _bodies = new Dictionary<Component, Body>(); private static readonly List<Collider> _parts = new List<Collider>();
        public static Body Of(Component c)
        {
            if (_bodies.TryGetValue(c, out var b)) { if (b.School || b.Long > 0) return b; } else { b = new Body { Rb = c.GetComponent<Rigidbody>(), Digs = c as SandShark }; _bodies[c] = b; } // far away its parts are asleep: asked again later
            if (c.GetComponent<School>() != null || c.GetComponentInChildren<VFXSchoolFish>(true) != null) { b.School = true; return b; }
            c.GetComponentsInChildren(false, _parts); bool any = false; var all = new Bounds(); foreach (var p in _parts) { if (p.isTrigger || !p.enabled) continue; if (any) all.Encapsulate(p.bounds); else { all = p.bounds; any = true; } } _parts.Clear();
            b.Long = any ? all.size.magnitude : 0; return b; // the diagonal of the box around a long body is its length, however it lies
        }
        private static void Watched(Component m, Body b, float step)
        {
            var now = m.transform.position; var v = b.Rb != null && !b.Rb.isKinematic ? b.Rb.velocity : (now - b.Was) / step; b.Was = now; if (!b.Known || v.sqrMagnitude > 60 * 60) { b.Known = true; b.Way = Vector3.zero; return; }
            // How far the speed is from what it was over the last half second. Turning in a wide curve hardly counts, a dash does.
            float jerk = (v - b.Way).magnitude / 0.4f / (1.5f + b.Way.magnitude * 0.5f); b.Way = Vector3.Lerp(v, b.Way, Mathf.Exp(-step / 0.4f)); b.Jerk = Mathf.Lerp(jerk, b.Jerk, Mathf.Exp(-step / (jerk > b.Jerk ? 0.4f : 3))); b.Rough = b.Buried ? 1 : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.8f, 3, b.Jerk));
            if (Time.time - b.Looked > 0.4f || Time.time < b.Looked) { b.Looked = Time.time; b.High = Physics.Raycast(now + Vector3.up, Vector3.down, out var hit, 21, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore) ? hit.distance - 1 : 99; }
        }
        /// What may stir up dust: vehicles, ships and all but the small creatures around the player.
        public static IReadOnlyList<Component> Movers => _movers;
        /// How much dust lies on a kind of ground.
        private static float Loose(VFXSurfaceTypes t)
        {
            switch (t) { case VFXSurfaceTypes.sand: return 1; case VFXSurfaceTypes.organic: return 0.5f; case VFXSurfaceTypes.vegetation: return 0.4f; case VFXSurfaceTypes.none: case VFXSurfaceTypes.fallback: return 0.5f; case VFXSurfaceTypes.rock: return 0.15f; case VFXSurfaceTypes.coral: return 0.1f; default: return 0; }
        }
        /// Looks for the seabed below and raises dust there; less the further away it is. Only terrain gives dust.
        public static bool From(Vector3 at, float reach, float mass, float size, Vector3 along, object by)
        {
            int n = Physics.RaycastNonAlloc(at, Vector3.down, _hits, reach, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore);
            // Nothing below: past the edge of a cliff the ground is beside it. Down from a little above, on the four sides.
            for (int k = 0; k < 4 && n == 0; k++) { var out1 = Quaternion.Euler(0, k * 90 + 45, 0) * Vector3.forward * size * 1.5f; if (!Physics.Raycast(at, out1, out1.magnitude, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore)) n = Physics.RaycastNonAlloc(at + out1, Vector3.down, _hits, reach * 0.6f, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore); }
            if (n == 0) return false; var hit = _hits[0]; for (int i = 1; i < n; i++) if (_hits[i].distance < hit.distance) hit = _hits[i];
            if (hit.point.y > Ocean.GetOceanLevel() - 0.5f) return false;
            float loose = Loose(Utils.GetTerrainSurfaceType(hit.point, hit.normal)), near = 1 - hit.distance / reach; mass *= loose * near * near; if (mass < 0.1f) return false; // nobody would see it
            Add(hit.point + hit.normal * size * 0.4f, size, mass, along * 0.25f + hit.normal * 0.35f, by, hit.point - hit.normal * 0.5f); return true;
        }
        /// mass: light taken per metre times cubic metres, so a cloud thins out while it grows. from: a place in the ground whose colour it has.
        public static void Add(Vector3 at, float size, float mass, Vector3 speed, object by, Vector3? from = null)
        {
            if (Settings.Kick <= 0) return;
            if (Silt.Takes(at)) { if (!(by is Component)) Silt.Throw(at, size, mass, speed); return; } // the moving water there does it better: Silt.cs
            // One thing's trail is a chain of clouds, not a hundred on the same spot.
            if (by != null) for (int i = _clouds.Count - 1; i >= 0 && i > _clouds.Count - 12; i--)
            {
                var c = _clouds[i]; if (!ReferenceEquals(c.By, by) || c.Age > 4 || (c.At - at).sqrMagnitude > c.Size * c.Size * 0.3f) continue;
                c.Mass += mass; c.At = Vector3.Lerp(c.At, at, 0.1f); return;
            }
            if (_clouds.Count >= Most / 2) { int thin = 0; float least = float.MaxValue; for (int i = 0; i < _clouds.Count; i++) { float k = Thick(_clouds[i]) * _clouds[i].Size; if (k < least) { least = k; thin = i; } } _clouds.RemoveAt(thin); }
            _clouds.Add(new Cloud { At = at, Size = size, Grow = size * 0.35f, Mass = mass, Speed = speed, Tone = from != null ? Sediment.DustAt(from.Value) : Sediment.Sand, Seed = Random.value, Seed2 = Random.value, By = by });
        }
        private static float Thick(Cloud c)
        {
            float life = Mathf.Max(1, Settings.KickTime), fade = Mathf.Clamp01(c.Age / 0.5f) * Mathf.Clamp01(1 - c.Age / life); return Mathf.Min(4, c.Mass / (c.Size * c.Size * c.Size * 0.35f)) * fade * Mathf.Sqrt(fade) * Settings.Kick;
        }
        internal static unsafe int Fill(float* to)
        {
            int n = 0; foreach (var c in _clouds)
            {
                float thick = Thick(c); if (thick < 0.002f) continue;
                Put(to + n * 12, c.At, c.Size, thick, c.Seed, c.Seed2, c.Age, c.Tone); if (++n == Most) return n;
            }
            return Plumes.Fill(to, n);
        }
        internal static unsafe void Put(float* to, Vector3 at, float size, float thick, float seed, float seed2, float age, Vector3 tone)
        {
            to[0] = at.x; to[1] = at.y; to[2] = at.z; to[3] = size; to[4] = thick; to[5] = seed; to[6] = seed2; to[7] = age; to[8] = tone.x; to[9] = tone.y; to[10] = tone.z; to[11] = 0;
        }

        internal static void Tick()
        {
            CreatureDust.Tick(); float dt = Time.deltaTime; if (dt <= 0) return; if (Settings.Kick <= 0) { _clouds.Clear(); return; }
            for (int i = _clouds.Count - 1; i >= 0; i--)
            {
                var c = _clouds[i]; c.Age += dt; if (c.Age > Settings.KickTime) { _clouds.RemoveAt(i); continue; }
                c.At += c.Speed * dt; c.Speed *= Mathf.Exp(-dt * 0.8f); c.At.y -= 0.02f * dt; c.Size += c.Grow * dt; c.Grow *= Mathf.Exp(-dt * 0.35f);
            }
            if (Time.time - _looked < 0.1f && Time.time >= _looked) return; float step = Mathf.Clamp(Time.time - _looked, 0.02f, 0.5f); _looked = Time.time; var p = Player.main; if (p == null || Watch.Camera == null) return;
            // The player. Slow, careful swimming stirs up nothing.
            var at = p.transform.position; float fast = (at - _playerWas).magnitude / step; var way = (at - _playerWas) / step; bool jumped = !_known || fast > 40; _playerWas = at; _known = true;
            if (!jumped && p.GetVehicle() == null && !p.IsInside() && p.IsUnderwaterForSwimming() && fast > 3) From(at, 2.5f, Mathf.Pow((fast - 3) / 4, 1.5f) * 1.4f * step * 10, 0.7f, way * 0.3f, p);
            // Vehicles and big creatures around.
            var eye = Watch.Camera.transform.position;
            if (Time.time - _listed > 2 || Time.time < _listed)
            {
                _listed = Time.time; _movers.Clear(); _alive.RemoveWhere(c => c == null);
                foreach (var c in _alive) if (!c.gameObject.activeInHierarchy) continue; else if (!(c is Creature)) _movers.Add(c); else if ((c.transform.position - eye).sqrMagnitude < (c is SandShark ? 100 * 100 : 60 * 60) && Settings.SiltCreatures > 0 && Of(c).Long >= Small) _movers.Add(c);
                if (_was.Count > 200) _was.Clear();
            }
            foreach (var m in _movers)
            {
                if (m == null) continue; var now = m.transform.position; Body body = null; if (m is Creature) Watched(m, body = Of(m), step); bool seen = _was.TryGetValue(m, out var was); _was[m] = now; if (!seen || (now - eye).sqrMagnitude > 100 * 100) continue; var v = (now - was) / step; float speed = v.magnitude; if (speed < 1.5f || speed > 60) continue;
                if (m is SubControl) From(now, 16, speed * 5 * step * 10, 4, v * 0.3f, m);
                else if (m is Exosuit) From(now + Vector3.up, 6, speed * 0.5f * step * 10, 1.4f, v * 0.3f, m);
                else if (m is Vehicle) From(now, 5, Mathf.Pow(speed / 6, 1.5f) * 3.5f * step * 10, 1.4f, v * 0.3f, m);
                else if (body != null && body.High < 5 && (!body.Buried || CreatureDust.Ours || CreatureDust.Before) /* otherwise the game shows its trail */) { float push = speed * body.Push - 0.7f; if (push > 0) From(body.Buried ? now + Vector3.up : now, 5, push * 0.35f * body.Loosens * step * 10, Mathf.Clamp(body.Wide, 1, 4), v * 0.3f, m); }
            }
        }
    }
}
