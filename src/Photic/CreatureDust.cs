using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Sand and dust that animals throw up. The game shows yellow pictures of smoke for it, the same on every ground, bare rock too. They are hidden here (their bubbles stay), and the silt of that place takes over: Silt.cs near the player, the simple clouds of KickedUp.cs further away.
    /// The game's effects go on running unseen, so they still say when a sand shark dives or a sea treader sets down a foot, and they are back at once when silt is switched off.
    /// Left alone: the lava lizard, which dives into molten rock where there is no sediment, and the Sea Emperor's one scene, whose clouds are larger than the water that is simulated.
    public static class CreatureDust
    {
        public enum Kind { Trail, DiveIn, ShootOut, Step, Stomp, Jump, Walk }
        private class Effect { public GameObject On; public readonly List<ParticleSystemRenderer> Dust = new List<ParticleSystemRenderer>(); public Kind What; public bool Hidden, Raised; public float Next; }
        private static readonly Dictionary<string, Kind> Names = new Dictionary<string, Kind> { ["xSandShark_DigIn"] = Kind.DiveIn, ["xSandShark_DigOut"] = Kind.ShootOut, ["xJumperJump"] = Kind.Jump, ["xJumperJumpTrail"] = Kind.Trail };
        private static readonly Dictionary<int, Kind?> _known = new Dictionary<int, Kind?>(); private static readonly List<Effect> _effects = new List<Effect>(); private static readonly List<ParticleSystemRenderer> _found = new List<ParticleSystemRenderer>(); private static Kind? _treads;
        /// Whether silt stands in for the game's dust now.
        internal static bool Ours => Silt.Works && Settings.SiltCreatures > 0;
        public static string State => $"{_effects.Count} dust effects of animals, {_effects.FindAll(e => e.Hidden).Count} hidden, {Raised} times silt thrown up instead"; public static int Raised;

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string name) => new HarmonyMethod(typeof(CreatureDust), name);
            h.Patch(AccessTools.Method(typeof(UWE.Utils), nameof(UWE.Utils.InstantiateWrap)), postfix: Mine(nameof(Made))); h.Patch(AccessTools.Method(typeof(VFXController), "SpawnFX"), postfix: Mine(nameof(Trailing)));
            // The treader's feet use the sand shark's effects.
            h.Patch(AccessTools.Method(typeof(SeaTreaderSounds), "OnStep"), prefix: Mine(nameof(Steps)), finalizer: Mine(nameof(Trod))); h.Patch(AccessTools.Method(typeof(SeaTreaderSounds), nameof(SeaTreaderSounds.OnStomp)), prefix: Mine(nameof(Stomps)), finalizer: Mine(nameof(Trod)));
            h.Patch(AccessTools.Method(typeof(Creature), nameof(Creature.OnEnable)), postfix: Mine(nameof(Appeared)));
        }
        private static void Steps() => _treads = Kind.Step; private static void Stomps() => _treads = Kind.Stomp; private static void Trod() => _treads = null;
        private static void Made(GameObject prefab, GameObject __result)
        {
            if (prefab == null || __result == null) return; int id = prefab.GetInstanceID(); if (!_known.TryGetValue(id, out var kind)) _known[id] = kind = Names.TryGetValue(prefab.name, out var k) ? k : (Kind?)null;
            if (kind != null) Add(__result, _treads != null && kind != Kind.Jump && kind != Kind.Trail ? _treads.Value : kind.Value);
        }
        private static void Trailing(VFXController __instance, int i) { var e = __instance.emitters[i]; if (e.fx != null && e.instanceGO != null && e.fx.name.StartsWith("xSandShark_") && __instance.GetComponentInParent<SandShark>() != null) Add(e.instanceGO, Kind.Trail); }
        private static void Appeared(Creature __instance) { if (__instance is Jumper) { var walks = __instance.GetComponent<JumperWalkOnGround>(); if (walks != null && walks.walkFX != null && !_effects.Exists(e => e.On == walks.walkFX)) Add(walks.walkFX, Kind.Walk); } }
        private static void Add(GameObject g, Kind kind)
        {
            var e = new Effect { On = g, What = kind }; g.GetComponentsInChildren(true, _found); foreach (var r in _found) { var m = r.sharedMaterial; if (m == null || !m.name.StartsWith("bubble")) e.Dust.Add(r); } _found.Clear();
            _effects.Add(e); if (Ours) Hide(e, true);
        }
        private static void Hide(Effect e, bool hide) { e.Hidden = hide; foreach (var r in e.Dust) if (r != null) r.forceRenderingOff = hide; }

        internal static void Tick()
        {
            bool ours = Ours; while (_struck.TryDequeue(out var hit)) if (ours) Cloud(hit.what, hit.on, hit.up, hit.share); if (Time.deltaTime > 0) { if (ours) Columns(); else { _columns.Clear(); _bursts.Clear(); } }
            for (int i = _effects.Count - 1; i >= 0; i--)
            {
                var e = _effects[i]; if (e.On == null) { _effects.RemoveAt(i); continue; } if (e.Hidden != ours) Hide(e, ours); if (!ours || Time.deltaTime <= 0) continue;
                if (e.What == Kind.Walk) { if (e.On.activeInHierarchy && Time.time >= e.Next) { e.Next = Time.time + 0.4f; Raise(e.What, e.On.transform.position); } }
                else if (e.What != Kind.Trail && !e.Raised) { e.Raised = true; Raise(e.What, e.On.transform.position); } // only now it is in its place
            }
        }
        /// An animal strikes the ground: a jolt of water, which loosens what lies there and whirls it about, and a cloud that is there at once. How much is up to the map of loose sediment: next to nothing from bare rock.
        public static void Raise(Kind what, Vector3 at)
        {
            float up, speed, size, loose, time; switch (what)
            {
                case Kind.ShootOut: up = 0.6f; speed = 8; size = 1.6f; loose = 1.5f; time = 0.3f; break;
                case Kind.DiveIn: up = 0.8f; speed = 6.5f; size = 1.4f; loose = 1.5f; time = 0.35f; break;
                case Kind.Stomp: up = 0.6f; speed = -8; size = 2.4f; loose = 2; time = 0.3f; break;
                case Kind.Step: up = 0.5f; speed = -6; size = 2; loose = 1.5f; time = 0.25f; break;
                case Kind.Jump: up = 0.3f; speed = 4; size = 0.7f; loose = 2; time = 0.2f; break;
                case Kind.Walk: up = 0.3f; speed = 1.6f; size = 0.6f; loose = 0.5f; time = 0.12f; break;
                default: return;
            }
            Vector3 on = at, n = Vector3.up; if (Physics.Raycast(at + Vector3.up * 2, Vector3.down, out var hit, 6, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore)) { on = hit.point; n = hit.normal; } else if (what == Kind.Walk) return; if (on.y > Ocean.GetOceanLevel() - 0.5f) return;
            Raised++; if (Silt.Takes(on)) Silt.Jolt(on + n * up, n * speed, size, loose * Settings.SiltCreatures, time); if (what == Kind.Walk) return;
            // The most that lies within two and a half metres: animals this large do not strike a single point.
            int left = 5, most = -1; object key = new object(); for (int i = 0; i < 5; i++) Sediment.Ask(on - Vector3.up * 0.3f + (i == 0 ? Vector3.zero : Quaternion.Euler(0, i * 90, 0) * Vector3.forward * 2.2f), (first, now) => { lock (key) { most = Mathf.Max(most, now); if (--left == 0) _struck.Enqueue((what, on, n, most < 0 ? 0.6f : Mathf.Clamp01(most / 40f))); } });
        }
        private static readonly System.Collections.Concurrent.ConcurrentQueue<(Kind what, Vector3 on, Vector3 up, float share)> _struck = new System.Collections.Concurrent.ConcurrentQueue<(Kind, Vector3, Vector3, float)>();
        private class Column { public Component Of; public Vector3 Was, From; public float Since, Share, Next; } private static readonly List<Column> _columns = new List<Column>();
        /// The last few strikes, for tests.
        public static string Last = "";
        private static void Cloud(Kind what, Vector3 on, Vector3 up, float share)
        {
            share *= Settings.SiltCreatures; bool near = Silt.Takes(on); Last = $"{what} at {on}, {share:0.00} of the most, {(near ? "moving water" : "simple clouds")}"; if (share < 0.03f) return;
            int puffs; float wide, much, rise, apart; switch (what)
            {
                case Kind.ShootOut: puffs = 1; wide = 1.3f; much = 2.2f; rise = 3; apart = 0; break;
                case Kind.DiveIn: puffs = 4; wide = 1.3f; much = 1.8f; rise = 4; apart = 1.5f; break;
                case Kind.Stomp: puffs = 5; wide = 1.2f; much = 1.6f; rise = 2; apart = 1.8f; break;
                case Kind.Step: puffs = 4; wide = 1; much = 1.4f; rise = 1.5f; apart = 1.4f; break;
                default: puffs = 1; wide = 0.6f; much = 1.4f; rise = 1.5f; apart = 0; break;
            }
            float reach = what == Kind.ShootOut ? 2.7f : what == Kind.DiveIn ? 3.2f : what == Kind.Stomp ? 4.8f : what == Kind.Step ? 3.6f : 1.4f; var burst = new Struck { On = on, Up = up, Reach = reach, Since = Time.time, Share = Mathf.Clamp01(share) }; if (_bursts.Count >= 5) _bursts.RemoveAt(0); _bursts.Add(burst);
            float turn = Random.value * 360; if (near) for (int i = 0; i < puffs; i++) Silt.Puff(on + up * wide * 0.5f + (i == 0 ? Vector3.zero : Quaternion.Euler(0, turn + i * 360f / (puffs - 1), 0) * Vector3.forward * apart), wide, much * share, up * rise);
            else for (int i = 0; i < puffs + 3; i++)
            {
                var side = Quaternion.Euler(0, turn + i * 137.5f, 0) * Vector3.forward * Mathf.Sqrt((i + 0.3f) / (puffs + 3)); float size = wide * Random.Range(0.75f, 1.25f);
                KickedUp.Add(on + up * size * 0.5f + side * (apart * 0.7f + wide * 0.6f), size, size * size * size * 2 * share, side * 1.2f + up * rise * Random.Range(0.3f, 1.1f), null, on - up * 0.5f, true);
            }
            if (what != Kind.ShootOut) return; Component shark = null; float best = 8 * 8; foreach (var m in KickedUp.Movers) if (m is SandShark) { float d = (m.transform.position - on).sqrMagnitude; if (d < best) { best = d; shark = m; } }
            burst.Of = shark; if (shark != null) { _columns.RemoveAll(c => c.Of == shark); _columns.Add(new Column { Of = shark, Was = shark.transform.position, From = on - up * 0.5f, Since = Time.time, Share = share }); }
        }
        // For about a second after a strike the silt there is as dense as sand thrown up, with billows and a crisp edge (Burst in volume.hlsl). Then it is silt like any other.
        private class Struck { public Vector3 On, Up; public Component Of; public float Reach, Since, Share; } private static readonly List<Struck> _bursts = new List<Struck>();
        internal static unsafe void Bursts(float* to)
        {
            _bursts.RemoveAll(b => Time.time - b.Since > 1.9f || b.Since > Time.time); int n = 0; foreach (var b in _bursts)
            {
                float age = Time.time - b.Since; var top = b.Of != null ? b.Of.transform.position : b.On + b.Up * (1 + age * 2); float* t = to + (1 + 3 * n++) * 12 + 9;
                t[0] = b.On.x; t[1] = b.On.y; t[2] = b.On.z; t[12] = top.x; t[13] = top.y; t[14] = top.z; t[24] = b.Reach * (1 + age * 0.6f) * (Silt.Takes(b.On) ? 1 : Mathf.Min(1, 0.45f + age * 1.4f)); /* beyond the moving water it has to grow by itself */ t[25] = b.Of != null ? 1.6f : t[24]; t[26] = b.Share * Mathf.Clamp01(1.9f - age) * Mathf.Min(1, Settings.SiltBillows);
            }
        }
        /// Sand that runs off a shark for three seconds after it has left the ground.
        private static void Columns()
        {
            for (int i = _columns.Count - 1; i >= 0; i--)
            {
                var c = _columns[i]; float age = Time.time - c.Since; if (c.Of == null || age > 3 || age < 0 || age > 0.6f && KickedUp.Of(c.Of).Buried) { _columns.RemoveAt(i); continue; } if (Time.time < c.Next) continue;
                var at = c.Of.transform.position; var way = at - c.Was; bool near = Silt.Takes(at); float step = near ? 1 / 15f : 0.22f; c.Next = Time.time + step; c.Was = at; if (at.y > Ocean.GetOceanLevel() - 1) continue; float share = c.Share * Mathf.Min(1, 1.5f - age / 2);
                if (near) Silt.Puff(at, 0.75f, 0.85f * share, Vector3.ClampMagnitude(way / step, 6) * 0.4f); else { float size = Random.Range(0.8f, 1.1f); KickedUp.Add(at, size, size * size * size * 1.8f * share, Vector3.ClampMagnitude(way / step, 6) * 0.15f, null, c.From, true); }
            }
        }
    }
}
