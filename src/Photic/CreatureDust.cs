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
        // TRIAL(T-95): the old way, for the test: both dusts at once, and steps as one puff.
        public static bool Before;
        /// Whether silt stands in for the game's dust now.
        internal static bool Ours => !Before && Silt.Works && Settings.SiltCreatures > 0;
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
            bool ours = Ours; for (int i = _effects.Count - 1; i >= 0; i--)
            {
                var e = _effects[i]; if (e.On == null) { _effects.RemoveAt(i); continue; } if (e.Hidden != ours) Hide(e, ours); if (!ours || Time.deltaTime <= 0) continue;
                if (e.What == Kind.Walk) { if (e.On.activeInHierarchy && Time.time >= e.Next) { e.Next = Time.time + 0.4f; Raise(e.What, e.On.transform.position); } }
                else if (e.What != Kind.Trail && !e.Raised) { e.Raised = true; Raise(e.What, e.On.transform.position); } // only now it is in its place
            }
        }
        /// A jolt of water at the ground, for a moment. It loosens what lies there: a cloud from a pocket of silt, next to nothing from bare rock.
        public static void Raise(Kind what, Vector3 at)
        {
            float up, speed, size, loose, time, mass, wide; switch (what)
            {
                case Kind.ShootOut: up = 0.6f; speed = 8; size = 1.6f; loose = 1.5f; time = 0.3f; mass = 8; wide = 2.2f; break;
                case Kind.DiveIn: up = 0.5f; speed = -5; size = 1.6f; loose = 1.5f; time = 0.3f; mass = 5; wide = 2; break;
                case Kind.Stomp: up = 0.6f; speed = -8; size = 2.4f; loose = 2; time = 0.3f; mass = 10; wide = 2.6f; break;
                case Kind.Step: up = 0.5f; speed = -6; size = 2; loose = 1.5f; time = 0.25f; mass = 7; wide = 2.2f; break;
                case Kind.Jump: up = 0.3f; speed = 4; size = 0.7f; loose = 2; time = 0.2f; mass = 0.8f; wide = 0.8f; break;
                case Kind.Walk: up = 0.3f; speed = 1.6f; size = 0.6f; loose = 1; time = 0.12f; mass = 0.15f; wide = 0.5f; break;
                default: return;
            }
            if (!Physics.Raycast(at + Vector3.up * 2, Vector3.down, out var hit, 6, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore) || hit.point.y > Ocean.GetOceanLevel() - 0.5f) return;
            Raised++; loose *= Settings.SiltCreatures; if (Silt.Takes(hit.point)) Silt.Jolt(hit.point + hit.normal * up, hit.normal * speed, size, loose, time); else KickedUp.From(hit.point + Vector3.up * 0.5f, 5, mass * Settings.SiltCreatures, wide, Vector3.zero, null);
        }
    }
}
