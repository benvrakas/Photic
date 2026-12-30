using System;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The water that runs off the diver's mask after coming up or stepping out of the water. The game says when (LensWaterController); it bends the whole picture for 1.5 s.
    /// Here a film runs off first, then drops are left: small ones stick, larger ones run down in jerks, take others along and leave a trail of beads. They follow the head: down is down, and a quick turn throws them aside. Gone after some seconds, or at once under water.
    public static class MaskWater
    {
        [StructLayout(LayoutKind.Sequential)] private struct Drawn { public Vector2 At; public float Size, Tail, Seed; }
        private struct Drop { public Vector2 At, Go; public float Size, Left, Seed; }
        private const int Most = 420; private const float Lasts = 7;
        private static readonly Drop[] _all = new Drop[Most]; private static readonly Drawn[] _drawn = new Drawn[Most]; private static int _n, _frame; private static float _since = 99, _seed, _wide = 1.78f; private static Quaternion _look;
        private static ComputeBuffer _buffer; private static Material _material; private static readonly System.Random _random = new System.Random(4);
        private static bool Ours => Flat.On && Settings.FlatMask > 0; private static float R => (float)_random.NextDouble();
        /// For tests.
        public static string State => $"{_n} drops on the mask, {_since:0.0} s after coming up";

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string n) => new HarmonyMethod(typeof(MaskWater), n); h.Patch(AccessTools.Method(typeof(LensWater), "CreateSplash"), prefix: Mine(nameof(Begin)));
            h.Patch(AccessTools.Method(typeof(LensWater), "OnPreRender"), prefix: Mine(nameof(Before))); h.Patch(AccessTools.Method(typeof(LensWater), "OnRenderImage"), prefix: Mine(nameof(Draw)));
        }
        private static bool Begin(LensWater __instance, ref float ___startTime)
        {
            if (!Ours) return true; ___startTime = Time.time; __instance.enabled = true; if (_since > 1.2f) { _since = 0; _seed = R * 50; } // who bobs up and down has the film running off already
            int more = Mathf.RoundToInt(230 * Mathf.Min(1, Settings.FlatMask)); for (int i = 0; i < more && _n < Most - 60; i++) Add(new Vector2((R * 2 - 1) * _wide, R * 2.1f - 1), 0.005f + 0.050f * Mathf.Pow(R, 2.6f)); return false;
        }
        private static void Add(Vector2 at, float size) { if (_n < Most) _all[_n++] = new Drop { At = at, Size = size, Left = 0.4f + 0.6f * R, Seed = R * 100 }; }
        private static bool Before(LensWater __instance) { if (!Ours) { _n = 0; _since = 99; return true; } if (_since > Lasts || Sea.Working && _since > 0.3f && Sea.Above(__instance.transform.position) > 0.05f && Player.main != null && Player.main.IsUnderwater()) { _n = 0; _since = 99; __instance.enabled = false; } return false; }

        private static void Move(Transform eye, float dt)
        {
            _since += dt; var turn = Quaternion.Inverse(_look) * eye.rotation; _look = eye.rotation; var by = new Vector2(Mathf.DeltaAngle(0, turn.eulerAngles.y), Mathf.DeltaAngle(0, turn.eulerAngles.x)); if (by.magnitude > 40) by = Vector2.zero; var thrown = new Vector2(-by.x, by.y) * 0.004f / Mathf.Max(dt, 0.004f); thrown = Vector2.ClampMagnitude(thrown, 2.5f);
            var down = new Vector2(Vector3.Dot(eye.right, Vector3.down), Vector3.Dot(eye.up, Vector3.down)); float drying = Mathf.Clamp01((_since - 2.5f) / (Lasts - 2.5f));
            for (int i = 0; i < _n; i++)
            {
                var d = _all[i]; var pull = down * 1.1f + thrown; float hold = 0.55f + 0.7f * Mathf.PerlinNoise(d.At.x * 9 + 50, d.At.y * 9 + d.Seed), free = Mathf.Max(0, pull.magnitude * d.Size / 0.020f - hold); // the glass is cleaner in some places than in others
                var want = pull.normalized * Mathf.Min(free * 0.30f, 1.3f); want.x += (Mathf.PerlinNoise(d.At.y * 6 + d.Seed, 3) - 0.5f) * want.magnitude * 0.9f; d.Go = Vector2.Lerp(d.Go, want, 1 - Mathf.Exp(-dt * 9)); var step = d.Go * dt; d.At += step; d.Left -= step.magnitude / (d.Size * 2.2f);
                if (d.Left < 0 && _n < Most - 1) { d.Left = 0.6f + 0.9f * R; float bead = d.Size * (0.16f + 0.2f * R); Add(d.At - step.normalized * d.Size * 0.9f + new Vector2((R - 0.5f) * d.Size * 0.5f, 0), bead); d.Size = Mathf.Pow(Mathf.Max(0, d.Size * d.Size * d.Size - bead * bead * bead * 1.6f), 1 / 3f); }
                d.Size -= dt * (0.0008f + 0.010f * drying * drying); _all[i] = d;
            }
            // A drop that runs into another takes it along.
            for (int i = 0; i < _n; i++) { if (_all[i].Go.sqrMagnitude < 0.0004f) continue; for (int k = 0; k < _n; k++) { if (k == i || _all[k].Size <= 0 || _all[k].Size > _all[i].Size) continue; float reach = _all[i].Size + _all[k].Size * 0.3f; if ((_all[i].At - _all[k].At).sqrMagnitude > reach * reach * 0.7f) continue; float a = _all[i].Size, b = _all[k].Size; if (b < a * 0.4f && Vector2.Dot(_all[k].At - _all[i].At, _all[i].Go) < 0) continue; _all[i].Size = Mathf.Min(0.055f, Mathf.Pow(a * a * a + b * b * b, 1 / 3f)); _all[k].Size = 0; } }
            for (int i = 0; i < _n;) { var d = _all[i]; if (d.Size < 0.0022f || Mathf.Abs(d.At.x) > _wide + 0.1f || Mathf.Abs(d.At.y) > 1.12f) _all[i] = _all[--_n]; else i++; }
        }
        private static bool Draw(LensWater __instance, RenderTexture source, RenderTexture destination)
        {
            if (Upscaler.Later(__instance) || !Ours) return true; if (_frame != Time.frameCount) { _frame = Time.frameCount; _wide = (float)source.width / source.height; Move(__instance.transform, Mathf.Min(Time.deltaTime, 0.05f)); }
            if (_material == null) { _material = new Material(Plugin.Shader<Shader>("MaskWater.shader")) { hideFlags = HideFlags.HideAndDontSave }; _buffer = new ComputeBuffer(Most, Marshal.SizeOf(typeof(Drawn))); _material.SetBuffer("_MaskDrops", _buffer); }
            for (int i = 0; i < _n; i++) { var d = _all[i]; _drawn[i] = new Drawn { At = d.At, Size = d.Size, Tail = Mathf.Min(7, Mathf.Max(0, -d.Go.y) * 0.45f / Mathf.Max(d.Size, 0.004f)) * Mathf.Clamp01((d.Size - 0.008f) * 150), Seed = d.Seed * 0.01f }; }
            _buffer.SetData(_drawn, 0, 0, Mathf.Max(1, _n)); _material.SetVector("_MaskSet", new Vector4(_wide, _since, Mathf.Min(1.5f, Settings.FlatMask), _seed));
            var high = RenderTexture.GetTemporary(source.width / 2, source.height / 2, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear); high.filterMode = FilterMode.Bilinear; high.wrapMode = TextureWrapMode.Clamp; UnityEngine.Graphics.SetRenderTarget(high); GL.Clear(false, true, Color.clear);
            if (_n > 0) { _material.SetPass(0); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, _n); } _material.SetTexture("_MaskHeight", high); UnityEngine.Graphics.Blit(source, destination, _material, 1); RenderTexture.ReleaseTemporary(high); return false;
        }
    }
}
