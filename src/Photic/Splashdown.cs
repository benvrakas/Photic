using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// A Seamoth or Prawn Suit that falls back into the sea throws up water. The game has nothing there but the sound. It does own a splash for vehicles, for the moment a new one drops from the vehicle bay; that one is started here, as large as the fall is hard,
    /// and leaning the way the vehicle flies. How it looks is up to Flat.cs, as with every other splash. Rings in our sea come from the hull itself, foam from the water that falls back (Wakes.Rain).
    public static class Splashdown
    {
        private class Fall { public Vector3 Lo, Hi, Was, Go; public bool Known, Out; public int Asked = -100, Since; }
        private static readonly Dictionary<Vehicle, Fall> _falls = new Dictionary<Vehicle, Fall>();
        private const int Slot = 31; private static Fall _asks; // of Sea.Ask: how high the wave stands below the one that is in the air
        private const float Slowest = 2.5f; // metres per second: a fall of 30 cm. Slower ones only rock the water
        /// For tests: how many there were, and the last one in words.
        public static int Count; public static string Last = "none"; public static GameObject Latest;

        internal static void Install(Harmony h) => h.Patch(AccessTools.Method(typeof(Vehicle), "Update"), postfix: new HarmonyMethod(typeof(Splashdown), nameof(Watch)));
        private static readonly Vector3[] _corners = new Vector3[8];
        private static void Watch(Vehicle __instance)
        {
            var v = __instance; var forces = v.worldForces; var body = v.useRigidbody; float dt = Time.deltaTime; if (dt <= 0) return;
            if (!Settings.SplashOn.On || forces == null || body == null || v.docked || v.precursorOutOfWater) { _falls.Remove(v); return; }
            if (!_falls.TryGetValue(v, out var f)) { if (_falls.Count > 60) _falls.Clear(); if (!Wakes.Box(body, out var lo, out var hi)) return; _falls[v] = f = new Fall { Lo = lo, Hi = hi }; }
            var t = v.transform; Vector3 at = t.position, step = at - f.Was; f.Was = at; if (!f.Known || step.sqrMagnitude > 25) { f.Known = true; f.Out = false; f.Go = Vector3.zero; return; } // just seen for the first time, or put somewhere else
            float low = float.MaxValue; for (int i = 0; i < 8; i++) { _corners[i] = t.TransformPoint(new Vector3((i & 1) == 0 ? f.Lo.x : f.Hi.x, (i & 2) == 0 ? f.Lo.y : f.Hi.y, (i & 4) == 0 ? f.Lo.z : f.Hi.z)); low = Mathf.Min(low, _corners[i].y); }
            // The part of the hull that touches first: the nose in a jump, the whole belly in a flat fall.
            Vector3 first = Vector3.zero; float all = 0; foreach (var c in _corners) { float w = Mathf.Clamp01(1 - (c.y - low) / 0.6f); first += c * w; all += w; } first /= all;
            // The water level the vehicle itself knows gets used to the waves within a second; a fall is over sooner. So the wave below it is asked for while it is in the air.
            float water = forces.waterDepth; if ((low > water || f.Out) && (_asks == f || _asks == null || Time.frameCount - _asks.Asked > 2))
            {
                if (_asks != f || Time.frameCount - f.Asked > 2) f.Since = Time.frameCount; _asks = f; f.Asked = Time.frameCount; Sea.Ask(Slot, first, 1);
            }
            if (_asks == f && Time.frameCount - f.Asked < 3 && Time.frameCount - f.Since >= 12 && Sea.Told(Slot, out var wave)) water = Ocean.GetOceanLevel() + wave.x;
            // Only what has left the water altogether can fall into it. A hull that rocks on the waves always keeps its keel in.
            float over = low - water; if (over > 0) { f.Go = step / dt; if (over > 0.1f) f.Out = true; return; }
            if (!f.Out) return; f.Out = false; if (-f.Go.y >= Slowest && Photic.Watch.Camera != null && (at - Photic.Watch.Camera.transform.position).sqrMagnitude < 250 * 250) Throw(v, f, new Vector3(first.x, water, first.z));
        }
        private static void Throw(Vehicle v, Fall f, Vector3 at)
        {
            var bay = v.GetComponent<VFXConstructing>(); if (bay == null || bay.surfaceSplashFX == null || bay.enabled && bay.constructed < 100) return; // new from the vehicle bay: the game splashes itself
            var theirs = bay.surfaceSplashFX.GetComponentInChildren<VFXSplash>(true); if (theirs == null || theirs.particlesPrefab == null) return;
            // The more of the hull hits the water at once, the more is thrown up: flat on its belly, a Seamoth pushes away nearly twice as much as with the nose first.
            Vector3 way = v.transform.InverseTransformDirection(f.Go.normalized), size = Vector3.Scale(f.Hi - f.Lo, v.transform.lossyScale); float area = Mathf.Abs(way.x) * size.y * size.z + Mathf.Abs(way.y) * size.x * size.z + Mathf.Abs(way.z) * size.x * size.y;
            area = Mathf.Max(area, Mathf.Pow(size.x * size.y * size.z, 2 / 3f)); // a tall Prawn Suit comes down on its feet, but the bulk above them follows
            float much = Mathf.Clamp(Mathf.Sqrt(area) / 2.2f * Mathf.Pow(new Vector2(f.Go.y, new Vector2(f.Go.x, f.Go.z).magnitude * 0.5f).magnitude / 8, 0.8f), 0.3f, 2); var along = Vector3.ClampMagnitude(new Vector3(f.Go.x, 0, f.Go.z) * 0.05f, 0.5f);
            var g = Object.Instantiate(theirs.particlesPrefab, at, Quaternion.FromToRotation(Vector3.up, Vector3.up + along) * theirs.particlesPrefab.transform.rotation);
            g.SetActive(true); g.transform.localScale *= much; foreach (var s in g.GetComponentsInChildren<ParticleSystem>(true)) { var main = s.main; main.scalingMode = ParticleSystemScalingMode.Hierarchy; var on = s.velocityOverLifetime; if (on.enabled) continue; float share = s.name.StartsWith("xUnderwater", System.StringComparison.Ordinal) ? 0.12f : 0.3f; on.enabled = true; on.space = ParticleSystemSimulationSpace.World; on.x = f.Go.x * share; on.y = 0; on.z = f.Go.z * share; } // thrown up in a jump, water flies on with the vehicle
            Flat.Look(g); Wakes.Rain(at, 1.6f * much, new Vector2(f.Go.x, f.Go.z) * 0.3f); var first = g.GetComponent<ParticleSystem>(); if (first != null) first.Play(true); Object.Destroy(g, 8); Latest = g; Count++; Last = $"{v.name} at {f.Go.ToString("0.0")} m/s, {area:0.0} square metres ahead: size {much:0.00}, at the water {at.y:0.00} m high, {Vector3.ProjectOnPlane(at - v.transform.position, Vector3.up).magnitude:0.0} m from the middle";
        }
    }
}
