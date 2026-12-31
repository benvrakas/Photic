using System;
using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Smoke, steam, blood, ink and gas in the water. The game draws them as flat pictures that turn towards you. Here every such picture also gets a thin cloud in the fog on the card (native/PhoticNative/volume.hlsl),
    /// lit by the sun, headlights and whatever glows, and casting its haze over what lies behind. The pictures stay for the detail: the fog's cells are too coarse for wisps. The game's own particle systems still decide where they are and how they move.
    public static class Plumes
    {
        private class Taken { public ParticleSystem System; public ParticleSystemRenderer Renderer; public ParticleSystemCullingMode Culling; public Color Tint; }
        private struct Puff { public Vector3 At; public float Size, Thick, Seed, Seed2, Age, Weight; public Vector3 Tone; }
        private const float Far = 90;
        private static readonly Dictionary<int, Taken> _taken = new Dictionary<int, Taken>(); private static readonly HashSet<int> _left = new HashSet<int>(); private static readonly List<int> _gone = new List<int>();
        private static readonly List<Puff> _puffs = new List<Puff>(); private static ParticleSystem.Particle[] _read = new ParticleSystem.Particle[256]; private static float _nextLook;
        public static int Count => _puffs.Count; public static string State => $"{_puffs.Count} puffs from {_taken.Count} systems";

        private static bool IsSmoke(Material m)
        {
            if (!EffectLight.Uber(m)) return false; string n = m.name;
            if (!(n.StartsWith("smoke_loop_", StringComparison.Ordinal) || n.StartsWith("smoke_01", StringComparison.Ordinal) || n.StartsWith("smoke_impact_01", StringComparison.Ordinal) || n.StartsWith("ink_", StringComparison.Ordinal))) return false;
            foreach (var not in new[] { "BackgroundNoFog", "underFlood", "viewModel", "ClipFar", "sheet_add_ClipClose", "UnderWaterClipClose", "loop_04_sheet_add" }) if (n.IndexOf(not, StringComparison.OrdinalIgnoreCase) >= 0) return false; // far sky, flooded rooms, what the player holds, trails of swimmers
            return true;
        }
        private static bool Outside(Transform t) => t.GetComponentInParent<SubRoot>() == null && t.GetComponentInParent<EscapePod>() == null && t.GetComponentInParent<Player>() == null && !t.root.name.StartsWith("LifePod", StringComparison.Ordinal) && !t.root.name.StartsWith("Aurora", StringComparison.Ordinal);
        private static void Return(Taken t) { if (t.System != null) { var m = t.System.main; m.cullingMode = t.Culling; } }
        internal static void PutBack() { foreach (var t in _taken.Values) Return(t); _taken.Clear(); _left.Clear(); _puffs.Clear(); }

        /// For tests.
        public static bool Has(ParticleSystemRenderer r) => _taken.ContainsKey(r.GetInstanceID()); public static string Kind(Material m) => IsSmoke(m) ? "volume" : "";

        internal static void Tick(bool on, Vector3 eye)
        {
            _puffs.Clear(); if (!on || !Settings.Plumes.On) { if (_taken.Count > 0) PutBack(); return; } float sea = Ocean.GetOceanLevel();
            if (Time.unscaledTime >= _nextLook || Time.unscaledTime < _nextLook - 1)
            {
                _nextLook = Time.unscaledTime + 0.25f; if (_left.Count > 4000) _left.Clear();
                foreach (var r in Particles.All)
                {
                    if (r == null) continue; int id = r.GetInstanceID(); if (_taken.ContainsKey(id) || _left.Contains(id)) continue; var at = r.transform.position; if (at.y > sea || (at - eye).sqrMagnitude > Far * Far) continue;
                    var m = r.sharedMaterial; var s = r.GetComponent<ParticleSystem>(); if (s == null) { _left.Add(id); continue; } var main = s.main; float scale = Scale(s, main), big = Mathf.Max(main.startSize.constantMax, main.startSize.curveMultiplier) * scale;
                    // Small puffs would not fill one cell of the fog.
                    if (!IsSmoke(m) || r.renderMode == ParticleSystemRenderMode.Mesh || big < 0.7f || big > 30 || !Outside(r.transform)) { _left.Add(id); continue; }
                    var tint = Color.white; foreach (var p in new[] { "_Color", "_TintColor" }) if (m.HasProperty(p)) tint *= m.GetColor(p);
                    _taken[id] = new Taken { System = s, Renderer = r, Culling = main.cullingMode, Tint = tint }; if (main.cullingMode != ParticleSystemCullingMode.AlwaysSimulate) main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                }
            }
            _gone.Clear();
            foreach (var pair in _taken)
            {
                var t = pair.Value; if (t.System == null || t.Renderer == null || (t.System.transform.position - eye).sqrMagnitude > Far * Far * 1.3f) { Return(t); _gone.Add(pair.Key); continue; }
                if (!t.Renderer.enabled || t.Renderer.forceRenderingOff /* dust of animals that silt stands in for (CreatureDust.cs) */ || !t.Renderer.gameObject.activeInHierarchy) continue; int n = t.System.particleCount; if (n == 0) continue; if (_read.Length < n) _read = new ParticleSystem.Particle[n * 2]; n = t.System.GetParticles(_read);
                var main = t.System.main; var place = t.System.transform; bool world = main.simulationSpace == ParticleSystemSimulationSpace.World; if (main.simulationSpace == ParticleSystemSimulationSpace.Custom && main.customSimulationSpace != null) place = main.customSimulationSpace; float scale = Scale(t.System, main);
                for (int i = 0; i < n; i++)
                {
                    float size = _read[i].GetCurrentSize(t.System) * scale; if (size < 0.15f) continue; Color c = (Color)_read[i].GetCurrentColor(t.System) * t.Tint; float alpha = Mathf.Clamp01(c.a) * 0.3f; if (alpha < 0.01f) continue; var at = world ? _read[i].position : place.TransformPoint(_read[i].position); if (at.y > sea) continue;
                    float thick = -Mathf.Log(1 - Mathf.Min(alpha, 0.93f)) / (size * 0.55f), most = Mathf.Max(c.r, Mathf.Max(c.g, Mathf.Max(c.b, 1))); uint s = _read[i].randomSeed;
                    _puffs.Add(new Puff { At = at, Size = size * 0.5f, Thick = Mathf.Min(6, thick), Tone = new Vector3(c.r, c.g, c.b) * (0.85f / most), Seed = (s & 1023) / 1023f, Seed2 = (s >> 10 & 1023) / 1023f, Age = _read[i].startLifetime - _read[i].remainingLifetime, Weight = alpha * size / Mathf.Max(3, Vector3.Distance(at, eye)) });
                }
            }
            foreach (int id in _gone) _taken.Remove(id);
        }
        private static float Scale(ParticleSystem s, ParticleSystem.MainModule main) => main.scalingMode == ParticleSystemScalingMode.Hierarchy ? s.transform.lossyScale.x : main.scalingMode == ParticleSystemScalingMode.Local ? s.transform.localScale.x : 1;

        /// Adds them behind the n clouds of dust already in the list.
        internal static unsafe int Fill(float* to, int n)
        {
            if (_puffs.Count > KickedUp.Most - n) _puffs.Sort((a, b) => b.Weight.CompareTo(a.Weight)); // what fills most of the picture first
            for (int i = 0; i < _puffs.Count && n < KickedUp.Most; i++) { var p = _puffs[i]; KickedUp.Put(to + n++ * 12, p.At, p.Size, p.Thick, p.Seed, p.Seed2, p.Age, p.Tone); }
            return n;
        }
    }
}
