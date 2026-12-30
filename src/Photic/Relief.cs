using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UWE; using Math = System.Math;
using WorldStreaming;

namespace Photic
{
    /// Terrain with real depth. Near the camera our own shaders (Relief.shader) split the triangles of the ground and move them to the height of its texture. The heights are worked out from the
    /// game's bump maps on the player's graphics card (Relief.compute). The game lays several layers of ground over the same triangles, and each corner only knows how strong its own layer is.
    /// Here every corner also gets the strengths of all the others, so all layers move alike.
    public static class Relief
    {
        private const int Size = 256, Slices = 128, Around = 8; // points of a height map, how many fit, kinds of ground a corner can have (at most seven faces meet there) and the place behind them
        // Every corner has a list of its own kinds of ground, not the first eight of its block: 16 bits each, the kind and its strength (0 to Whole). Two blocks that share a corner see the same faces
        // there, so they write the same list and move it to the same place. The last 16 bits: which way it moves, when that is not its normal (see Rim).
        private struct Mix { public uint A, B, C, D; }
        private const int Whole = 240; // half, thirds, quarters, fifths and sixths of it are whole numbers, so nothing is rounded one way in this block and the other way in the next
        private struct Kind { public Vector4 Map, Cap; }
        private static readonly ConcurrentDictionary<MeshBuffer, Mix[]> _mixes = new ConcurrentDictionary<MeshBuffer, Mix[]>(); private static readonly ConcurrentBag<Mix[]> _spare = new ConcurrentBag<Mix[]>();
        [ThreadStatic] private static Dictionary<Vector3, int> _places; [ThreadStatic] private static Mix[] _all; [ThreadStatic] private static float[] _left; [ThreadStatic] private static int[] _count;
        private static AccessTools.FieldRef<VoxelandVisualMeshSimplifier, MeshBuffer[]> _built; private static AccessTools.FieldRef<MeshBuffer, MeshBufferPools> _pools;
        private static VertexAttributeDescriptor[] _layout;

