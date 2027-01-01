using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Dust and bubbles that are lit by whatever light reaches them, in place of the game's floating dots and its flat bubble pictures. See Floating.shader.
    /// The game's own particle systems still move the bubbles; only the drawing is ours.
    public class Floating
    {
        [StructLayout(LayoutKind.Sequential)] private struct Bubble { public Vector3 At; public float Size, Alpha, Seed; }
        private class Taken { public ParticleSystem System; public ParticleSystemRenderer Renderer; public ParticleSystemCullingMode Culling; public float Share; public bool Cloud, Around; public float From, Over, Most; }
        private const int MostBubbles = 12288; private const float Far = 45;
        private readonly Material _material = new Material(Plugin.Shader<Shader>("Floating.shader")) { hideFlags = HideFlags.HideAndDontSave };
        private readonly Dictionary<int, Taken> _taken = new Dictionary<int, Taken>(); private readonly List<int> _gone = new List<int>();
        private readonly Bubble[] _bubbles = new Bubble[MostBubbles]; private ComputeBuffer _buffer; private ParticleSystem.Particle[] _read = new ParticleSystem.Particle[512];
        private GameObject _dots; private Renderer[] _dotRenderers = new Renderer[0]; private bool _dotsOff; private float _nextLook;
        public int Bubbles { get; private set; } public int Systems => _taken.Count;
        public string State => $"{Bubbles} bubbles from {Systems} systems, game's own dots {(_dotRenderers.Length > 0 ? _dotsOff ? "replaced" : "on" : "not found")}";

        // The large bubbles of air a brain coral lets go are things, not particles. The game lights their skin with its own even light and image of the surroundings, which ours replaces: what was left was a dark disc. They are drawn like all other bubbles.
        private class Large { public global::Bubble Of; public Renderer On; }
        private static readonly List<Large> _large = new List<Large>();
        internal static void Install(HarmonyLib.Harmony h) => h.Patch(HarmonyLib.AccessTools.Method(typeof(global::Bubble), "Awake"), postfix: new HarmonyLib.HarmonyMethod(typeof(Floating), nameof(Born)));
        private static void Born(global::Bubble __instance) { var r = __instance.GetComponentInChildren<MeshRenderer>(true); if (r != null) _large.Add(new Large { Of = __instance, On = r }); }
        /// Such a bubble, whose skin keeps the game's light for as long as the game draws it.
        internal static bool IsLarge(Renderer r) => r.name == "bubbleSphere";
        public static int LargeOnes => _large.Count;

        internal void Release() { PutBack(); _buffer?.Release(); _buffer = null; UnityEngine.Object.Destroy(_material); }
        internal void PutBack()
        {
            foreach (var t in _taken.Values) Return(t);
            _taken.Clear(); Hide(false); foreach (var l in _large) if (l.On != null) l.On.forceRenderingOff = false;
        }
        private static void Return(Taken t) { if (t.Renderer != null) t.Renderer.forceRenderingOff = false; if (t.System != null) { var m = t.System.main; m.cullingMode = t.Culling; } }
        private void Hide(bool on) { if (on == _dotsOff) return; _dotsOff = on; foreach (var r in _dotRenderers) if (r != null) r.forceRenderingOff = on; }

        // The game's round bubbles come from one picture, "bubble_01_sheet", used by a handful of materials. Those for flooded rooms and lit cabins stay as they are.
        private static bool IsBubble(Material m) => m != null && m.name.StartsWith("bubble_01_sheet", StringComparison.Ordinal) && m.name.IndexOf("underflood", StringComparison.OrdinalIgnoreCase) < 0 && m.name.IndexOf("alphaLit", StringComparison.OrdinalIgnoreCase) < 0;
        // Pictures of a whole swarm of bubbles: trails of vehicles, columns, the Cyclops decoy. The plain "_add" one stands in the aquarium, inside the base, where our grid has no light.
        private static bool IsCloud(Material m) => m != null && (m.name.StartsWith("bubble_02_sheet_", StringComparison.Ordinal) && m.name.IndexOf("underwater", StringComparison.Ordinal) > 0 || m.name.StartsWith("vfx_bubbles_02", StringComparison.Ordinal));

        /// For tests: which of these pictures of bubbles are drawn as real ones.
        public static bool Takes(ParticleSystemRenderer r) => r.renderMode != ParticleSystemRenderMode.Mesh && Kind(r.sharedMaterial) != ""; public static string Kind(Material m) => IsBubble(m) ? "bubbles" : IsCloud(m) ? "swarm" : "";

        /// Once per frame, before the picture is drawn.
        internal void Tick(bool on, Vector3 eye)
        {
            bool dust = on && Settings.DustOn.On, bubbles = on && Settings.Bubbles.On;
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 0.5f;
                if (_dots == null) { _dots = GameObject.Find("WaterParticles(Clone)"); _dotRenderers = _dots != null ? System.Array.FindAll(_dots.GetComponentsInChildren<Renderer>(true), r => !IsBubble(r.sharedMaterial)) : new Renderer[0]; _dotsOff = false; } // its bubbles belong to the other switch
                if (bubbles) foreach (var r in Particles.All)
                {
                    if (r == null) continue; int id = r.GetInstanceID();
                    if (_taken.ContainsKey(id)) continue; bool cloud = IsCloud(r.sharedMaterial); if (!cloud && !IsBubble(r.sharedMaterial) || r.renderMode == ParticleSystemRenderMode.Mesh || (r.transform.position - eye).sqrMagnitude > Far * Far) continue;
                    var s = r.GetComponent<ParticleSystem>(); if (s == null) continue; var m = s.main; // a copy of something, with parts taken off
                    _taken[id] = new Taken { System = s, Renderer = r, Culling = m.cullingMode, Share = cloud ? 1 : 0.75f, Cloud = cloud }; // a bubble fills about three quarters of its picture
                    // Two hundred bubbles up to 60 cm wide are always around the player, 40 m far. The game shows little of them: none nearer than its picture's fading distance, and none wider than a hundredth of the screen.
                    if (r.transform.parent != null && r.transform.parent.name.StartsWith("WaterParticles", StringComparison.Ordinal)) { var t = _taken[id]; t.Around = true; t.From = r.sharedMaterial.GetFloat("_ClipOffset"); t.Over = Mathf.Max(0.01f, t.From + r.sharedMaterial.GetFloat("_ClipFade")); t.Most = r.maxParticleSize; }
                    r.forceRenderingOff = true; if (m.cullingMode != ParticleSystemCullingMode.AlwaysSimulate) m.cullingMode = ParticleSystemCullingMode.AlwaysSimulate; // unseen ones would stop
                }
            }
            Hide(dust);
            if (!bubbles && _taken.Count > 0) { foreach (var t in _taken.Values) Return(t); _taken.Clear(); }
            Bubbles = 0; _gone.Clear(); var lens = Watch.Camera; var ahead = lens != null ? lens.transform.forward : Vector3.forward; float wide = lens != null ? 2 / lens.projectionMatrix.m00 : 1; // width of the picture at 1 m
            for (int i = _large.Count - 1; i >= 0; i--)
            {
                var l = _large[i]; if (l.Of == null || l.On == null) { _large.RemoveAt(i); continue; } var at = l.On.bounds.center; bool ours = bubbles && (at - eye).sqrMagnitude < Far * Far; if (l.On.forceRenderingOff != ours) l.On.forceRenderingOff = ours;
                if (ours && l.On.enabled && l.Of.gameObject.activeInHierarchy && Bubbles < MostBubbles) { var s = l.On.bounds.size; _bubbles[Bubbles++] = new Bubble { At = at, Size = Mathf.Min(s.x, Mathf.Min(s.y, s.z)), Alpha = 1, Seed = (l.Of.GetInstanceID() & 1023) / 1024f }; }
            }
            foreach (var pair in _taken)
            {
                var t = pair.Value;
                if (t.System == null || t.Renderer == null || (t.System.transform.position - eye).sqrMagnitude > Far * Far * 1.5f) { Return(t); _gone.Add(pair.Key); continue; }
                if (!t.Renderer.enabled || !t.Renderer.gameObject.activeInHierarchy) continue;
                int n = t.System.particleCount;
                if (n == 0) continue;
                if (_read.Length < n) _read = new ParticleSystem.Particle[n * 2];
                n = t.System.GetParticles(_read);
                var main = t.System.main; var place = t.System.transform; bool world = main.simulationSpace == ParticleSystemSimulationSpace.World;
                if (main.simulationSpace == ParticleSystemSimulationSpace.Custom && main.customSimulationSpace != null) place = main.customSimulationSpace;
                float scale = main.scalingMode == ParticleSystemScalingMode.Hierarchy ? t.System.transform.lossyScale.x : main.scalingMode == ParticleSystemScalingMode.Local ? t.System.transform.localScale.x : 1;
                for (int i = 0; i < n && Bubbles < MostBubbles; i++)
                {
                    float size = _read[i].GetCurrentSize(t.System) * scale * t.Share;
                    if (size <= 0) continue;
                    if (t.Cloud) { Swarm(_read[i], size, world ? _read[i].position : place.TransformPoint(_read[i].position), world ? _read[i].velocity : place.TransformVector(_read[i].velocity), t); continue; }
                    var at = world ? _read[i].position : place.TransformPoint(_read[i].position); float alpha = _read[i].GetCurrentColor(t.System).a / 255f * 2;
                    if (t.Around) { float d = Vector3.Dot(at - eye, ahead); alpha *= 0.4f * Mathf.Clamp01((d - t.From) / t.Over); if (alpha <= 0) continue; size = Mathf.Min(size, t.Most * wide * d * t.Share); } // a fifth fainter than the game has them
                    _bubbles[Bubbles++] = new Bubble { At = at, Size = size, Alpha = Mathf.Clamp01(alpha), Seed = (_read[i].randomSeed & 1023) / 1024f };
                }
            }
            foreach (int id in _gone) _taken.Remove(id);
            if (Bubbles == 0) return;
            if (_buffer == null) _buffer = new ComputeBuffer(MostBubbles, Marshal.SizeOf(typeof(Bubble)));
            _buffer.SetData(_bubbles, 0, 0, Bubbles);
        }

        // One flat picture of a swarm becomes real bubbles: most are small, the large ones rise faster and pull ahead.
        private void Swarm(ParticleSystem.Particle p, float size, Vector3 at, Vector3 speed, Taken t)
        {
            uint s = p.randomSeed | 1; float Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return (s & 0xffffff) / 16777216f; }
            float fast = speed.magnitude, age = p.startLifetime - p.remainingLifetime, alpha = Mathf.Clamp01(p.GetCurrentColor(t.System).a / 255f * 3); if (alpha <= 0) return;
            bool stretched = t.Renderer.renderMode == ParticleSystemRenderMode.Stretch; var along = fast > 0.01f ? speed / fast : Vector3.up; float length = stretched ? Mathf.Min(size * Mathf.Abs(t.Renderer.lengthScale) + fast * Mathf.Abs(t.Renderer.velocityScale), size * 6) : size;
            var side = Vector3.Cross(along, Mathf.Abs(along.y) > 0.9f ? Vector3.right : Vector3.up).normalized; var other = Vector3.Cross(along, side); int n = Mathf.Clamp(Mathf.RoundToInt(6 + 16 * size), 6, 32);
            for (int i = 0; i < n && Bubbles < MostBubbles; i++)
            {
                float turn = Next() * 6.2831853f, r = Mathf.Sqrt(Next()) * size * 0.32f, big = Next(), when = Next(), seed = Next(); big = 0.006f + 0.03f * big * big * big * Mathf.Clamp(size * 1.5f, 0.3f, 1.6f);
                var o = along * ((when - 0.5f) * length * 0.85f) + (side * Mathf.Cos(turn) + other * Mathf.Sin(turn)) * r; o.y += Mathf.Min(age, 3) * (big * 8 - 0.05f); o.x += Mathf.Sin(age * 5 + seed * 40) * 0.015f; o.z += Mathf.Cos(age * 4.3f + seed * 50) * 0.015f;
                _bubbles[Bubbles++] = new Bubble { At = at + o, Size = big, Alpha = alpha, Seed = seed };
            }
        }

        /// Into the picture that was just given our fog. before: the same picture without dust and bubbles, to look through them; needed for bubbles only.
        internal void Draw(Camera camera, RenderTexture picture, Func<RenderTexture> before, WaterFog.Aimed aim, Texture light, Texture through)
        {
            bool dust = Settings.DustOn.On && Settings.Dust > 0; if (!dust && Bubbles == 0) return;
            float free = Player.main != null && Player.main.GetVehicle() != null ? 2.2f : Player.main != null && Player.main.currentSub != null && Player.main.currentSub.isCyclops ? 3 : 0.35f; // no dust inside the cabin
            _material.SetTexture("_LightHere", light); _material.SetTexture("_SumThrough", through); _material.SetVector("_VolumeDepth", aim.Depth);
            _material.SetVector("_Move", aim.Move); _material.SetVector("_LastX", aim.LastX); _material.SetVector("_LastY", aim.LastY); _material.SetVector("_LastZ", aim.LastZ);
            _material.SetVector("_NowX", aim.X); _material.SetVector("_NowY", aim.Y); _material.SetVector("_NowZ", aim.Z);
            _material.SetVector("_Eye", new Vector4(aim.Eye.x, aim.Eye.y, aim.Eye.z, picture != null ? 1 : 0));
            int w = camera.pixelWidth, h = camera.pixelHeight; float sea = Ocean.GetOceanLevel();
            BeforeGlass.Begin(); _material.SetFloat("_FxSplit", 1); _material.SetVector("_Screen", new Vector4(w, h, camera.projectionMatrix.m11 * h * 0.5f, sea));
            RenderTexture copy = Bubbles > 0 ? before() : null;
            UnityEngine.Graphics.SetRenderTarget(picture);
            float time = Time.time;
            if (dust)
            {
                // Two boxes: fine matter close by, and larger flakes further out.
                Layer(0, 7, 0.0012f, 0.006f, 9000, free, time); Layer(1, 26, 0.005f, 0.02f, 16000, Mathf.Max(free, 1.2f), time);
            }
            if (Bubbles > 0)
            {
                _material.SetTexture("_Before", copy); _material.SetBuffer("_Bubbles", _buffer);
                _material.SetVector("_Dust", new Vector4(1, free, 1, time)); _material.SetVector("_Speck", new Vector4(0, 0, 0, Settings.BubbleLight));
                _material.SetPass(1); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, Bubbles);
                RenderTexture.ReleaseTemporary(copy);
            }
        }
        /// For BeforeGlass.cs: the bubbles before panes, over the finished glass, as Draw has set them up a moment ago.
        internal void Again(CommandBuffer c) => c.DrawProcedural(Matrix4x4.identity, _material, 1, MeshTopology.Triangles, 6, Bubbles);
        /// Light below this makes specks fade faster than it does itself: they shine several times as strongly as white dust would, to sparkle in a beam, and that made stars of them in dark water.
        public static float Toe = 0.6f;
        /// How strongly dust shines at the slider's 1, as a share of the brightest a speck can get. At 0.3 all specks before a hull by day gave 1.5 times the light of the game's own dots, a few of them far brighter than any of those, and the user found them too visible; a little above the game's is wanted.
        internal const float Shine = 0.2f;
        private void Layer(int number, float box, float small, float large, int count, float free, float time)
        {
            _material.SetVector("_Dust", new Vector4(box, free, Settings.DustLight * Shine, time)); _material.SetVector("_Speck", new Vector4(small, large, number, Toe * (1 - Settings.DustDark)));
            _material.SetPass(0); UnityEngine.Graphics.DrawProceduralNow(MeshTopology.Triangles, 6, Mathf.RoundToInt(count * Settings.Dust));
        }
    }
}
