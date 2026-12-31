using System;
using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// The great columns of smoke above the water: over the burning Aurora, after its explosion, over any large fire. The game draws them as flat puffs of up to 200 m. EffectLight.cs lights each puff;
    /// here the column also shades itself. From where its puffs are, the card works out in a coarse box how much sun, sky and firelight get to each place, and what lies in front as seen from the eye.
    public static class SmokeShade
    {
        private const int Side = 48, Layers = 8, Most = 192; private const float Least = 12, Far = 4000; // cells; layers of them worked out in one frame; puffs; metres
        private static ComputeShader _s; private static readonly RenderTexture[] _box = new RenderTexture[2]; private static int _now, _layer = -1, _count; private static Vector3 _low, _cell;
        private static readonly Vector4[] _puffs = new Vector4[Most], _thick = new Vector4[Most]; private static ParticleSystem.Particle[] _read = new ParticleSystem.Particle[128]; private static Vector4 _shownLow; private static Vector4 _shownSize = Vector4.one;
        private static readonly List<(Vector4 at, float thick)> _found = new List<(Vector4, float)>();
        public static string State => $"{_count} puffs in a box of {_cell * Side}";
        private static readonly int Grid = Shader.PropertyToID("_SmokeGrid"), Low = Shader.PropertyToID("_SmokeLow"), Size = Shader.PropertyToID("_SmokeSize");

        /// Before anything is drawn with it: an empty slot crashes the driver. Low.w: 1 = there is a column.
        internal static void Tick(Vector3 eye, Vector3 toSun, Vector4[] fires)
        {
            if (_s == null)
            {
                _s = Plugin.Shader<ComputeShader>("SmokeShade.compute");
                for (int i = 0; i < 2; i++) { _box[i] = new RenderTexture(Side, Side, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { dimension = UnityEngine.Rendering.TextureDimension.Tex3D, volumeDepth = Side, enableRandomWrite = true, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "Photic smoke" }; _box[i].Create(); }
            }
            if (_layer < 0) { Collect(eye); if (_count > 0) _layer = 0; else _shownLow.w = 0; }
            if (_layer >= 0)
            {
                // One round takes a few frames and keeps to the puffs it began with; meanwhile the last one is shown.
                _s.SetTexture(0, "_Out", _box[1 - _now]); _s.SetVector("_Low", _low); _s.SetVector("_Cell", new Vector4(_cell.x, _cell.y, _cell.z, Settings.SmokeShade)); _s.SetVectorArray("_Puffs", _puffs); _s.SetVectorArray("_Thick", _thick); _s.SetVector("_Eye", eye); _s.SetVector("_ToSun", toSun); _s.SetVectorArray("_FxFire", fires); _s.SetInt("_Count", _count); _s.SetInt("_From", _layer);
                _s.Dispatch(0, Side / 4, Side / 4, Layers / 4); _layer += Layers; if (_layer >= Side) { _layer = -1; _now = 1 - _now; _shownLow = new Vector4(_low.x, _low.y, _low.z, 1); _shownSize = new Vector4(1 / (_cell.x * Side), 1 / (_cell.y * Side), 1 / (_cell.z * Side), 0); }
            }
            Shader.SetGlobalTexture(Grid, _box[_now]); Shader.SetGlobalVector(Low, Settings.SmokeShade > 0 ? _shownLow : Vector4.zero); Shader.SetGlobalVector(Size, _shownSize);
        }
        private static bool Smoky(Material m) => m != null && EffectLight.Uber(m) && (m.name.StartsWith("smoke_", StringComparison.Ordinal) || m.name.StartsWith("cloud_01", StringComparison.Ordinal));
        private static void Collect(Vector3 eye)
        {
            _found.Clear(); _count = 0; if (Settings.SmokeShade <= 0) return; float sea = Ocean.GetOceanLevel();
            foreach (var r in Particles.All)
            {
                if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || r.bounds.max.y < sea || r.bounds.extents.sqrMagnitude < Least * Least || !Smoky(r.sharedMaterial)) continue; var s = r.GetComponent<ParticleSystem>(); if (s == null) continue; int n = s.particleCount; if (n == 0) continue;
                if (_read.Length < n) _read = new ParticleSystem.Particle[n * 2]; n = s.GetParticles(_read); var main = s.main; var place = s.transform; bool world = main.simulationSpace == ParticleSystemSimulationSpace.World; if (main.simulationSpace == ParticleSystemSimulationSpace.Custom && main.customSimulationSpace != null) place = main.customSimulationSpace;
                float scale = main.scalingMode == ParticleSystemScalingMode.Hierarchy ? s.transform.lossyScale.x : main.scalingMode == ParticleSystemScalingMode.Local ? s.transform.localScale.x : 1;
                for (int i = 0; i < n; i++)
                {
                    float size = _read[i].GetCurrentSize(s) * scale; if (size < Least) continue; var at = world ? _read[i].position : place.TransformPoint(_read[i].position); if (at.y < sea || (at - eye).sqrMagnitude > Far * Far) continue;
                    float alpha = Mathf.Clamp01(((Color)_read[i].GetCurrentColor(s)).a * 2) * 0.6f; if (alpha < 0.01f) continue; _found.Add((new Vector4(at.x, at.y, at.z, size * 0.42f), -Mathf.Log(1 - alpha))); // the game doubles the colour, and the pictures are not full to their edge
                }
            }
            if (_found.Count < 3) return; _found.Sort((a, b) => Weight(b, eye).CompareTo(Weight(a, eye))); Vector3 middle = _found[0].at, low = middle, high = middle;
            foreach (var f in _found) { Vector3 at = f.at; if (_count >= Most) break; if ((at - middle).sqrMagnitude > 900 * 900) continue; _puffs[_count] = f.at; _thick[_count++] = new Vector4(f.thick, 0); var r = Vector3.one * f.at.w; low = Vector3.Min(low, at - r); high = Vector3.Max(high, at + r); }
            low.y = Mathf.Max(low.y, sea - 5); _low = low; _cell = (high - low) / Side;
        }
        private static float Weight((Vector4 at, float thick) f, Vector3 eye) => f.at.w * f.at.w * f.thick / (((Vector3)f.at - eye).sqrMagnitude + 100);
        internal static void PutBack() { _layer = -1; _count = 0; _shownLow = Vector4.zero; Shader.SetGlobalVector(Low, Vector4.zero); }
    }
}
