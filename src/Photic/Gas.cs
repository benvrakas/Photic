using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The yellow gas of Gasopods, of pods that the player throws and of gas torpedoes, as a cloud with a body that glows. It fills the space in which the game's gas hurts, for as long as it hurts: both are read from the pod, nothing about them is changed.
    /// The game's flat pictures of smoke are hidden meanwhile; they go on running and are back at once when this is switched off. They also stay in the air and inside bases, where our fog has no water to put a cloud in.
    /// The cloud is drawn by PuffAt in native/PhoticNative/volume.hlsl. Its light falls on everything around through the list of glowing spots (FishSchools.cs).
    public static class Gas
    {
        private class Pod { public Transform At; public Vector3 Place; public float Since, Reach, Life; public Renderer[] Shown; public bool Hidden, Left, Rides; public Cloud In; }
        private class Cloud { public Vector3 Middle; public float Wide, Thick, Since, Seed; public int Pods; }
        private static readonly List<Pod> _pods = new List<Pod>(); private static readonly List<Cloud> _clouds = new List<Cloud>();
        private static readonly Vector3 Tone = new Vector3(0.9f, 0.76f, 0.07f); // as the game tints its pictures
        private const float Thickest = 0.16f, Lingers = 1.2f, Glow = 0.35f, Farthest = 110; // light taken per metre in the middle; seconds in which the rest vanishes once it no longer hurts; light given off per unit of light taken, in units of surfaces; metres
        internal static bool Ours => Settings.GasOn.On && Settings.FogOn.On && _frame >= Time.frameCount - 5; private static int _frame = -10;
        public static float Widest { get { float most = 0; foreach (var c in _clouds) if (c.Thick > 0) most = Mathf.Max(most, c.Wide); return most; } }
        public static string State { get { string s = $"{_pods.Count} pods in {_clouds.Count} clouds"; var cam = Watch.Camera; foreach (var c in _clouds) { var v = cam != null ? cam.WorldToViewportPoint(c.Middle) : Vector3.zero; s += $"; {c.Wide:0.0} m wide, takes {c.Thick:0.000} per metre, at {100 * v.x:0} % from the left and {100 * v.y:0} % from below, {v.z:0} m away"; } return s; } }

        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(GasPod), "Detonate"), prefix: new HarmonyMethod(typeof(Gas), nameof(Before)), postfix: new HarmonyMethod(typeof(Gas), nameof(Burst)));
            h.Patch(AccessTools.Method(typeof(GasoPod), "DropGasPods"), prefix: new HarmonyMethod(typeof(Gas), nameof(Tail)), postfix: new HarmonyMethod(typeof(Gas), nameof(Tailed)));
        }
        private static readonly AccessTools.FieldRef<GasPod, GameObject> Effect = AccessTools.FieldRefAccess<GasPod, GameObject>("gasEffect"); private static readonly AccessTools.FieldRef<GasPod, bool> Done = AccessTools.FieldRefAccess<GasPod, bool>("detonated");
        private static void Before(GasPod __instance, out bool __state) => __state = Done(__instance);
        private static void Burst(GasPod __instance, bool __state) { if (!__state && Effect(__instance) != null) Add(Effect(__instance), __instance.transform, __instance.damageRadius * __instance.transform.lossyScale.x, __instance.smokeDuration); }
        // The puff that a Gasopod leaves behind as it drops its pods.
        private static void Tail(GasoPod __instance, out int __state) => __state = __instance.gasPodSpawn != null ? __instance.gasPodSpawn.childCount : 0;
        private static void Tailed(GasoPod __instance, int __state) { if (__instance.gasPodSpawn != null) for (int i = __state; i < __instance.gasPodSpawn.childCount; i++) Add(__instance.gasPodSpawn.GetChild(i).gameObject, null, 2.2f, 1.5f); }
        private static void Add(GameObject effect, Transform at, float reach, float life)
        {
            var p = new Pod { At = at, Rides = at != null, Place = effect.transform.position, Since = Time.time, Reach = reach, Life = life, Shown = effect.GetComponentsInChildren<Renderer>(true) }; p.Left = p.Place.y > Ocean.GetOceanLevel() + 0.25f * reach /* a torpedo bursts where it comes out of the sea: most of that cloud is in the water */ || Rooms.Holds(p.Place) || effect.GetComponentInParent<SubRoot>() != null;
            _pods.Add(p); if (p.Left) return;
            // Pods that burst side by side make one cloud, and stay with it: with a new sum of them in every picture its shape would jump.
            foreach (var c in _clouds) if ((c.Middle - p.Place).magnitude < 0.4f * reach && c.Wide < reach * 1.8f) { p.In = c; break; }
            if (p.In == null) _clouds.Add(p.In = new Cloud { Middle = p.Place, Since = Time.time, Seed = Random.value * 10 }); if (Ours) Hide(p, true);
        }
        private static void Hide(Pod p, bool hide) { p.Hidden = hide; foreach (var r in p.Shown) if (r != null) r.forceRenderingOff = hide; }

        internal static void Tick()
        {
            if (_pods.Count == 0) { _clouds.Clear(); return; } bool ours = Ours; foreach (var c in _clouds) { c.Pods = 0; c.Thick = 0; }
            for (int i = _pods.Count - 1; i >= 0; i--)
            {
                var p = _pods[i]; float age = Time.time - p.Since; if (age > p.Life + Lingers || age < 0) { if (p.Hidden) Hide(p, false); _pods.RemoveAt(i); continue; } if (p.At != null) p.Place = p.At.position; else if (p.Rides && age < p.Life) { p.Life = Mathf.Max(age, 0.01f); p.Rides = false; } /* taken away before its time: what is left thins out */ if (p.In == null) continue; if (p.Hidden != ours) Hide(p, ours); p.In.Pods++;
            }
            _clouds.RemoveAll(c => c.Pods == 0);
            foreach (var c in _clouds)
            {
                float all = 0, wide = 0; var middle = Vector3.zero; foreach (var p in _pods) if (p.In == c) { float k = Strength(p); all += k; middle += p.Place * k; } if (all < 1e-4f) continue; middle /= all;
                foreach (var p in _pods) if (p.In == c) { float age = Time.time - p.Since; wide = Mathf.Max(wide, p.Reach * (0.2f + 0.8f * (1 - Mathf.Exp(-age / 0.6f))) + (p.Place - middle).magnitude * Mathf.Min(1, Strength(p) * 3)); }
                bool first = c.Wide <= 0; c.Middle = first ? middle : Vector3.Lerp(middle, c.Middle, Mathf.Exp(-Time.deltaTime * 4)); c.Wide = first ? wide : Mathf.MoveTowards(c.Wide, wide, Time.deltaTime * 12); c.Thick = Thickest * (1 - Mathf.Exp(-0.9f * all));
            }
        }
        // It bursts out at once, thins to less than half while it hurts, and what is left is gone soon after.
        private static float Strength(Pod p) { float age = Time.time - p.Since; return (1 - Mathf.Exp(-age / 0.25f)) * Mathf.Lerp(1, 0.4f, age / p.Life) * Mathf.Clamp01(1 - (age - p.Life) / Lingers); }

        internal static unsafe void Fill(ref int n, float* to, Vector3 eye)
        {
            _frame = Time.frameCount; if (!Settings.GasOn.On || _clouds.Count == 0) return; if (_clouds.Count > Puffs.Most - n) _clouds.Sort((a, b) => (a.Middle - eye).sqrMagnitude.CompareTo((b.Middle - eye).sqrMagnitude));
            foreach (var c in _clouds) { if (n >= Puffs.Most) return; if (c.Thick <= 0 || (c.Middle - eye).sqrMagnitude > Farthest * Farthest) continue; Puffs.Put(to + 20 * n++, c.Middle, c.Wide, 0.85f, c.Thick, 0.75f, c.Seed, Vector3.zero, 0, 1, Tone, Glow * Settings.GasGlow, Time.time - c.Since, 0, false); }
        }
        /// Its light on everything around, from eight places inside the cloud.
        internal static unsafe void Light(FishSchools.Spot* to, int most, Vector3 eye, ref int count)
        {
            if (!Ours || Settings.GasGlow <= 0) return; foreach (var c in _clouds)
            {
                if (count >= most) return; if (c.Thick <= 0 || (c.Middle - eye).sqrMagnitude > Farthest * Farthest) continue; float r = c.Wide * 0.8f, area = 4 * Mathf.PI * r * r * 0.7f;
                // The colour it has on screen is the light it gives, so without the boost that glowing textures get.
                var o = new FishSchools.Spot { At = c.Middle, Size = r * 0.6f, Area = area, Light = Tone * (Glow * Settings.GasGlow * (1 - Mathf.Exp(-c.Thick * r * 1.4f)) * area / Settings.NormalGlow) }; var p = &o.P0;
                for (int k = 0; k < 8; k++) p[k] = new FishSchools.Point { At = c.Middle + new Vector3((k & 1) * 2 - 1, ((k >> 1 & 1) * 2 - 1) * 0.8f, (k >> 2) * 2 - 1) * (r * (0.26f + 0.02f * (k * 5 % 8))), Light = o.Light };
                to[count++] = o;
            }
        }
        internal static void PutBack() { foreach (var p in _pods) if (p.Hidden) Hide(p, false); _frame = -10; }
    }
}
