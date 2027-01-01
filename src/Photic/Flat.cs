using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The game's small flat pictures (splashes, spray, drips, lumps of air) drawn anew. The game's particle systems go on running untouched: they say where, when, how large, which tint and for how long. Only what is drawn for each of their particles is ours:
    /// torn water, mist and swarms of bubbles by Flat.hlsl, single flying drops by FlatDrops.shader. What a picture stands for is decided by the effect it is used in and by its material, not by the picture.
    /// Our own pictures are in photic.pictures beside the mod, made by tools/effect-pictures, a download of its own. They are loaded when this is switched on for the first time. Without the file, what needs no picture is still ours (flying drops, sparks, water on the mask).
    public static class Flat
    {
        /// The format of photic.pictures, written into it by pack.py, which reads this line. One more whenever an older file would be drawn wrongly or lacks something: the menu then asks for a new one.
        public const int FileVersion = 2; public const string FileName = "photic.pictures", Mark = "PHPICS"; // 1 had no number
        private enum Draw { Water = 1, Mist = 2, Swarm = 3, Ink = 4, Fire = 5, Glint = 6, Spark = 7, Sparks = 8, Flake = 9, Grains = 10, Shard = 11, Leaf = 12, Drops = 99 }
        private class Way { public Draw As; public string Series; public float Rounds = 1, Body, Cover = 1 /* above 1: denser, fire also brighter; below 0: goes with Splash Strength */, Bubble, Many; public bool Round, Drops; }
        private class Taken { public ParticleSystem System; public ParticleSystemRenderer On; public Way As; public List<ParticleSystemVertexStream> Was; public string Name; public Material Theirs, Instead; }
        private struct Series { public string Array; public int First, Frames; public float Widest; }
        [StructLayout(LayoutKind.Sequential)] private struct Splash { public Vector3 At; public float Size; public Vector3 Go; public float Age, Life, Seed, Water, Cover; }

        private static readonly List<ParticleSystemVertexStream> Streams = new List<ParticleSystemVertexStream> { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV, ParticleSystemVertexStream.StableRandomXY, ParticleSystemVertexStream.Center, ParticleSystemVertexStream.AgePercent, ParticleSystemVertexStream.Velocity, ParticleSystemVertexStream.SizeX };
        private static readonly int Set = Shader.PropertyToID("_FlSet"), More = Shader.PropertyToID("_FlMore"), Tiles = Shader.PropertyToID("_FlTiles");
        private const int MostSplashes = 768, DropsEach = 24;
        private static readonly Dictionary<int, Taken> _taken = new Dictionary<int, Taken>(); private static readonly HashSet<int> _met = new HashSet<int>(); private static readonly List<int> _gone = new List<int>(); private static readonly List<ParticleSystemRenderer> _found = new List<ParticleSystemRenderer>();
        private static readonly Splash[] _splashes = new Splash[MostSplashes]; private static ParticleSystem.Particle[] _read = new ParticleSystem.Particle[256]; private static int _count; private static ComputeBuffer _buffer; private static Material _drops; private static MaterialPropertyBlock _block;
        private static bool _on; private static float _next;

        // TRIAL(T-92, T-93): an effect keeps the game's pictures until flat-effects has shown ours beside them in the game, at least as good. Those that have passed are in Proven; the test switches this on to see the others.
        public static bool Unproven;
        private static readonly string[] Proven = { "Generic", "KnifeHit_Organic", "LifePodFireFX", "SeamothExplode", "FireExtinguisherShoot", "GoUnderWaterBubbles" };
        /// Whether materials get Flat.shader in place of Effects.shader now.
        internal static bool On => _on;
        public static string State => $"{(_on && _state != 3 ? "on without pictures" : _on ? "on" : _failed != null ? "off: " + _failed : _state == 0 ? "off" : _state < 3 ? "loading" : "off, loaded")}, {_taken.Count} systems drawn anew, {_count} splashes with drops, pictures {_bytes / 1e6f:0.0} MB";
        /// For tests: how a system is drawn, "" when it stays as it is.
        public static string Kind(ParticleSystemRenderer r) => _taken.TryGetValue(r.GetInstanceID(), out var t) ? t.As.As + (t.As.Drops ? "+Drops" : "") : "";

        internal static void Install(HarmonyLib.Harmony h)
        {
            // Many of these live for half a second: whoever waits for the next look around shows the game's picture first.
            var after = new HarmonyLib.HarmonyMethod(typeof(Flat), nameof(Spawned)); h.Patch(HarmonyLib.AccessTools.Method(typeof(Utils), "SpawnFromPrefab"), postfix: after);
            h.Patch(HarmonyLib.AccessTools.Method(typeof(Utils), "PostSpawnPlayOneShotPS"), postfix: new HarmonyLib.HarmonyMethod(typeof(Flat), nameof(Shot))); h.Patch(HarmonyLib.AccessTools.Method(typeof(SwimWaterSplash), "SpawnEffect"), postfix: new HarmonyLib.HarmonyMethod(typeof(Flat), nameof(Stroke)));
            h.Patch(HarmonyLib.AccessTools.Method(typeof(VFXWaterSpray), "Update"), postfix: new HarmonyLib.HarmonyMethod(typeof(Flat), nameof(Leak)));
        }
        private static void Spawned(GameObject __result) => Look(__result); private static void Shot(GameObject instance) => Look(instance); private static void Stroke(Transform useTransform) { if (_on) Look(useTransform.gameObject); }
        // A leak in a hull: the game stretches a picture of foam over a bent tube. Ours is water that flies from the crack to the place where the game lets it splash.
        private class Jet { public VFXWaterSpray Of; public Vector3 At, Go; public float Flight, Since, Ground; public int Seen; }
        private static readonly List<Jet> _jets = new List<Jet>(); private const int JetParts = 36;
        private static void Leak(VFXWaterSpray __instance, bool ___isPlaying, GameObject ___puddleInstance)
        {
            var w = __instance; bool ours = _on && ___isPlaying && w.rayCaster != null && ___puddleInstance != null; var j = _jets.Find(x => x.Of == w); if (!ours && j == null) return; Show(w, !ours); if (!ours) { _jets.Remove(j); return; }
            Vector3 from = w.rayCaster.position, dir = w.rayCaster.forward, d = ___puddleInstance.transform.position - from; float level = Mathf.Sqrt(dir.x * dir.x + dir.z * dir.z), flat = new Vector2(d.x, d.z).magnitude, along = level > 0.15f ? flat / level : 0, fall = dir.y * along - d.y, t = fall > 0.01f ? Mathf.Sqrt(fall / 4.905f) : 0.5f; t = Mathf.Clamp(t, 0.12f, 1.2f);
            if (j == null) _jets.Add(j = new Jet { Of = w, Since = Time.time }); j.At = from; j.Go = (d + Vector3.up * 4.905f * t * t) / t; j.Flight = t; j.Ground = Mathf.Max(d.y + from.y - 0.02f, w.isInBase ? w.waterlevel : -9999); j.Seen = Time.frameCount;
        }
        private static void Show(VFXWaterSpray w, bool game) { foreach (var r in w.meshRenderers) if (r != null && r.name.StartsWith("WaterSpray", StringComparison.Ordinal)) r.forceRenderingOff = !game; }
        /// An effect has just come into the world.
        public static void Look(GameObject g) { if (!_on || g == null) return; g.GetComponentsInChildren(true, _found); foreach (var r in _found) Take(r); _found.Clear(); }

        // ---- What each picture stands for ----
        /// Dust that creatures throw up from the ground: simulated silt (Silt.cs) takes its place, not another picture.
        private static readonly string[] Dust = { "SandShark", "LavaLizard_Dig", "Jumper", "SeaTreader", "Aquarium_ClawDust", "Aquarium_Land", "Aquarium_SandDrift", "Aquarium_SandImpact" };
        private static Way Choose(ParticleSystemRenderer r, string path, string m, float size, float life)
        {
            bool Is(string start) => m.StartsWith(start, StringComparison.Ordinal); bool In(string s) => path.IndexOf(s, StringComparison.Ordinal) >= 0; bool mesh = r.renderMode == ParticleSystemRenderMode.Mesh;
            float Rounds() => Mathf.Clamp(life / (2.2f * Mathf.Sqrt(Mathf.Max(size, 0.2f))), 0.2f, 3); // large billows turn over slowly
            if (mesh || r.renderMode == ParticleSystemRenderMode.HorizontalBillboard || !Unproven && !Array.Exists(Proven, In)) return null;
            // Water in the air, or falling into the sea
            if (In("SurfaceSplash") || In("WaterImpact") || In("WaterLeakSpray_Base") || In("xCyclopsFlood_"))
            {
                bool below = r.name.StartsWith("xUnderwater", StringComparison.Ordinal), debris = In("WaterImpact"); // debris: many small sheets on one spot, a white heap of water in the game
                if (Is("waterDrips")) return new Way { As = Draw.Drops };
                if (below && Is("waterFoam")) return new Way { As = Draw.Swarm, Bubble = 0.03f }; // the air that is taken down: bubbles, in a thin haze of those too small to see
                if (Is("smoke") || below) return new Way { As = Draw.Mist, Series = "puff", Round = true, Rounds = Rounds(), Cover = below ? -0.3f : debris ? -0.4f : -0.16f }; // spray hanging in the air; the haze below
                if (Is("waterSpray") || Is("waterFoam")) return size > 1.8f || debris ? new Way { As = Draw.Water, Series = "spray-lump-2", Body = 0.9f, Cover = debris ? 1.2f : 0.6f } : new Way { As = Draw.Mist, Series = "puff-2", Round = true, Rounds = Rounds(), Cover = -0.14f };
                if (Is("splash_") || Is("waterBlob")) return size > 1.8f && !In("WaterLeak") ? new Way { As = Draw.Water, Series = Is("splash_03") ? "spray-tongue" : Is("splash_02") ? "spray-lump-2" : "spray-lump", Body = 1, Cover = 0.7f, Drops = true } // thrown that far, water is torn into white strands and drops; one clear sheet as large as a house does not exist
                    : new Way { As = Draw.Water, Series = Is("splash_03") || Is("splash_05") ? "spray-tongue" : Is("waterBlob") ? "spray-lump" : "spray-lump-2", Rounds = 0.8f, Body = 1, Cover = In("WaterLeak") ? 0.5f : debris ? 1.6f : 0.75f, Drops = !In("WaterLeak") }; // so little water is gone before all of it has broken into drops
                return null;
            }
            // The leak in a base, in flooded rooms: air torn along by the jet
            if (In("xFloodSpray")) return m.IndexOf("overFlood", StringComparison.Ordinal) >= 0 ? new Way { As = Draw.Drops } : Is("waterBlob") ? new Way { As = Draw.Swarm, Bubble = 0.018f } : Is("smoke") ? new Way { As = Draw.Mist, Series = "puff", Round = true, Rounds = Rounds(), Cover = -0.6f } : null;
            // Air taken along under the water by hands and by a dive, and lumps in a diver's breath. Single bubbles belong to Floating.cs.
            if (In("UnderWaterSplash_Hand") || In("GoUnderWaterBubbles") || In("CameraBubbles")) return Is("waterBlob") || Is("waterDrips") ? new Way { As = Draw.Swarm, Bubble = size < 0.5f ? 0.014f : 0.03f, Cover = In("GoUnderWaterBubbles") ? 1.3f : 2.2f, Body = In("GoUnderWaterBubbles") ? 0 : 0.3f } : Is("ink") || Is("smoke") ? new Way { As = Draw.Mist, Series = "puff-2", Round = true, Rounds = Rounds(), Cover = In("GoUnderWaterBubbles") ? -0.2f : -0.5f } : null;
            if (Array.Exists(Dust, In)) return null;
            // Air in the water: trails, vents, geysers, flares, tools
            if ((Is("waterBlob") || Is("waterDrips_02")) && !In("Filtration") && !In("Coffee") && !In("Oil") && !In("Lava") && !In("Turbulen") && !In("Hail") && !In("SeaDragon") && !In("Warp"))
                return In("Bleeder") ? new Way { As = Draw.Ink, Series = "ink" } : new Way { As = Draw.Swarm, Bubble = Mathf.Clamp(size * 0.016f, 0.012f, 0.15f), Cover = 0.7f };
            if (!In("Precursor") && !In("Terminal") && m.IndexOf("NoFog", StringComparison.Ordinal) < 0)
            {
                bool drawnOut = r.renderMode == ParticleSystemRenderMode.Stretch;
                if (Is("flare_04") || Is("flare_06")) return drawnOut ? new Way { As = Draw.Spark } : new Way { As = Draw.Glint };
                if (Is("spark_01")) return new Way { As = Draw.Spark }; if (Is("sparks_")) return new Way { As = Draw.Sparks, Many = Is("sparks_02") ? 1 : 0 };
                if (Is("ahes_01") || Is("ashes_01")) return m.IndexOf("_mul", StringComparison.Ordinal) < 0 ? new Way { As = Draw.Flake } : null;
                if (Is("dots_cloud_") && m.IndexOf("_Glow", StringComparison.Ordinal) < 0) return new Way { As = Draw.Grains, Many = 34, Bubble = 0.45f };
                if (Is("sand_01") || Is("sand_pic")) return new Way { As = Draw.Grains, Many = drawnOut ? 55 : 110, Bubble = drawnOut ? 0.5f : 0.9f, Body = 0.25f }; // flung sand is loose: with dust between its grains each card stood there as a pale leg
                if (Is("glass_frags")) return new Way { As = Draw.Shard }; if (Is("vegetation_01")) return new Way { As = Draw.Leaf };
            }
            bool add = m.IndexOf("_add", StringComparison.Ordinal) >= 0, hit = In("Death") || In("Hit") && !In("Sand") || In("Blade") || In("Drill") || m.IndexOf("blood", StringComparison.Ordinal) >= 0;
            if (m.IndexOf("BackgroundNoFog", StringComparison.Ordinal) >= 0 || In("Lava") || In("Warp") || In("SeaGlide")) return null; // far sky; fumes that glow; the diver's trail
            // Fire: tongues that are drawn out as they rise, and balls of burning gas
            bool blast = In("xplo") || In("CrashedShip") || In("Impact"); if (Is("fireFlame") || (Is("fireCurl") || Is("fireBall")) && !blast) return new Way { As = Draw.Fire, Series = "flame", Round = true, Rounds = Mathf.Max(0.3f, life), Cover = Is("fireBall") ? 3 : 1 }; // the ball is the white-hot heart of a fire
            if (Is("fireCurl") || Is("fireBall")) return In("CrashedShip") ? new Way { As = Draw.Fire, Series = "fireball", Body = 0.45f, Cover = 2 } : new Way { As = Draw.Fire, Series = "fireball", Body = 0.7f };
            // Blood, sap and ink: threads in the water. Thrown out by a hit, they begin as a ragged cloud.
            if (Is("ink_") || Is("splash_02") && hit) return new Way { As = Draw.Ink, Series = "ink" };
            // Dust and smoke that a blow throws up, once from beginning to end
            float dark = hit || In("SeamothExplode") || In("LifePod") || In("Extinguisher") ? 0 : In("ThermalVent") ? 0.6f : In("CrashedShip") ? 0.5f : blast ? 0.65f : 0.55f; // ours are white, as fine powder is; the tints of the game are made for grey pictures
            if (Is("smoke_impact")) return new Way { As = Draw.Mist, Series = "burst", Cover = In("ThermalVent") ? 2.4f : 1.6f, Body = dark };
            // Everything that billows on
            if (Is("smoke_") || Is("cloud_01")) return new Way { As = Draw.Mist, Series = hit || (r.name.Length & 1) == 1 ? "puff-2" : "puff", Round = true, Rounds = Rounds(), Cover = hit ? 0.5f : blast ? 1.8f : In("ThermalVent") ? 1.4f : In("Welder") ? 0.2f : In("Extinguisher") ? 2.4f : 0.85f, Body = dark }; // what a hit throws out is a haze around the threads
            return null;
        }
        private static void Take(ParticleSystemRenderer r)
        {
            if (r == null || !_met.Add(r.GetInstanceID())) return; var m = r.sharedMaterial; if (m == null) { _met.Remove(r.GetInstanceID()); return; } // gets its material later
            if (!EffectLight.Uber(m)) return; string path = r.name; for (var t = r.transform.parent; t != null; t = t.parent) path = t.name + "/" + path; var s = r.GetComponent<ParticleSystem>(); var main = s.main;
            var way = Choose(r, path, m.name, main.startSize.constantMax * Scale(s), main.startLifetime.constantMax); if (way == null || way.Series != null && !_series.ContainsKey(way.Series)) return;
            var taken = new Taken { System = s, On = r, As = way, Name = path }; _taken[r.GetInstanceID()] = taken;
            if (way.As == Draw.Drops) { r.forceRenderingOff = true; return; }
            // Fire and sparks get no light from outside, so they are none of EffectLight's: they wear a copy of their material with our shader.
            if (way.As == Draw.Fire || way.As >= Draw.Glint && way.As <= Draw.Sparks) { taken.Theirs = m; r.sharedMaterial = taken.Instead = EffectLight.Copy(m); }
            else if (!EffectLight.Accept(r)) { _taken.Remove(r.GetInstanceID()); return; }
            taken.Was = new List<ParticleSystemVertexStream>(); r.GetActiveVertexStreams(taken.Was); r.SetActiveVertexStreams(Streams); var sheet = s.textureSheetAnimation; Series q = way.Series != null ? _series[way.Series] : default;
            _block.Clear(); r.GetPropertyBlock(_block); _block.SetVector(Set, new Vector4((int)way.As, q.First, Mathf.Max(1, q.Frames), way.Rounds)); _block.SetVector(More, new Vector4(way.Many > 0 ? way.Many : q.Widest, way.Body, way.Cover, way.As == Draw.Swarm || way.As == Draw.Grains ? way.Bubble : way.Round ? 1 : 0)); _block.SetVector(Tiles, sheet.enabled ? new Vector4(sheet.numTilesX, sheet.numTilesY) : new Vector4(1, 1)); r.SetPropertyBlock(_block);
        }
        private static float Scale(ParticleSystem s) { var m = s.main; return m.scalingMode == ParticleSystemScalingMode.Hierarchy ? s.transform.lossyScale.x : m.scalingMode == ParticleSystemScalingMode.Local ? s.transform.localScale.x : 1; }
        private static void Return(Taken t)
        {
            if (t.On == null) return; if (t.As.As == Draw.Drops) { t.On.forceRenderingOff = false; return; }
            if (t.Instead != null && t.On.sharedMaterial == t.Instead) t.On.sharedMaterial = t.Theirs;
            t.On.SetActiveVertexStreams(t.Was); t.On.GetPropertyBlock(_block); _block.SetVector(Set, new Vector4(0, 0, 1, 1)); t.On.SetPropertyBlock(_block);
        }
        internal static void PutBack() { if (!_on) return; _on = false; foreach (var t in _taken.Values) Return(t); _taken.Clear(); _met.Clear(); _count = 0; foreach (var j in _jets) if (j.Of != null) Show(j.Of, true); _jets.Clear(); }

        /// Before EffectLight gives materials their shader. True when that shader is another one than before.
        internal static bool Tick(bool on)
        {
            on &= Settings.FlatOn.On; if (on && _state >= 0 && _state < 3 && (_state > 0 || ExtraFiles.Effects == ExtraFiles.Pictures.Ready)) { Load(); on = _state == 3 || _state < 0; } if (!on) { bool was = _on; PutBack(); return was; }
            bool begin = !_on; _on = true; if (_block == null) _block = new MaterialPropertyBlock(); if (_state != 3 && _arrays.Count == 0) foreach (string slot in Slots.Values) _arrays[slot] = new Texture2DArray(1, 1, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave }; foreach (var a in _arrays) Shader.SetGlobalTexture(a.Key, a.Value); /* the shader wants something in each slot */ Shader.SetGlobalVector("_FlStrong", new Vector4(Settings.FlatWater, Settings.FlatSmoke, Settings.FlatBits, 1)); return begin;
        }
        /// After it: which systems are drawn anew, and the drops.
        internal static void Follow(Camera cam)
        {
            if (!_on) return; MaskWater.Follow(cam); float now = Time.unscaledTime; if (now >= _next || now < _next - 1) { _next = now + 0.25f; if (_met.Count > 4000) { _met.Clear(); _met.UnionWith(_taken.Keys); } foreach (var r in Particles.All) Take(r); }
            _count = 0; _gone.Clear();
            foreach (var p in _taken) { var t = p.Value; if (t.On == null || t.System == null) { _gone.Add(p.Key); continue; } if ((t.As.As == Draw.Drops || t.As.Drops) && t.On.enabled && t.On.gameObject.activeInHierarchy) Throw(t); }
            foreach (int id in _gone) { _taken.Remove(id); _met.Remove(id); }
            for (int i = _jets.Count - 1; i >= 0; i--) { var j = _jets[i]; if (j.Of == null || j.Seen < Time.frameCount - 2) { if (j.Of != null) Show(j.Of, true); _jets.RemoveAt(i); continue; } if (j.At.y < j.Ground) continue; for (int k = 0; k < JetParts && _count < MostSplashes; k++) _splashes[_count++] = new Splash { At = j.At, Size = 0.035f, Go = j.Go, Age = Time.time - j.Since + 1, Life = -j.Flight, Seed = (j.Of.GetInstanceID() & 0xffff) * 40 + k + 1, Water = j.Ground, Cover = 1 }; }
            if (_count == 0 || cam == null || Settings.FlatWater.Value <= 0) return;
            if (_buffer == null) { _buffer = new ComputeBuffer(MostSplashes, Marshal.SizeOf(typeof(Splash))); _drops = new Material(Plugin.Shader<Shader>("FlatDrops.shader")) { hideFlags = HideFlags.HideAndDontSave }; _drops.SetBuffer("_Splashes", _buffer); _drops.SetVector("_DropSet", new Vector4(DropsEach, 0)); }
            _buffer.SetData(_splashes, 0, 0, _count); UnityEngine.Graphics.DrawProcedural(_drops, new Bounds(cam.transform.position + cam.transform.forward * 3, Vector3.one * 2000), MeshTopology.Triangles, 6, _count * DropsEach, cam, null, ShadowCastingMode.Off, false, 0);
        }
        private static void Throw(Taken t)
        {
            int n = t.System.particleCount; if (n == 0) return; if (_read.Length < n) _read = new ParticleSystem.Particle[n * 2]; n = t.System.GetParticles(_read); var main = t.System.main; var place = main.simulationSpace == ParticleSystemSimulationSpace.Custom && main.customSimulationSpace != null ? main.customSimulationSpace : t.System.transform; bool world = main.simulationSpace == ParticleSystemSimulationSpace.World;
            float scale = Scale(t.System), ground = t.System.transform.position.y; if (main.simulationSpace == ParticleSystemSimulationSpace.World) ground = Mathf.Min(ground, _read[0].position.y); ground -= 0.1f;
            for (int i = 0; i < n; i++)
            {
                float size = _read[i].GetCurrentSize(t.System) * scale; if (size <= 0) continue; var at = _read[i].position; var go = _read[i].totalVelocity; if (!world) { at = place.TransformPoint(at); go = place.TransformVector(go); } int times = Mathf.Clamp(Mathf.CeilToInt(size), 1, 6); uint seed = _read[i].randomSeed;
                for (int k = 0; k < times && _count < MostSplashes; k++) _splashes[_count++] = new Splash { At = at, Size = size, Go = go, Age = _read[i].startLifetime - _read[i].remainingLifetime, Life = _read[i].startLifetime, Seed = ((seed * 16807u + (uint)k * 7919u) % 1000003u) + 1, Water = ground, Cover = 1 };
            }
        }

        // ---- Our own pictures ----
        private static readonly Dictionary<string, Texture2DArray> _arrays = new Dictionary<string, Texture2DArray>(); private static readonly Dictionary<string, Series> _series = new Dictionary<string, Series>(); private static readonly Dictionary<string, string> Slots = new Dictionary<string, string> { { "fine", "_FlFine" }, { "fine-move", "_FlFineMove" }, { "soft", "_FlSoft" }, { "soft-more", "_FlSoftMore" }, { "soft-move", "_FlSoftMove" } };
        private class Sheet { public string Name; public int Width, Sizes, Frames, Bytes; public long At; public TextureFormat Format; public Texture2D Step; public Texture2DArray To; }
        private static readonly List<Sheet> _sheets = new List<Sheet>(); private static Task<byte[]> _reading; private static byte[] _file; private static int _state, _sheet, _frame; private static long _bytes; private static string _failed; // 0 nothing, 1 reading, 2 going to the card, 3 there, -1 failed
        private static void Load()
        {
            if (_state < 0) return;
            try
            {
                if (_state == 0) { string path = Path.Combine(Path.GetDirectoryName(typeof(Flat).Assembly.Location), FileName); _state = 1; _reading = Task.Run(() => File.ReadAllBytes(path)); return; }
                if (_state == 1) { if (!_reading.IsCompleted) return; _file = _reading.Result; _reading = null; Table(); _state = 2; return; }
                for (int n = 0; n < 4; n++) // a few per frame, so that nothing jerks
                {
                    var s = _sheets[_sheet]; if (s.Step == null) { s.Step = new Texture2D(s.Width, s.Width, s.Format, s.Sizes, true) { hideFlags = HideFlags.HideAndDontSave }; s.To = new Texture2DArray(s.Width, s.Width, s.Frames, s.Format, s.Sizes, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, name = "Photic " + s.Name }; s.To.Apply(false, true); }
                    var pin = GCHandle.Alloc(_file, GCHandleType.Pinned); try { s.Step.LoadRawTextureData((IntPtr)(pin.AddrOfPinnedObject().ToInt64() + s.At + (long)_frame * s.Bytes), s.Bytes); } finally { pin.Free(); }
                    s.Step.Apply(false, false); UnityEngine.Graphics.CopyTexture(s.Step, 0, s.To, _frame);
                    if (++_frame < s.Frames) continue; _frame = 0; UnityEngine.Object.Destroy(s.Step); _arrays[Slots[s.Name]] = s.To; if (++_sheet < _sheets.Count) continue;
                    _bytes = _file.Length; _file = null; _state = 3; Plugin.Log.LogInfo($"Pictures of the effects loaded: {_bytes / 1e6f:0.0} MB"); return;
                }
            }
            catch (Exception e) { _state = -1; _file = null; _failed = (e.InnerException ?? e).Message; Plugin.Log.LogError("The pictures of the effects could not be loaded, the game's own stay: " + _failed); }
        }
        private static void Table()
        {
            int length = BitConverter.ToInt32(_file, 10); long at = 14 + length; var c = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string line in Encoding.ASCII.GetString(_file, 14, length).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.Split(' ');
                if (p[0] == "array") { var s = new Sheet { Name = p[1], Format = p[2] == "7" ? TextureFormat.BC7 : TextureFormat.BC5, Width = int.Parse(p[3]), Sizes = int.Parse(p[4]), Frames = int.Parse(p[5]), At = at }; for (int i = 0, w = s.Width; i < s.Sizes; i++, w /= 2) s.Bytes += w * w; at += (long)s.Bytes * s.Frames; _sheets.Add(s); } // both formats: one byte for each pixel
                else if (p[0] == "series") _series[p[1]] = new Series { Array = p[2], First = int.Parse(p[3]), Frames = int.Parse(p[4]), Widest = float.Parse(p[5], c) };
            }
            if (at != _file.LongLength) throw new Exception($"photic.pictures has {_file.LongLength} bytes, not {at}"); foreach (string n in Slots.Keys) if (!_sheets.Exists(s => s.Name == n)) throw new Exception("photic.pictures lacks " + n);
        }
    }
}
