using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The creatures near the camera that have eyes or scales of their own in EyeShine.cs and Glitter.cs. Known by the names of their materials, which young and old of a kind share.
    internal static class Wildlife
    {
        internal class One { public GameObject It; public SkinnedMeshRenderer[] Skins; public EyeShine.Kind Eyes; public Transform[] Bones; public Glitter.Kind Scales; public Material Coat; public float NextTry; }
        private const float Reach = 120, LookEvery = 0.25f;
        private static readonly List<One> _all = new List<One>(); private static readonly HashSet<int> _known = new HashSet<int>(); private static float _nextLook;
        /// Those within reach, looked up a few times a second.
        internal static readonly List<One> Near = new List<One>();

        internal static void Install(Harmony h) => h.Patch(AccessTools.Method(typeof(Creature), nameof(Creature.OnEnable)), postfix: new HarmonyMethod(typeof(Wildlife), nameof(Here)));
        private static void Here(Creature __instance) { if (_known.Add(__instance.gameObject.GetInstanceID())) _all.Add(new One { It = __instance.gameObject }); }

        internal static void Tick(Vector3 eye)
        {
            if (Time.unscaledTime < _nextLook && Time.unscaledTime > _nextLook - 1) return; _nextLook = Time.unscaledTime + LookEvery; Near.Clear();
            for (int i = _all.Count - 1; i >= 0; i--)
            {
                var o = _all[i]; if (o.It == null) { Drop(i); continue; }
                if (!o.It.activeInHierarchy || (o.It.transform.position - eye).sqrMagnitude > Reach * Reach) { Undress(o); continue; }
                if (o.Skins == null && !Meet(o)) { _all[i] = _all[_all.Count - 1]; _all.RemoveAt(_all.Count - 1); continue; } // of no use, and stays known
                Near.Add(o);
            }
        }
        private static void Undress(One o) { if (o.Coat != null) UnityEngine.Object.Destroy(o.Coat); o.Coat = null; }
        private static void Drop(int i) { Undress(_all[i]); _all[i] = _all[_all.Count - 1]; _all.RemoveAt(_all.Count - 1); if (_all.Count == 0) _known.Clear(); }
        private static bool Meet(One o)
        {
            o.Skins = o.It.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var s in o.Skins) foreach (var m in s.sharedMaterials)
            {
                if (m == null) continue; string name = Plain(m); if (o.Eyes == null) o.Eyes = Array.Find(EyeShine.Kinds, k => k.Material == name); if (o.Scales == null) o.Scales = Array.Find(Glitter.Kinds, k => k.Material == name);
            }
            return o.Eyes != null || o.Scales != null;
        }
        internal static string Plain(Material m) { string n = m.name; int at = n.IndexOf(" (Instance)", StringComparison.Ordinal); return at < 0 ? n : n.Substring(0, at); }
        /// The bones its eyes hang on. Some skeletons are hidden until HiddenBones.cs lays them open close to the player, so this may take a few tries.
        internal static bool Seeing(One o)
        {
            if (o.Bones != null) { foreach (var b in o.Bones) if (b == null) { o.Bones = null; return false; } return true; }
            if (Time.unscaledTime < o.NextTry) return false; o.NextTry = Time.unscaledTime + 1; var found = new Transform[o.Eyes.Eyes.Length]; int n = 0;
            foreach (var s in o.Skins) { if (s == null || n == found.Length) continue; foreach (var b in s.bones) if (b != null) for (int i = 0; i < found.Length; i++) if (found[i] == null && b.name == o.Eyes.Eyes[i].Bone) { found[i] = b; n++; } }
            if (n < found.Length) return false; o.Bones = found; return true;
        }
    }
}
