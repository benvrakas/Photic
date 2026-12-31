using System;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// The water that runs off the diver's mask after coming up or stepping out of the water. The game says when (LensWaterController); it bends the whole picture for 1.5 s.
    /// Here a sheet of water one sees clearly through thins from the top, tears and runs off in thin streams within a second, then drops are left in uneven clusters: many specks, a few large ones, each of several bulges that flow together, so none is round. Only the heaviest run: down in jerks, taking others along, with a wet track behind them that dries out and a few beads. They follow the head: down is down, and a quick turn throws them aside. Gone after about two seconds, or at once under water.
    /// Going under: a short rush of air up the glass. The waterline that crosses the view then is the real sea's (Sea.cs).
    public static class MaskWater
    {
        [StructLayout(LayoutKind.Sequential)] private struct Drawn { public Vector2 At; public float Size, Seed; public Vector2 Middle; public float Whole; }
        private struct Drop { public Vector2 At, Go; public float Size, Left, Seed, Dries; public int Bulges; public bool Air; }
        private const int Most = 420, MostDrawn = 1400; private const float Usual = 1.8f; // seconds until the last drop is gone with the times that Add gives them
        private static readonly Drop[] _all = new Drop[Most]; private static readonly Drawn[] _drawn = new Drawn[MostDrawn]; private static int _n, _frame; private static bool _under, _above; private static float _since = 99, _seed, _wide = 1.78f; private static Quaternion _look;
        private static RenderTexture _track; private static ComputeBuffer _buffer; private static Material _material; private static readonly System.Random _random = new System.Random(4);
        private static bool Ours => Flat.On && Settings.MaskOn.On && Settings.FlatMask > 0;
        private static float R => (float)_random.NextDouble();
        private static float Gone(Drop d) => (d.Dries + 0.5f) * Settings.MaskTime / Usual; // when a drop has dried, in seconds after coming up
        /// For tests.
        public static string State => $"{_n} drops on the mask, {_since:0.0} s after {(_under ? "going under" : "coming up")}";

        internal static void Install(Harmony h)
        {
            HarmonyMethod Mine(string n) => new HarmonyMethod(typeof(MaskWater), n); h.Patch(AccessTools.Method(typeof(LensWater), "CreateSplash"), prefix: Mine(nameof(Begin)));
            h.Patch(AccessTools.Method(typeof(LensWater), "OnPreRender"), prefix: Mine(nameof(Before))); h.Patch(AccessTools.Method(typeof(LensWater), "OnRenderImage"), prefix: Mine(nameof(Draw)));
        }
        private static bool Begin(LensWater __instance, ref float ___startTime)
        {
            if (!Ours) return true; ___startTime = Time.time; __instance.enabled = true; if (_under) { _under = false; _n = 0; _since = 99; } if (_since > 1.2f) { _since = 0; _seed = R * 50; } // who bobs up and down has the film running off already
            if (_since > 0) return false; _n = 0; if (_track != null) { UnityEngine.Graphics.SetRenderTarget(_track); GL.Clear(false, true, Color.clear); } var middles = new Vector3[14]; for (int i = 0; i < middles.Length; i++) middles[i] = new Vector3((R * 2 - 1) * _wide, R * 2 - 1, 0.04f + 0.30f * R * R);
            int many = Mathf.RoundToInt(270 * Mathf.Min(1.3f, Settings.FlatMask));
            for (int i = 0; i < many; i++)
            {
                float kind = R; var m = middles[(int)(R * R * (middles.Length - 0.01f))]; float turn = R * 6.283f, far = m.z * Mathf.Sqrt(-2 * Mathf.Log(Mathf.Max(R, 1e-4f))); // more drops in the first clusters than in the last
                Add(kind < 0.97f && R < 0.8f ? new Vector2(m.x + Mathf.Cos(turn) * far, m.y + Mathf.Sin(turn) * far) : new Vector2((R * 2 - 1) * _wide, R * 2 - 1), kind < 0.68f ? 0.003f + 0.005f * R * R : kind < 0.94f ? 0.009f + 0.014f * R * R : 0.027f + 0.022f * R * R);
            }
            return false;
        }
        private static void Add(Vector2 at, float size) { if (_n < Most) _all[_n++] = new Drop { At = at, Size = size, Left = 0.3f + 0.6f * R, Seed = R * 100, Dries = size < 0.0085f ? 0.4f + 0.6f * R : 0.7f + 0.6f * R, Bulges = size < 0.005f ? 1 : size < 0.018f ? 2 + (int)(R * 2) : 4 + (int)(R * 3) }; }
        /// Every frame, from Flat.Follow: has the eye just gone below the waves?
        internal static void Follow(Camera cam)
        {
            var p = Player.main; if (!Ours || cam == null || p == null || !Sea.Working || p.currentSub != null || p.GetVehicle() != null) { _above = false; return; }
            float deep = Sea.Above(cam.transform.position); if (deep < -0.03f) { _above = true; return; } if (!_above || deep < 0.02f) return; _above = false; if (deep < 1.5f) Dive(cam.GetComponent<LensWater>()); // further down it was no dive but a jump of the camera
        }
        /// For Follow and tests. The air that the diver takes along: most of it streams past at once, a few small bubbles cling to the glass for a moment.
        public static void Dive(LensWater lens)
        {
            if (lens == null || !Ours) return; lens.enabled = true; _under = true; _n = 0; _since = 0; int many = Mathf.RoundToInt(400 * Mathf.Min(1, Settings.FlatMask));
            for (int i = 0; i < many && _n < Most; i++) { float side = R < 0.5f ? -1 : 1, x = side * (1 - 0.95f * R * R); _all[_n++] = new Drop { At = new Vector2(x * _wide, -1.1f - 1.5f * R * R + (i % 2 == 0 ? 0.5f + 1.5f * R * R : 0)), Size = 0.004f + 0.06f * Mathf.Pow(R, 3.5f), Seed = R * 100, Left = R < 0.12f ? 0.3f + 1.2f * R : 9, Air = true }; }
        }
        private static void Rise(Transform eye, float dt)
        {
            _look = eye.rotation; var up = new Vector2(Vector3.Dot(eye.right, Vector3.up), Vector3.Dot(eye.up, Vector3.up));
            for (int i = 0; i < _n;)
            {
                var d = _all[i]; float fast = 1.3f + 22 * d.Size + 0.5f * Mathf.Sin(d.Seed); bool clings = d.Left < 5 && d.At.y > -0.9f + 0.017f * d.Seed; if (clings) { fast = 0.015f; d.Left -= dt; if (d.Left < 0) d.Left = 9; } // lets go again after a moment
                float sway = Mathf.Sin(_since * (9 + d.Seed * 0.06f) + d.Seed) * (clings ? 0 : 0.25f); d.Go = Vector2.Lerp(d.Go, up * fast + new Vector2(up.y, -up.x) * sway, 1 - Mathf.Exp(-dt * 12)); d.At += d.Go * dt;
                if (d.At.y > 1.1f || Mathf.Abs(d.At.x) > _wide + 0.1f || _since > 3) { _all[i] = _all[--_n]; continue; } _all[i++] = d;
            }
        }
        private static bool Before(LensWater __instance) { if (!Ours) { _n = 0; _since = 99; _under = false; return true; } if (_under) { if (_n == 0 || Sea.Above(__instance.transform.position) < -0.05f) { _n = 0; _since = 99; _under = false; __instance.enabled = false; } return false; } if (_since > Settings.MaskTime + 0.1f || Sea.Working && _since > 0.3f && Sea.Above(__instance.transform.position) > 0.05f && Player.main != null && Player.main.IsUnderwater()) { _n = 0; _since = 99; __instance.enabled = false; } return false; }

        private static void Move(Transform eye, float dt)
        {
            var turn = Quaternion.Inverse(_look) * eye.rotation; _look = eye.rotation; var by = new Vector2(Mathf.DeltaAngle(0, turn.eulerAngles.y), Mathf.DeltaAngle(0, turn.eulerAngles.x)); if (by.magnitude > 40) by = Vector2.zero; var thrown = new Vector2(-by.x, by.y) * 0.004f / Mathf.Max(dt, 0.004f); thrown = Vector2.ClampMagnitude(thrown, 2.5f);
            var down = new Vector2(Vector3.Dot(eye.right, Vector3.down), Vector3.Dot(eye.up, Vector3.down));
            for (int i = 0; i < _n; i++)
            {
                var d = _all[i]; var pull = down + thrown; float hold = 0.016f + 0.008f * Mathf.PerlinNoise(d.Seed, 7) + 0.018f * Mathf.PerlinNoise(d.At.x * 7 + 50, d.At.y * 5 + d.Seed), free = pull.magnitude * d.Size - hold; // the glass is cleaner in some places than in others, so they stop and go
                if (free <= 0 && d.Go.sqrMagnitude < 1e-6f) continue; var want = pull.normalized * Mathf.Clamp(free * 90, 0, 1.1f); want.x += (Mathf.PerlinNoise(d.At.y * 5 + d.Seed, 3) - 0.5f) * want.magnitude * 0.7f; d.Go = Vector2.Lerp(d.Go, want, 1 - Mathf.Exp(-dt * 10)); var step = d.Go * dt; d.At += step; float went = step.magnitude; d.Size -= went * 0.008f; d.Left -= went / d.Size;
                if (d.Left < 0) { d.Left = 0.5f + 3.5f * R * R; Add(d.At - step.normalized * d.Size * 1.1f + new Vector2((R - 0.5f) * d.Size, 0), 0.002f + 0.0045f * R * R); } _all[i] = d;
            }
            // A drop that runs into another takes it along.
            for (int i = 0; i < _n; i++) { if (_all[i].Go.sqrMagnitude < 0.0004f) continue; for (int k = 0; k < _n; k++) { if (k == i || _all[k].Size <= 0 || _all[k].Size > _all[i].Size) continue; float reach = _all[i].Size + _all[k].Size * 0.3f; if ((_all[i].At - _all[k].At).sqrMagnitude > reach * reach * 0.7f) continue; float a = _all[i].Size, b = _all[k].Size; if (b < a * 0.4f && Vector2.Dot(_all[k].At - _all[i].At, _all[i].Go) < 0) continue; _all[i].Size = Mathf.Min(0.045f, Mathf.Pow(a * a * a + b * b * b, 1 / 3f)); _all[k].Size = 0; } }
            for (int i = 0; i < _n;) { var d = _all[i]; if (d.Size < 0.001f || _since > Gone(d) || Mathf.Abs(d.At.x) > _wide + 0.1f || Mathf.Abs(d.At.y) > 1.12f) _all[i] = _all[--_n]; else i++; }
        }
        private static bool Draw(LensWater __instance, RenderTexture source, RenderTexture destination)
        {
            if (Upscaler.Later(__instance) || !Ours) return true; float dry = 0; if (_frame != Time.frameCount) { _frame = Time.frameCount; _wide = (float)source.width / source.height; _since += Time.deltaTime; float dt = Mathf.Min(Time.deltaTime, 0.05f); dry = dt * 1.5f; if (_under) Rise(__instance.transform, dt); else Move(__instance.transform, dt); }
            if (_material == null) { _material = new Material(Plugin.Shader<Shader>("MaskWater.shader")) { hideFlags = HideFlags.HideAndDontSave }; _buffer = new ComputeBuffer(MostDrawn, Marshal.SizeOf(typeof(Drawn))); _material.SetBuffer("_MaskDrops", _buffer); }
            int shown = 0;
            for (int i = 0; i < _n; i++)
            {
                var d = _all[i]; if (d.Air) { _drawn[shown++] = new Drawn { At = d.At, Size = d.Size, Seed = d.Seed * 0.01f }; continue; } float left = Mathf.Clamp01((Gone(d) - _since) * 2), size = d.Size * Mathf.Sqrt(left), drawnOut = 1 + Mathf.Min(0.9f, d.Go.magnitude); // a running one is longer than wide
                for (int k = 0; k < d.Bulges && shown < MostDrawn; k++) { float a = d.Seed * 7.3f + k * 2.4f, far = k == 0 ? 0 : 0.40f + 0.32f * Mathf.Abs(Mathf.Sin(d.Seed * 3.1f + k * 5.7f)), wide = k == 0 ? 0.95f : 0.50f + 0.30f * Mathf.Abs(Mathf.Sin(d.Seed * 1.7f + k * 3.3f)); _drawn[shown++] = new Drawn { At = d.At + new Vector2(Mathf.Cos(a) / Mathf.Sqrt(drawnOut), Mathf.Sin(a) * drawnOut) * far * size, Size = size * wide, Seed = d.Go.sqrMagnitude > 0.0025f && k == 0 ? size : 0, Middle = d.At, Whole = size }; }
            }
            _buffer.SetData(_drawn, 0, 0, Mathf.Max(1, shown)); _material.SetVector("_MaskSet", new Vector4(_wide, _since, Mathf.Min(1.5f, Settings.FlatMask), _seed)); int w = source.width, h = source.height;
            var high = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); high.filterMode = FilterMode.Bilinear; high.wrapMode = TextureWrapMode.Clamp; UnityEngine.Graphics.SetRenderTarget(high); GL.Clear(false, true, Color.clear);
            if (shown > 0) { _material.SetPass(_under ? 1 : 0); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, shown); } _material.SetTexture("_MaskHeight", high);
            if (_under) { UnityEngine.Graphics.Blit(source, destination, _material, 5); RenderTexture.ReleaseTemporary(high); return false; }
            // The wet tracks stay from frame to frame and dry from their edges.
            if (_track == null || _track.width != w / 2 || _track.height != h / 2) { if (_track != null) _track.Release(); _track = new RenderTexture(w / 2, h / 2, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear) { name = "Photic tracks on the mask", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; UnityEngine.Graphics.SetRenderTarget(_track); GL.Clear(false, true, Color.clear); }
            UnityEngine.Graphics.SetRenderTarget(_track); _material.SetFloat("_MaskDry", dry); _material.SetPass(2); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 3, 1); if (shown > 0) { _material.SetPass(3); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, shown); } _material.SetTexture("_MaskTrack", _track);
            // What a drop shows is small, so it comes from a small copy of the picture.
            var half = RenderTexture.GetTemporary(w / 2, h / 2, 0, source.format); var small = RenderTexture.GetTemporary(w / 4, h / 4, 0, source.format); half.filterMode = small.filterMode = FilterMode.Bilinear; UnityEngine.Graphics.Blit(source, half); UnityEngine.Graphics.Blit(half, small); _material.SetTexture("_MaskSmall", small);
            UnityEngine.Graphics.Blit(source, destination, _material, 4); foreach (var r in new[] { high, half, small }) RenderTexture.ReleaseTemporary(r); return false;
        }
    }
}