        internal static void Install(Harmony h)
        {
            _built = AccessTools.FieldRefAccess<VoxelandVisualMeshSimplifier, MeshBuffer[]>("builtLayers"); _pools = AccessTools.FieldRefAccess<MeshBuffer, MeshBufferPools>("pools");
            _layout = new[] { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0), new VertexAttributeDescriptor(VertexAttribute.Normal), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.UInt32, 4, 1) };
            HarmonyMethod Ours(string name) => new HarmonyMethod(typeof(Relief), name); var maker = typeof(VoxelandVisualMeshSimplifier);
            foreach (var name in new[] { "ComputerLayersPhase1", "ComputeLayersPhase1NoSimplify" }) h.Patch(AccessTools.Method(maker, name), postfix: Ours(nameof(Built)));
            h.Patch(AccessTools.Method(maker, "BuildLayerObjects", new[] { typeof(IVoxelandChunk2), typeof(IVoxelandChunkInfo), typeof(bool), typeof(int), typeof(TerrainPoolManager) }), prefix: Ours(nameof(Dressing)), postfix: Ours(nameof(Dressed)));
            h.Patch(AccessTools.Method(typeof(MeshBuffer), "Upload"), prefix: Ours(nameof(Upload))); h.Patch(AccessTools.Method(typeof(MeshBuffer), "Clear"), prefix: Ours(nameof(Cleared)));
            h.Patch(AccessTools.Method(typeof(ClipmapChunk), "OnReturnToPool"), prefix: Ours(nameof(Left)));
        }

        // ---- What every corner needs to know. Runs on the game's own worker threads, right after they made the layers. ----
        private static void Built(VoxelandVisualMeshSimplifier __instance, IVoxelandChunk chunk)
        {
            try
            {
                if (chunk.downsamples != 0 || chunk.skipHiRes) return; // only the finest shape, which is what lies near the camera
                var layers = _built(__instance); var types = chunk.usedTypes; if (types.Count == 0 || layers[0] == null || layers[0].layerVertices == null) return;
                int n = layers[0].numVerts; var places = _places ?? (_places = new Dictionary<Vector3, int>()); places.Clear(); if (_all == null || _all.Length < n) { _all = new Mix[n + n / 2]; _left = new float[_all.Length]; _count = new int[_all.Length]; }
                for (int v = 0; v < n; v++) { _all[v] = default; _left[v] = 1; _count[v] = 0; places[layers[0].layerVertices[v].position] = v; }
                for (int k = 1; k < types.Count; k++)
                {
                    var l = layers[k]; if (l == null || l.layerVertices == null) continue;
                    for (int v = 0; v < l.numVerts; v++)
                    {
                        var c = l.layerVertices[v]; int strong = Mathf.RoundToInt(c.uv.x * Whole); if (strong <= 0 || !places.TryGetValue(c.position, out int at) || _count[at] >= Around - 1) continue;
                        Set(ref _all[at], _count[at]++, types[k].num, strong); _left[at] -= c.uv.x;
                    }
                }
                for (int v = 0; v < n; v++) { int strong = Mathf.RoundToInt(_left[v] * Whole); if (_count[v] == 0) strong = Whole; if (strong > 8 && _count[v] < Around - 1) Set(ref _all[v], _count[v], types[0].num, strong); } // the lowest layer is painted everywhere; its share is what the others leave
                Rim(chunk.ws, places);
                for (int k = 0; k < types.Count; k++)
                {
                    var l = layers[k]; if (l == null || l.layerVertices == null || l.numVerts == 0) continue;
                    if (!_spare.TryTake(out var mix) || mix.Length < l.numVerts) mix = new Mix[Mathf.NextPowerOfTwo(l.numVerts)];
                    for (int v = 0; v < l.numVerts; v++) mix[v] = places.TryGetValue(l.layerVertices[v].position, out int at) ? _all[at] : _all[0];
                    _mixes[l] = mix;
                }
            }
            catch (Exception e) { if (!_told) { _told = true; Plugin.Log.LogError("Terrain depth, on a worker: " + e); } }
        }
        private static bool _told;
        private static void Set(ref Mix m, int k, int kind, int strong) => Put(ref m, k, (uint)(kind & 255) | (uint)strong << 8);
        private static void Put(ref Mix m, int k, uint value) { value <<= (k & 1) * 16; switch (k >> 1) { case 0: m.A |= value; break; case 1: m.B |= value; break; case 2: m.C |= value; break; default: m.D |= value; break; } }
        // The normals of a corner that two blocks share differ by up to 2 degrees, because the game smooths the shape and each block lacks other neighbours for that. Before the smoothing both have the same
        // faces, so a corner at the border moves along the normal from there.
        private static void Rim(VoxelandChunkWorkspace ws, Dictionary<Vector3, int> places)
        {
            foreach (var v in ws.verts)
            {
                if (!v.ComputeIsOnChunkBorder() || !places.TryGetValue(v.pos, out int at)) continue; var n = Vector3.zero;
                foreach (var f in v.adjFaces) if (f != null) n += Vector3.Cross(Rough(f.verts[0]) - Rough(f.verts[4]), Rough(f.verts[2]) - Rough(f.verts[6])).normalized;
                float sum = Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z); if (sum < 1e-3f) continue; n /= sum; float x = n.x, y = n.z; if (n.y < 0) { x = (1 - Mathf.Abs(n.z)) * (n.x < 0 ? -1 : 1); y = (1 - Mathf.Abs(n.x)) * (n.z < 0 ? -1 : 1); }
                Put(ref _all[at], Around - 1, (uint)(1 + Mathf.RoundToInt((x * 0.5f + 0.5f) * 254)) | (uint)(1 + Mathf.RoundToInt((y * 0.5f + 0.5f) * 254)) << 8);
            }
        }
        private static Vector3 Rough(VoxelandChunk.VoxelandVert v) => v.pos - v.relaxed; // the finest level is smoothed at full strength
        private static void Cleared(MeshBuffer __instance) { if (_mixes.TryRemove(__instance, out var mix) && _spare.Count < 64) _spare.Add(mix); }

        // The game's own way of handing a shape over, with one more stream.
        private static bool Upload(MeshBuffer __instance, Mesh m)
        {
            if (__instance.numVerts == 0 || __instance.layerVertices == null || !_mixes.TryGetValue(__instance, out var mix)) return true;
            const MeshUpdateFlags quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontResetBoneBounds | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontRecalculateBounds; var pools = _pools(__instance); int n = __instance.numVerts;
            if (Kept != null) Kept[m.GetInstanceID()] = System.Array.ConvertAll(mix, x => (x.A, x.B, x.C, x.D));
            m.SetVertexBufferParams(n, _layout); m.SetVertexBufferData(pools.terrainLayerVertices.buffer, __instance.layerVertices.Offset, 0, n, 0, quiet); m.SetVertexBufferData(mix, 0, 0, n, 1, quiet);
            m.SetIndexBufferParams(__instance.numTris, IndexFormat.UInt16); m.SetIndexBufferData(pools.indices.buffer, __instance.triangles.Offset, 0, __instance.numTris, quiet);
            m.subMeshCount = 1; m.SetSubMesh(0, new SubMeshDescriptor(0, __instance.numTris) { vertexCount = n }, quiet); var b = __instance.bounds; b.Expand(0.5f); m.bounds = b; m.MarkModified(); return false;
        }

        // ---- Which pieces of ground wear our shader ----
        private struct Worn { public Renderer On; public Material Game, Deep, Flat; } // Deep: only near the camera, where every corner knows all layers
        private static readonly Dictionary<int, Material> _flat = new Dictionary<int, Material>(); private static Shader _far; private static int _deep; private static bool _vary;
        private static void Wear(in Worn w) { var m = _on && w.Deep != null ? w.Deep : _vary ? w.Flat : w.Game; if (w.On.sharedMaterial != m) w.On.sharedMaterial = m; }
        private static readonly Dictionary<int, Worn> _worn = new Dictionary<int, Worn>(); private static readonly Dictionary<int, Material> _ours = new Dictionary<int, Material>(); private static readonly List<int> _dead = new List<int>();
        private static bool _knows;
        private static void Dressing(VoxelandVisualMeshSimplifier __instance) { var l = _built(__instance); _knows = l != null && l.Length > 0 && l[0] != null && _mixes.ContainsKey(l[0]); }
        private static void Dressed(IVoxelandChunk2 chunk, IVoxelandChunkInfo info)
        {
            bool deep = _knows; _knows = false; if (!Prepare()) return;
            if (deep) foreach (var t in info.usedTypes) Learn(t.num, info.land.types[t.num]);
            foreach (var r in chunk.hiRenders)
            {
                var m = r.sharedMaterial; if (m == null) continue; var flat = Ours(m, _flat, _far); if (flat == null) continue; int id = r.GetInstanceID();
                if (_worn.TryGetValue(id, out var old) && old.Deep != null) _deep--; var w = new Worn { On = r, Game = m, Deep = deep ? Ours(m, _ours, _shader) : null, Flat = flat }; if (deep) _deep++; _worn[id] = w; Wear(w);
            }
        }
        private static void Left(ClipmapChunk __instance) { foreach (var r in __instance.hiRenders) if (r != null && _worn.TryGetValue(r.GetInstanceID(), out var w)) { r.sharedMaterial = w.Game; if (w.Deep != null) _deep--; _worn.Remove(r.GetInstanceID()); } }
        /// Whether a material is one of ours for the ground.
        internal static bool Is(Material m) => _shader != null && (m.shader == _shader || m.shader == _far);
        private static Material Ours(Material m, Dictionary<int, Material> made, Shader shader)
        {
            if (made.TryGetValue(m.GetInstanceID(), out var o)) return o; string s = m.shader.name; bool capped = s == "UWE/Terrain/Triplanar with Capping", flows = s == "UWE/Terrain/TriplanarLavaFlow";
            // All layers of a block have to be ours or none: another shader rounds the place of a corner differently, and then chance decides which layer is seen (KI-88). The game has only these three.
            if (!capped && !flows && s != "UWE/Terrain/Triplanar") { Plugin.Log.LogWarning($"Terrain depth: ground {m.name} has an unknown shader, {s}"); return made[m.GetInstanceID()] = null; }
            o = new Material(m) { name = m.name, hideFlags = HideFlags.HideAndDontSave }; int queue = m.renderQueue; o.shader = shader; o.renderQueue = queue; if (capped) o.EnableKeyword("CAPPED"); if (flows) o.EnableKeyword("FLOWS"); RawShine.Copied(m, o); return made[m.GetInstanceID()] = o;
        }

        // ---- The heights ----
        private static Shader _shader; private static ComputeShader _maker; private static RenderTexture _heights; private static ComputeBuffer _kinds, _sums; private static readonly Kind[] _table = new Kind[256]; private static readonly bool[] _known = new bool[256];
        private static readonly Dictionary<int, int> _slices = new Dictionary<int, int>(); private struct Order { public Texture From; public int Slice; } private static readonly Queue<Order> _orders = new Queue<Order>(); private static bool _changed, _on, _failed;
        private static readonly RenderTexture[] _step = new RenderTexture[2]; private static RenderTexture _done;
        private static bool Prepare()
        {
            if (_shader != null) return true; if (_failed) return false; _shader = Plugin.Shader<Shader>("Relief.shader"); _far = Plugin.Shader<Shader>("ReliefFar.shader"); _maker = Plugin.Shader<ComputeShader>("Relief.compute"); if (_shader == null || !_shader.isSupported || _far == null || !_far.isSupported || _maker == null) { _failed = true; _shader = null; Plugin.Log.LogError("Terrain depth: its shaders do not work here"); return false; }
            _heights = new RenderTexture(Size, Size, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear) { dimension = TextureDimension.Tex2DArray, volumeDepth = Slices, useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat, name = "Photic terrain heights", hideFlags = HideFlags.HideAndDontSave }; _heights.Create();
            _done = new RenderTexture(Size, Size, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear) { useMipMap = true, autoGenerateMips = false, enableRandomWrite = true, name = "Photic terrain height", hideFlags = HideFlags.HideAndDontSave }; _done.Create();
            for (int i = 0; i < 2; i++) { _step[i] = new RenderTexture(Size, Size, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { enableRandomWrite = true, name = "Photic terrain height, on the way", hideFlags = HideFlags.HideAndDontSave }; _step[i].Create(); }
            for (int i = 0; i < 256; i++) _table[i] = new Kind { Map = new Vector4(-1, -1, 1, 1) }; _kinds = new ComputeBuffer(256, 32); _kinds.SetData(_table); _sums = new ComputeBuffer(1, 4);
            Shader.SetGlobalBuffer("_ReliefKinds", _kinds); Shader.SetGlobalTexture("_ReliefHeights", _heights); Tell(); return true;
        }
        private static void Learn(int num, VoxelandBlockType type)
        {
            if (_known[num] || type == null) return; var m = type.opaqueMaterial != null ? type.opaqueMaterial : type.material; if (m == null) return; _known[num] = true; string s = m.shader.name; float F(string name, float other) => m.HasProperty(name) ? m.GetFloat(name) : other;
            if (s == "UWE/Terrain/Triplanar") { _table[num] = new Kind { Map = new Vector4(-1, -1, F("_TriplanarScale", 0.1f), 0), Cap = new Vector4(0, 0, 0, F("_TriplanarBlendRange", 2)) }; Ask(num, 0, m.GetTexture("_BumpMap")); }
            else if (s == "UWE/Terrain/Triplanar with Capping")
            {
                _table[num] = new Kind { Map = new Vector4(-1, -1, F("_SideScale", 0.1f), F("_CapScale", 0.1f)), Cap = new Vector4(F("_CapBorderBlendRange", 0.1f), F("_CapBorderBlendOffset", 0), F("_CapBorderBlendAngle", 1), F("_TriplanarBlendRange", 2)) };
                Ask(num, 0, m.GetTexture("_SideBumpMap")); Ask(num, 1, m.GetTexture("_CapBumpMap"));
            }
            else _table[num].Map.x = -2; // flowing lava stays flat, and what lies on it too
            _changed = true;
        }
        private static void Ask(int num, int part, Texture bump)
        {
            if (bump == null) return; int id = bump.GetInstanceID();
            if (!_slices.TryGetValue(id, out int slice)) { slice = _slices.Count; if (slice >= Slices) return; _slices[id] = slice; _orders.Enqueue(new Order { From = bump, Slice = slice }); }
            _waiting.Add(new Vector3Int(num, part, slice));
        }
        private static readonly List<Vector3Int> _waiting = new List<Vector3Int>(); private static int _finished;
        private static CommandBuffer _c;
        private static void Make(Order o)
        {
            var c = _c ?? (_c = new CommandBuffer { name = "Photic terrain heights" }); c.Clear(); int from = 0; c.SetComputeTextureParam(_maker, 1, "_Bump", o.From);
            for (int size = 8; size <= Size; size *= 2)
            {
                int g = size / 8; c.SetComputeIntParam(_maker, "_Size", size); c.SetComputeFloatParam(_maker, "_Lod", Mathf.Max(0, Mathf.Log((float)Mathf.Max(o.From.width, o.From.height) / size, 2)));
                c.SetComputeTextureParam(_maker, 0, "_In", _step[from]); c.SetComputeTextureParam(_maker, 0, "_Out", _step[1 - from]); c.DispatchCompute(_maker, 0, g, g, 1); from = 1 - from;
                for (int i = 0; i < 40; i++) { c.SetComputeTextureParam(_maker, 1, "_In", _step[from]); c.SetComputeTextureParam(_maker, 1, "_Out", _step[1 - from]); c.DispatchCompute(_maker, 1, g, g, 1); from = 1 - from; }
            }
            _zero[0] = 0; _sums.SetData(_zero); c.SetComputeBufferParam(_maker, 2, "_Sums", _sums); c.SetComputeTextureParam(_maker, 2, "_In", _step[from]); c.DispatchCompute(_maker, 2, Size / 8, Size / 8, 1);
            c.SetComputeBufferParam(_maker, 3, "_Sums", _sums); c.SetComputeTextureParam(_maker, 3, "_In", _step[from]); c.SetComputeTextureParam(_maker, 3, "_Out", _done); c.DispatchCompute(_maker, 3, Size / 8, Size / 8, 1); c.GenerateMips(_done);
            for (int mip = 0; mip < _done.mipmapCount; mip++) c.CopyTexture(_done, 0, mip, _heights, o.Slice, mip); UnityEngine.Graphics.ExecuteCommandBuffer(c);
        }
        private static readonly int[] _zero = new int[1];

        /// Once a frame.
        internal static void Tick(Camera cam)
        {
            NativeRays.PoolMemory(Settings.Pooled.On); if (_shader == null) return; bool on = Settings.ReliefOn.On && Settings.Mode.Int > 0, vary = Settings.VaryOn.On && Settings.Mode.Int > 0;
            if (_orders.Count > 0) { var o = _orders.Dequeue(); if (o.From != null) Make(o); _finished = o.Slice + 1; }
            for (int i = _waiting.Count - 1; i >= 0; i--) { var w = _waiting[i]; if (w.z >= _finished) continue; if (w.y == 0) _table[w.x].Map.x = w.z; else _table[w.x].Map.y = w.z; _waiting.RemoveAt(i); _changed = true; }
            if (_changed) { _changed = false; _kinds.SetData(_table); }
            if (on != _on || vary != _vary) { _on = on; _vary = vary; _dead.Clear(); _deep = 0; foreach (var w in _worn) if (w.Value.On == null) _dead.Add(w.Key); else { Wear(w.Value); if (w.Value.Deep != null) _deep++; } foreach (int id in _dead) _worn.Remove(id); }
            _eye = cam.transform.position; _perRadian = cam.pixelHeight / (2 * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)) / Settings.ReliefFine; Tell();
        }
        private static Vector3 _eye; private static float _perRadian = 100;
        internal const float Ends = 34;
        private static void Tell() { Shader.SetGlobalVector("_Vary", new Vector4(_vary ? 1 : 0, 0, 0, 0)); Shader.SetGlobalFloat("_ReliefDark", Settings.ReliefDepth > 0 ? Settings.ReliefDark : 0); Shader.SetGlobalVector("_Relief", new Vector4(Settings.ReliefDepth, 0.16f * Mathf.Max(Settings.ReliefDepth, 0.01f), 20, Ends)); Shader.SetGlobalVector("_ReliefEye", new Vector4(_eye.x, _eye.y, _eye.z, _perRadian)); }
        /// Is any ground moved at the moment? Then light starts from where the flat ground is, see gi.hlsl.
        internal static bool Active => _on && _deep > 0 && Settings.ReliefDepth > 0;
        internal static bool Flows(Material m) => m.shader.name == "UWE/Terrain/TriplanarLavaFlow" || Is(m) && m.IsKeywordEnabled("FLOWS");
        /// Is every patch of ground shifted? Then rays have to look at the same place in its texture.
        internal static bool Varied => _vary;
        /// For tests: when not null, what every corner of a shape was given.
        public static Dictionary<int, (uint, uint, uint, uint)[]> Kept;
        /// For tests.
        public static string Info => $"{_worn.Count} pieces of ground, {_deep} of them with depth, {_ours.Count} materials, {_slices.Count} height maps, {_orders.Count} waiting, {(_on ? "on" : "off")}";
    }
}
