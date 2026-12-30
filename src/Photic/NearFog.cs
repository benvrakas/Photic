using System;
using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Our fog and silt in front of the game's see-through things: glass, decals, bubbles, smoke. Their shaders read the water from one table by direction, as if it were the same all the way, and that table is right far away.
    /// Close by it had too little in it, so the glass of a Seamoth and the decals of a Cyclops stood black in front of silt and dark water (KI-39). Here each such thing gets the table for its own distance,
    /// made afresh every frame with the fog of the whole picture (NearFog.compute).
    public static class NearFog
    {
        private const int Size = 48, Steps = 16; private const float First = 1.5f, Ratio = 1.5f, Far = 70, FarInHaze = 650; // table 0 is for what lies on the skin of large things, 1 to Steps for distances, -1 the one for everything
        private class Thing { public Renderer On; public int Table = -2, Seen; }
        private static readonly Dictionary<int, Thing> _things = new Dictionary<int, Thing>(); private static readonly List<int> _gone = new List<int>(); private static readonly List<Material> _look = new List<Material>();
        private static readonly RenderTexture[] _loss = new RenderTexture[Steps + 1], _glow = new RenderTexture[Steps + 1]; private static readonly bool[] _used = new bool[Steps + 1]; private static ComputeShader _maker; private static MaterialPropertyBlock _block; private static bool _on, _lent; private static int _round; private static float _next;
        private static readonly int Loss = Shader.PropertyToID("_UweExtinctionTexture"), Scatter = Shader.PropertyToID("_UweScatteringTexture"), Glow = Shader.PropertyToID("_UweEmissiveTexture");
        public static string State { get { int n = 0, skin = 0; foreach (var t in _things.Values) { if (t.Table > 0) n++; if (t.Table == 0) skin++; } return $"{_things.Count} see-through things, {n} with a table for their distance, {skin} with the one for skins, {(_on ? "on" : "off")}"; } }

        /// Called for every object, spread over many frames.
        internal static void Look(Renderer r)
        {
            int id = r.GetInstanceID(); if (_things.ContainsKey(id)) return; r.GetSharedMaterials(_look); foreach (var m in _look) if (m != null && m.renderQueue > 2500 && !m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal)) { _things[id] = new Thing { On = r }; EffectLight.Look(r, _look); return; }
        }
        /// Once a frame, before anything is drawn. under: metres of water above the eye.
        internal static void Tick(bool on, Vector3 eye, float under, RenderTexture farLoss, RenderTexture farGlow)
        {
            on = on && under > 0.3f && farLoss != null; if (!on) { PutBack(); return; } _on = true; bool again = _lent; _lent = false; float now = Time.unscaledTime;
            if (now >= _next || now < _next - 1) { _next = now + 0.25f; foreach (var r in Particles.All) if (r != null) Look(r); }
            Array.Clear(_used, 0, _used.Length); _round++; int n = 0; float reach = Settings.FarHaze > 0 ? FarInHaze : Far; // no single table can follow haze that thickens with distance
            foreach (var p in _things)
            {
                var t = p.Value; if (t.On == null) { _gone.Add(p.Key); continue; } if (!t.On.isVisible || !t.On.enabled) continue;
                var b = t.On.bounds; float near = Mathf.Sqrt(b.SqrDistance(eye)); int table = -1;
                if (near < reach)
                {
                    float middle = (b.center - eye).magnitude, half = b.extents.magnitude; bool large = !(t.On is ParticleSystemRenderer) && half > 3 && near + half > middle * 0.7f;
                    if (large) table = 0; else table = Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(Mathf.Max(near > 0 ? (near + middle) * 0.5f : middle, 0.1f) / First) / Mathf.Log(Ratio)) + 1, 1, Steps);
                }
                if (table >= 0) _used[table] = true;
                if (table != t.Table || again || (n++ + _round) % 16 == 0) { if (table < 0 && t.Table < -1) continue; t.Table = table; Wear(t.On, table < 0 ? farLoss : Of(_loss, table), table < 0 ? farGlow : Of(_glow, table), Texture2D.blackTexture); }
            }
            foreach (int id in _gone) _things.Remove(id); _gone.Clear();
        }
        private static RenderTexture Of(RenderTexture[] all, int i)
        {
            if (all[i] != null) return all[i]; var t = new RenderTexture(Size, Size * Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "Photic near fog", hideFlags = HideFlags.HideAndDontSave }; t.Create(); return all[i] = t;
        }
        private static void Wear(Renderer r, Texture loss, Texture glow, Texture scatter)
        {
            _block = _block ?? new MaterialPropertyBlock(); r.GetPropertyBlock(_block); _block.SetTexture(Loss, loss); _block.SetTexture(Glow, glow); _block.SetTexture(Scatter, scatter); r.SetPropertyBlock(_block);
        }
        /// Right after our fog has been put on the picture, before see-through things are drawn.
        internal static void Make(Camera cam, WaterFog fog)
        {
            if (!_on) return; if (_maker == null) _maker = Plugin.Shader<ComputeShader>("NearFog.compute"); if (!fog.Lend(_maker)) return; var c = _maker; var view = cam.transform;
            c.SetMatrix("_ToScreen", GL.GetGPUProjectionMatrix(cam.nonJitteredProjectionMatrix, false) * cam.worldToCameraMatrix); c.SetVector("_Ahead", view.forward); c.SetVector("_EyeAt", view.position); c.SetVector("_ZParams", Shader.GetGlobalVector("_ZBufferParams")); c.SetVector("_UweVsWaterPlane", Shader.GetGlobalVector(ShaderPropertyID._UweVsWaterPlane));
            c.SetTextureFromGlobal(0, "_CameraDepthTexture", "_CameraDepthTexture");
            for (int i = 0; i <= Steps; i++) if (_used[i]) { c.SetVector("_Slot", new Vector4(i == 0 ? 0 : First * Mathf.Pow(Ratio, i - 1), Size, 0, 0)); c.SetTexture(0, "_Loss", Of(_loss, i)); c.SetTexture(0, "_Glow", Of(_glow, i)); c.Dispatch(0, Size / 8, Size * Size / 8, 1); }
        }
        /// Another camera is about to draw: it has the game's fog, and so must these things.
        internal static void Others(Camera cam) { if (_on && !_lent && cam != Watch.Camera && cam.GetComponent<WaterscapeVolumeOnCamera>() != null) { _lent = true; Undress(); } }
        internal static void PutBack() { if (!_on) return; _on = false; if (!_lent) Undress(); _lent = false; _things.Clear(); }
        private static void Undress()
        {
            foreach (var t in _things.Values)
            {
                if (t.On == null || t.Table < -1) continue; t.Table = -2; if (WaterFog.TheirTables(out var loss, out var scatter, out var glow)) Wear(t.On, loss, glow, scatter); else t.On.SetPropertyBlock(null);
            }
        }
        internal static void Release() { PutBack(); foreach (var all in new[] { _loss, _glow }) for (int i = 0; i < all.Length; i++) if (all[i] != null) { all[i].Release(); UnityEngine.Object.Destroy(all[i]); all[i] = null; } }
    }
}
