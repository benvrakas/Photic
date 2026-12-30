using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using WorldStreaming;

namespace Photic
{
    /// The map of loose sediment. Each block of 160 m is worked out once from the player's own terrain files (SedimentBaker.cs) and kept in Photic's folder; after that it is only read.
    /// Another map (other files, or files a map mod hands the game) gets its own: every block belongs to the very files it was made from.
    /// It changes in one other case: when the Terraforming mod digs. Then the place and what can slide from there is done again from the terrain in memory, and only what came out different is kept, per save and apart from the
    /// first bake. Without that mod none of this is hooked up. Everything slow happens on one thread of its own; the main thread copies some terrain (after digging) and hands finished data to the card.
    public static class Sediment
    {
        private const int Box = 64, Block = SedimentBaker.Block, Halo = SedimentBaker.Halo, Format = 2, Coarse = Box / 4; // metres around the player that the card knows; its colours are in cells of 4 m
        private sealed class Ground { public uint[] First; public byte[] Kinds; public ulong Map; public Dictionary<int, byte> Changed; } // x, z, y, amount in a byte each; the kind of ground of each; see Map(). Changed: what digging made different; the key is x | z << 8 | y << 16
        private sealed class Dig { public Int3 Middle; public int Size; public Int3 Low, High; public List<(Int3 at, byte[] raw)> Trees; }

        // ---- What the thread owns ----
        private static readonly Dictionary<Int3, Ground> _blocks = new Dictionary<Int3, Ground>(); private static SedimentBaker _baker; private static readonly HashSet<Int3> _toKeep = new HashSet<Int3>();
        // ---- What both use ----
        private static readonly ConcurrentQueue<Action> _jobs = new ConcurrentQueue<Action>(); private static readonly AutoResetEvent _wake = new AutoResetEvent(false); private static Thread _thread; private static readonly ConcurrentQueue<Dig> _larger = new ConcurrentQueue<Dig>();
        private static IntPtr _data; private static volatile int _state; private static Int3 _dataAt; // 0: nothing, 1: the thread fills it, 2: ready for the card
        private static volatile int _version, _busy; private static string _files, _dug, _save; private static BatchOctreesStreamer _reader; private static readonly Dictionary<Int3, string> _from = new Dictionary<Int3, string>(); private static int _world;
        // ---- What the main thread owns ----
        private static Int3 _given = new Int3(int.MinValue), _origin; private static int _givenVersion = -1; private static bool _hooked; private static BatchOctreesStreamer _streamer; private static readonly HashSet<Int3> _asked = new HashSet<Int3>();
        private static readonly List<Int3.Bounds> _edits = new List<Int3.Bounds>(); private static float _edited, _saveAt = -1;
        private static AccessTools.FieldRef<Octree, NativeArray<byte>> _tree; private static AccessTools.FieldRef<BatchOctreesStreamer, string> _path;

        /// For tests: blocks worked out for the first time, blocks read from disk, digs done again, cells that digging changed, times the card got new data, blocks whose changes were read back, blocks compared with the first bake because they were not; the longest the main thread was held up, in ms.
        public static int Baked, Read, Redone, Changed, Sent, Recalled, Compared; public static double Longest, BakeMs, RedoMs; public static bool Hooked => _hooked; public static bool Idle => _busy == 0 && _jobs.IsEmpty && _edits.Count == 0 && _larger.IsEmpty && _saveAt < 0;
        public static string State => $"sediment: {Baked} blocks worked out, {Read} read, {Redone} digs redone, {Changed} cells changed, given to the card {Sent} times, main thread at most {Longest:0.00} ms, a block takes {BakeMs:0} ms, a dig {RedoMs:0} ms{(_hooked ? ", watching Terraforming" : "")}";
        private static string Folder => Path.Combine(Settings.Folder, "sediment");

        private static void Do(Action what) { Interlocked.Increment(ref _busy); _jobs.Enqueue(what); if (_thread == null) { _thread = new Thread(Work) { IsBackground = true, Priority = System.Threading.ThreadPriority.Lowest, Name = "Photic sediment" }; _thread.Start(); } _wake.Set(); }
        private static void Work()
        {
            while (true)
            {
                if (!_jobs.TryDequeue(out var job)) { _wake.WaitOne(); continue; }
                try { job(); } catch (Exception e) { Plugin.Log.LogWarning("sediment: " + e); } finally { Interlocked.Decrement(ref _busy); }
            }
        }

        // ---- Main thread ----
        /// Once per frame while there is moving silt.
        internal static unsafe void Fill(ref NativeRays.Volume v, Vector3 eye)
        {
            v.NewSediment = IntPtr.Zero; var world = LargeWorldStreamer.main; if (world == null || !world.IsReady() || world.streamerV2 == null || world.streamerV2.octreesStreamer == null) { return; }
            long start = System.Diagnostics.Stopwatch.GetTimestamp(); if (_streamer != world.streamerV2.octreesStreamer) Enter(world);
            var at = world.land.transform.InverseTransformPoint(eye); var here = new Int3(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y), Mathf.FloorToInt(at.z));
            if (_hooked) Digging(world);
            if (_state == 2)
            {
                v.NewSediment = _data; fixed (int* to = v.NewSedimentAt) { to[0] = _dataAt.x + _origin.x; to[1] = _dataAt.y + _origin.y; to[2] = _dataAt.z + _origin.z; to[3] = 1; }
                _state = 0; Sent++; // copied before the next frame starts
            }
            else if (_state == 0)
            {
                var middle = new Int3(here.x & ~7, here.y & ~7, here.z & ~7); bool moved = Mathf.Abs(here.x - _given.x) > 9 || Mathf.Abs(here.y - _given.y) > 9 || Mathf.Abs(here.z - _given.z) > 9;
                if (moved)
                    for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) { var b = Int3.FloorDiv(middle + new Int3(x, y, z) * 56, Block); if (_asked.Add(b)) Do(() => Get(b)); }
                if (moved || _givenVersion != _version) { _given = middle; _givenVersion = _version; _state = 1; int w = _world; Do(() => Compose(middle - new Int3(Box / 2), w)); }
            }
            Longest = Math.Max(Longest, (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }
        /// A world has loaded, or another one.
        private static unsafe void Enter(LargeWorldStreamer world)
        {
            _streamer = world.streamerV2.octreesStreamer; if (_data == IntPtr.Zero) _data = Marshal.AllocHGlobal(Box * Box * Box + Coarse * Coarse * Coarse * 4);
            _path = _path ?? AccessTools.FieldRefAccess<BatchOctreesStreamer, string>("path"); var o = world.land.transform.position; _origin = new Int3(Mathf.RoundToInt(o.x), Mathf.RoundToInt(o.y), Mathf.RoundToInt(o.z));
            if ((o - new Vector3(_origin.x, _origin.y, _origin.z)).sqrMagnitude > 1e-4f || world.land.transform.lossyScale != Vector3.one) Plugin.Log.LogWarning($"sediment: the terrain is at {o}, scale {world.land.transform.lossyScale}");
            if (_baker == null)
            {
                // Which kind of ground each number stands for, level and steep.
                var table = AccessTools.Field(typeof(MaterialDatabase), "blocks").GetValue(null) as Dictionary<byte, List<BlockTypeClassification>>; float[] flat = new float[256], steep = new float[256];
                for (int t = 0; t < 256; t++) { string Kind(float slope) => table != null && table.TryGetValue((byte)t, out var all) ? all.FirstOrDefault(c => c.ContainsInclination(slope))?.material : null; flat[t] = SedimentBaker.Loose(Kind(10)); steep[t] = SedimentBaker.Loose(Kind(60)); }
                _baker = new SedimentBaker(flat, steep);
            }
            LearnColors(world.land.types); Hook(); string files = _path(_streamer), dug = _hooked ? Path.Combine(world.tmpPathPrefix, "CompiledOctreesCache") : null, save = _hooked ? SaveName() : null; _asked.Clear(); _edits.Clear(); while (_larger.TryDequeue(out _)) { } _given = new Int3(int.MinValue / 2); _saveAt = -1; int n = ++_world; var reader = _streamer;
            Do(() => { _blocks.Clear(); _toKeep.Clear(); _from.Clear(); _reader = reader; _files = files; _dug = dug; _save = save; _version++; });
        }

        // ---- The colour of the ground. ----
        internal static readonly Vector3 Sand = new Vector3(0.62f, 0.54f, 0.42f); // also in volume.hlsl
        private static volatile Vector3[] _dust; private static readonly Vector3 Eye = new Vector3(0.2126f, 0.7152f, 0.0722f);
        /// For tests: material, average colour of the ground and colour of its dust, for each kind.
        public static readonly List<string> Colors = new List<string>();
        /// The average colour of what lies on top of each kind of ground, once per world: every texture is drawn 8 x 8 points small and read back a few frames later.
        private static void LearnColors(VoxelandBlockType[] types)
        {
            if (types == null) return; const int side = 8, row = 16; var tiles = new Dictionary<Texture, int>(); var of = new (int tile, Vector3 tint, string name)[256]; var was = RenderTexture.active;
            var small = new RenderTexture(side, side, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); var all = new RenderTexture(side * row, side * row, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); all.Create();
            for (int t = 0; t < 256; t++)
            {
                of[t].tile = -1; var type = t < types.Length ? types[t] : null; var m = type == null ? null : type.opaqueMaterial != null ? type.opaqueMaterial : type.material; if (m == null) continue;
                bool capped = m.HasProperty("_CapTexture"); string map = capped ? "_CapTexture" : "_MainTex", tint = capped ? "_CapColor" : "_Color"; var from = m.HasProperty(map) ? m.GetTexture(map) : null; if (from == null) continue;
                if (!tiles.TryGetValue(from, out int tile)) { tile = tiles.Count; if (tile >= row * row) continue; tiles[from] = tile; Graphics.Blit(from, small); Graphics.CopyTexture(small, 0, 0, 0, 0, side, side, all, 0, 0, tile % row * side, tile / row * side); }
                var c = m.HasProperty(tint) ? m.GetColor(tint).linear : Color.white; of[t] = (tile, new Vector3(c.r, c.g, c.b), m.name);
            }
            RenderTexture.active = was; small.Release(); UnityEngine.Rendering.AsyncGPUReadback.Request(all, 0, TextureFormat.RGBAHalf, r =>
            {
                all.Release(); if (r.hasError) { Plugin.Log.LogWarning("sediment: the colours of the ground could not be read; silt stays brown"); return; }
                var raw = r.GetData<ushort>(); var dust = new Vector3[256]; Colors.Clear();
                for (int t = 0; t < 256; t++)
                {
                    int tile = of[t].tile; if (tile < 0) continue; var sum = Vector3.zero;
                    for (int y = 0; y < side; y++) for (int x = 0; x < side; x++) { int i = (tile % row * side + x + (tile / row * side + y) * side * row) * 4; sum += new Vector3(Mathf.HalfToFloat(raw[i]), Mathf.HalfToFloat(raw[i + 1]), Mathf.HalfToFloat(raw[i + 2])); }
                    var ground = Vector3.Scale(sum / (side * side), of[t].tint); dust[t] = AsDust(ground); Colors.Add($"{t} {of[t].name}: ground {ground.x:0.000} {ground.y:0.000} {ground.z:0.000}, dust {dust[t].x:0.00} {dust[t].y:0.00} {dust[t].z:0.00}");
                }
                Do(() => { _dust = dust; _version++; });
            });
        }
        /// Fine dust has the hue of its ground, but is paler, and about as bright as the brown it replaces: black smoke would hide lamps, and white would dazzle.
        private static Vector3 AsDust(Vector3 ground)
        {
            float light = Vector3.Dot(ground, Eye); if (light < 1e-4f) return Vector3.zero; float bright = Vector3.Dot(Sand, Eye) * Mathf.Clamp(Mathf.Pow(light / 0.2f, 0.3f), 0.7f, 1.1f);
            var c = Vector3.Lerp(Vector3.one, ground / light, 0.8f) * bright; float most = Mathf.Max(c.x, Mathf.Max(c.y, c.z)); return most > 0.85f ? Vector3.Lerp(Vector3.one * bright, c, (0.85f - bright) / (most - bright)) : c;
        }
        /// The colour of dust from the ground at a place in the world, for the simple clouds.
        internal static Vector3 DustAt(Vector3 at)
        {
            var dust = _dust; var world = LargeWorldStreamer.main; if (dust == null || Settings.SiltGround <= 0 || world == null || !world.IsReady()) return Sand;
            var c = dust[world.GetBlockType(at)]; return c == Vector3.zero ? Sand : Vector3.Lerp(Sand, c, Settings.SiltGround);
        }

        // ---- Digging: only with the Terraforming mod ----
        private static void Hook()
        {
            if (_hooked || !BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("subnautica.repkins.terraforming")) return;
            try
            {
                var changed = AccessTools.Method(AccessTools.TypeByName("Terraforming.WorldStreaming.ClipmapStreamerExtensions"), "AddToRangesEdited"); if (changed == null) { Plugin.Log.LogWarning("sediment: this version of Terraforming is not known; dug ground keeps its old sediment"); return; }
                _tree = AccessTools.FieldRefAccess<Octree, NativeArray<byte>>("data"); var h = new Harmony("photic.sediment"); h.Patch(changed, postfix: new HarmonyMethod(typeof(Sediment), nameof(Edited)));
                h.Patch(AccessTools.Method(typeof(SaveLoadManager), nameof(SaveLoadManager.SaveToTemporaryStorageAsync), new[] { typeof(Texture2D) }), postfix: new HarmonyMethod(typeof(Sediment), nameof(Saving))); _hooked = true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("sediment: could not follow Terraforming: " + e.Message); }
        }
        private static void Edited(Int3.Bounds blockRange) { _edits.Add(blockRange); _edited = Time.unscaledTime; }
        private static void Saving() => _saveAt = Time.unscaledTime + 1;
        /// Where changes are kept. A Nitrox world has no save on this PC, but everybody has an id of their own in it.
        private static string SaveName()
        {
            var player = Player.mainObject; var entity = player != null ? player.GetComponent("NitroxEntity") : null; string id = entity != null ? entity.GetType().GetField("Id")?.GetValue(entity)?.ToString() : null;
            string name = !string.IsNullOrEmpty(id) ? "nitrox-" + id : SaveLoadManager.main != null ? SaveLoadManager.main.GetCurrentSlot() : null; if (string.IsNullOrEmpty(name)) return null;
            return new string(name.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        }
        private static void Digging(LargeWorldStreamer world)
        {
            if (_larger.TryPeek(out var more) && _streamer.IsIdle()) { _larger.TryDequeue(out _); Copy(more); return; }
            if (_edits.Count > 0 && Time.unscaledTime - _edited > 1 && _streamer.IsIdle())
            {
                // One place at a time, one per frame. What lies close together is done together.
                var one = _edits[0]; _edits.RemoveAt(0); Int3 low = one.mins, high = one.maxs; for (int i = 0; i < _edits.Count; i++) { var e = _edits[i]; if (Far(e.mins, high) || Far(low, e.maxs)) continue; var l = Int3.Min(low, e.mins); var g = Int3.Max(high, e.maxs); var s = g - l; if (Math.Max(s.x, Math.Max(s.y, s.z)) > 40) continue; low = l; high = g; _edits.RemoveAt(i); i = -1; }
                Copy(new Dig { Low = low, High = high, Middle = new Int3((low.x + high.x) / 2, (low.y + high.y) / 2, (low.z + high.z) / 2), Size = 96 });
            }
            else if (_saveAt >= 0 && Time.unscaledTime > _saveAt && (SaveLoadManager.main == null || !SaveLoadManager.main.isSaving)) { _saveAt = -1; string name = SaveName(); Do(() => { _save = name; Keep(true); }); }
            bool Far(Int3 a, Int3 b) => a.x > b.x + 8 || a.y > b.y + 8 || a.z > b.z + 8;
        }
        /// The terrain as it is in memory now: the mod does not change the files until the game is saved. A few hundred kilobytes, copied on the main thread because the mod changes it there.
        private static void Copy(Dig dig)
        {
            var low = dig.Middle - new Int3(dig.Size / 2); dig.Trees = new List<(Int3, byte[])>(); var a = Int3.FloorDiv(low, SedimentBaker.Tree); var b = Int3.FloorDiv(low + new Int3(dig.Size - 1), SedimentBaker.Tree);
            for (int x = a.x; x <= b.x; x++) for (int y = a.y; y <= b.y; y++) for (int z = a.z; z <= b.z; z++) { var id = new Int3(x, y, z); var tree = _streamer.GetOctree(id); if (tree == null) continue; var data = _tree(tree); dig.Trees.Add((id, data.IsCreated && data.Length > 0 ? data.ToArray() : new byte[0])); }
            int w = _world; Do(() => { if (w == _world) Redo(dig); });
        }

        // ---- The thread ----
        private static byte[] Bytes(string file) => file != null && File.Exists(file) ? File.ReadAllBytes(file) : null;
        private static byte[] AsShipped(Int3 b) => Bytes(Shipped(b)); private static byte[] AsSaved(Int3 b) => _dug == null ? null : Bytes(Path.Combine(_dug, $"batch-compiled-{b.x}-{b.y}-{b.z}.optoctrees"));
        private static string Own(Int3 b) => Path.Combine(_files, $"compiled-batch-{b.x}-{b.y}-{b.z}.optoctrees");
        /// The file the game reads for a block, asked of the game itself, because map mods (Terrain Patcher) answer there with a file of their own. Terraforming answers with the dug one; digs are followed apart from this.
        private static string Shipped(Int3 b)
        {
            if (_from.TryGetValue(b, out string f)) return f; f = _reader.GetPath(b); if (_dug != null && f != null && Path.GetFileName(f).StartsWith("batch-compiled")) f = Own(b); return _from[b] = f;
        }
        /// A number for the terrain a block and its surroundings are made from. Size and time of writing are enough for the map's own files; those of a mod are written anew at every start, so there it goes by what is in them.
        private static ulong Map(Int3 b)
        {
            ulong h = 14695981039346656037; void Add(ulong v) { h = (h ^ v) * 1099511628211; h ^= h >> 32; }
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
            {
                var id = b + new Int3(x, y, z); string f = Shipped(id); var info = f != null ? new FileInfo(f) : null; if (info == null || !info.Exists) { Add(0); continue; } Add((ulong)info.Length);
                if (f == Own(id)) { Add((ulong)info.LastWriteTimeUtc.Ticks); continue; } var raw = File.ReadAllBytes(f); int i = 0; for (; i + 8 <= raw.Length; i += 8) Add(BitConverter.ToUInt64(raw, i)); for (; i < raw.Length; i++) Add(raw[i]);
            }
            return h;
        }
        private static void Load(int size, Int3 low, bool now, List<(Int3 at, byte[] raw)> trees)
        {
            _baker.Begin(size, low.x, low.y, low.z); HashSet<(int, int, int)> except = null; if (now && trees != null) { except = new HashSet<(int, int, int)>(); foreach (var t in trees) except.Add((t.at.x, t.at.y, t.at.z)); }
            var a = Int3.FloorDiv(low, Block); var b = Int3.FloorDiv(low + new Int3(size - 1), Block);
            for (int x = a.x; x <= b.x; x++) for (int y = a.y; y <= b.y; y++) for (int z = a.z; z <= b.z; z++) { var id = new Int3(x, y, z); _baker.PutBlock((now ? AsSaved(id) : null) ?? AsShipped(id), x, y, z, except); }
            if (now && trees != null) foreach (var t in trees) _baker.PutTree(t.raw, 0, t.at.x, t.at.y, t.at.z);
            _baker.Settle();
        }
        private static int Key(int x, int y, int z) => x | z << 8 | y << 16;
        private static string FirstFile(Int3 b, ulong map) => Path.Combine(Folder, "first", $"{b.x}-{b.y}-{b.z}-{map:x16}.bin");
        /// The three maps used last are kept for each place, so that going back to one costs nothing.
        private static void Forget(Int3 b) { foreach (var old in new DirectoryInfo(Path.Combine(Folder, "first")).GetFiles($"{b.x}-{b.y}-{b.z}-*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Skip(3)) old.Delete(); }
        private static string ChangedFile(Int3 b) => _save == null ? null : Path.Combine(Folder, "changed", _save, $"{b.x}-{b.y}-{b.z}.bin");

        /// A block of the map: from disk, or worked out now and never again for this map.
        private static Ground Get(Int3 b)
        {
            if (_blocks.TryGetValue(b, out var g)) return g; ulong map = Map(b); string file = FirstFile(b, map); g = new Ground { First = Load(file, map, out var kinds), Kinds = kinds, Map = map };
            if (g.First != null) Interlocked.Increment(ref Read);
            else
            {
                var clock = System.Diagnostics.Stopwatch.StartNew(); const int size = Block + 2 * Halo; Load(size, b * Block - new Int3(Halo), false, null); var found = new List<uint>(); var of = new List<byte>();
                for (int y = 0; y < Block; y++) for (int z = 0; z < Block; z++) for (int x = 0, i = Halo + size * (z + Halo + size * (y + Halo)); x < Block; x++, i++) if (_baker.Amount[i] > 3) { found.Add((uint)Key(x, y, z) | (uint)_baker.Amount[i] << 24); of.Add(_baker.Kind(i)); }
                g.First = found.ToArray(); g.Kinds = of.ToArray(); Write(file, map, g.First, g.Kinds); Forget(b); BakeMs = clock.Elapsed.TotalMilliseconds; Interlocked.Increment(ref Baked);
            }
            _blocks[b] = g; if (_dug != null) Recall(b, g); _version++; return g;
        }
        /// What was dug in this save before. If the terrain is still as it was when that was kept, it is read back; otherwise the block is compared with the first bake again.
        private static void Recall(Int3 b, Ground g)
        {
            ulong print = Print(b, g.Map); if (print == 0) return; string file = ChangedFile(b); var kept = file != null ? Load(file, print, out _) : null; g.Changed = new Dictionary<int, byte>();
            if (kept != null) { foreach (uint c in kept) g.Changed[(int)(c & 0xffffff)] = (byte)(c >> 24); Interlocked.Add(ref Changed, kept.Length); Interlocked.Increment(ref Recalled); return; }
            Interlocked.Increment(ref Compared); Compare(b, g); _toKeep.Add(b);
        }
        /// A whole block with its terrain of now against the first bake.
        private static void Compare(Int3 b, Ground g)
        {
            const int size = Block + 2 * Halo; Load(size, b * Block - new Int3(Halo), true, null); var before = new Dictionary<int, byte>(); foreach (uint c in g.First) before[(int)(c & 0xffffff)] = (byte)(c >> 24); g.Changed = new Dictionary<int, byte>();
            for (int y = 0; y < Block; y++) for (int z = 0; z < Block; z++) for (int x = 0, i = Halo + size * (z + Halo + size * (y + Halo)); x < Block; x++, i++) { int key = Key(x, y, z); byte now = _baker.Amount[i] > 3 ? _baker.Amount[i] : (byte)0; before.TryGetValue(key, out byte was); if (now != was) g.Changed[key] = now; }
            Interlocked.Add(ref Changed, g.Changed.Count);
        }
        /// A number that tells whether the dug terrain in and around a block, and the map below it, are what they were. 0: nothing was ever dug there.
        private static ulong Print(Int3 b, ulong map)
        {
            ulong h = 14695981039346656037 ^ map; bool any = false; for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
            {
                var raw = AsSaved(b + new Int3(x, y, z)); if (raw == null) continue; any = true; h = (h ^ (ulong)(x + 1 + 3 * (y + 1) + 9 * (z + 1))) * 1099511628211; int at = 4; // the mod writes over an old file without cutting it off, so what stands behind the 125 trees means nothing
                for (int t = 0; t < 125 && at + 2 <= raw.Length; t++) { int end = Math.Min(raw.Length, at + 2 + (raw[at] | raw[at + 1] << 8) * 4); for (; at < end; at++) h = (h ^ raw[at]) * 1099511628211; }
            }
            return any ? h == 0 ? 1 : h : 0;
        }
        /// The same piece of terrain twice, as shipped and as it is now. Only what comes out different changes, so there can be no seam around it. When the difference reaches the edge, the piece was too small.
        private static void Redo(Dig dig)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); int size = dig.Size, n = size * size * size; var low = dig.Middle - new Int3(size / 2); Load(size, low, false, null); var before = new byte[n]; Array.Copy(_baker.Amount, before, n); Load(size, low, true, dig.Trees); var after = _baker.Amount;
            var found = new List<(Int3 block, int key, byte first, bool same)>(); bool edge = false;
            for (int y = Halo; y < size - Halo; y++) for (int z = Halo; z < size - Halo; z++) for (int x = Halo, i = x + size * (z + size * y); x < size - Halo; x++, i++)
            {
                byte was = before[i], now = after[i]; if (was == 0 && now == 0) continue; var at = low + new Int3(x, y, z); var b = Int3.FloorDiv(at, Block); var p = at - b * Block; int key = Key(p.x, p.y, p.z);
                if (was != now && (x < Halo + 2 || y < Halo + 2 || z < Halo + 2 || x >= size - Halo - 2 || y >= size - Halo - 2 || z >= size - Halo - 2) && !(_blocks.TryGetValue(b, out var known) && known.Changed != null && known.Changed.ContainsKey(key))) edge = true;
                found.Add((b, key, now, was == now));
            }
            if (edge && size < 192) { _larger.Enqueue(new Dig { Low = dig.Low, High = dig.High, Middle = dig.Middle, Size = size + 32 }); return; }
            // Ground that is gone: floor between two digs, bare in the shipped terrain and bare now, so it is not among what was found.
            var touched = new HashSet<Int3>(); var gone = new List<int>(); var one = Int3.FloorDiv(low + new Int3(Halo), Block); var last = Int3.FloorDiv(low + new Int3(size - Halo - 1), Block);
            for (int bx = one.x; bx <= last.x; bx++) for (int by = one.y; by <= last.y; by++) for (int bz = one.z; bz <= last.z; bz++)
            {
                var id = new Int3(bx, by, bz); if (!_blocks.TryGetValue(id, out var g) || g.Changed == null) continue; gone.Clear(); var o = id * Block - low;
                foreach (int key in g.Changed.Keys) { int x = o.x + (key & 255), z = o.z + (key >> 8 & 255), y = o.y + (key >> 16); if (x < Halo || y < Halo || z < Halo || x >= size - Halo || y >= size - Halo || z >= size - Halo) continue; int i = x + size * (z + size * y); if (before[i] == 0 && after[i] == 0) gone.Add(key); }
                foreach (int key in gone) g.Changed.Remove(key); if (gone.Count > 0) touched.Add(id);
            }
            foreach (var c in found)
            {
                var g = Get(c.block); if (c.same) { if (g.Changed != null && g.Changed.Remove(c.key)) touched.Add(c.block); }
                else { g.Changed = g.Changed ?? new Dictionary<int, byte>(); if (!g.Changed.TryGetValue(c.key, out byte old) || old != c.first) { if (!g.Changed.ContainsKey(c.key)) Interlocked.Increment(ref Changed); g.Changed[c.key] = c.first; touched.Add(c.block); } }
            }
            foreach (var b in touched) _toKeep.Add(b); RedoMs = clock.Elapsed.TotalMilliseconds; Interlocked.Increment(ref Redone); _version++; if (_save != null && _save.StartsWith("nitrox-")) Keep(false);
        }
        /// Writes down what digging changed, next to the first bake and never over it. In step with the game's own saves, so that leaving without saving forgets it here too.
        private static void Keep(bool all)
        {
            if (_save == null) return; foreach (var b in _toKeep) if (_blocks.TryGetValue(b, out var g) && g.Changed != null) { ulong print = Print(b, g.Map); if (print != 0) Write(ChangedFile(b), print, g.Changed.Select(c => (uint)c.Key | (uint)c.Value << 24).ToArray()); }
            if (all) _toKeep.Clear();
        }
        private static unsafe void Compose(Int3 low, int world)
        {
            if (world != _world) { _state = 0; return; } byte* to = (byte*)_data; for (int i = 0; i < Box * Box * Box; i++) to[i] = 0; var a = Int3.FloorDiv(low, Block); var b = Int3.FloorDiv(low + new Int3(Box - 1), Block);
            for (int bx = a.x; bx <= b.x; bx++) for (int by = a.y; by <= b.y; by++) for (int bz = a.z; bz <= b.z; bz++)
            {
                var id = new Int3(bx, by, bz); if (!_blocks.TryGetValue(id, out var g)) continue; var o = id * Block - low; foreach (uint c in g.First) Put((int)(c & 0xffffff), (byte)(c >> 24)); if (g.Changed != null) foreach (var c in g.Changed) Put(c.Key, c.Value);
                void Put(int key, byte amount) { int x = o.x + (key & 255), z = o.z + (key >> 8 & 255), y = o.y + (key >> 16); if ((uint)x < Box && (uint)y < Box && (uint)z < Box) to[z * 4096 + (y >> 2) * 256 + x * 4 + (y & 3)] = amount; } // as the texture wants it
            }
            Tint(low, (byte*)_data + Box * Box * Box); _dataAt = low; _state = 2;
        }

        /// The colour of the dust that lies in each cell of 4 m, and around those that have some. Dug ground takes that of the ground around it.
        private static unsafe void Tint(Int3 low, byte* to)
        {
            const int n = Coarse; var sum = new Vector4[n * n * n]; var dust = _dust; if (dust != null) foreach (var pair in _blocks)
            {
                var o = pair.Key * Block - low; var g = pair.Value; if (g.Kinds == null || o.x >= Box || o.y >= Box || o.z >= Box || o.x + Block <= 0 || o.y + Block <= 0 || o.z + Block <= 0) continue;
                for (int i = 0; i < g.First.Length; i++)
                {
                    uint c = g.First[i]; int x = o.x + (int)(c & 255), z = o.z + (int)(c >> 8 & 255), y = o.y + (int)(c >> 16 & 255); if ((uint)x >= Box || (uint)y >= Box || (uint)z >= Box) continue;
                    var d = dust[g.Kinds[i]]; if (d == Vector3.zero) d = Sand; float w = c >> 24; sum[x / 4 + n * (y / 4 + n * (z / 4))] += new Vector4(d.x, d.y, d.z, 1) * w;
                }
            }
            for (int i = 0; i < sum.Length; i++) if (sum[i].w > 0) sum[i] /= sum[i].w;
            for (int round = 0; round < 4; round++)
            {
                var was = (Vector4[])sum.Clone(); for (int z = 0, i = 0; z < n; z++) for (int y = 0; y < n; y++) for (int x = 0; x < n; x++, i++)
                {
                    if (was[i].w > 0) continue; var s = Vector4.zero; if (x > 0) s += was[i - 1]; if (x < n - 1) s += was[i + 1]; if (y > 0) s += was[i - n]; if (y < n - 1) s += was[i + n]; if (z > 0) s += was[i - n * n]; if (z < n - 1) s += was[i + n * n]; if (s.w > 0) sum[i] = s / s.w;
                }
            }
            for (int i = 0; i < sum.Length; i++) for (int k = 0; k < 4; k++) to[i * 4 + k] = (byte)(sum[i][k] * 255 + 0.5f);
        }

        // ---- Files ----
        private static uint[] Load(string file, ulong print, out byte[] kinds)
        {
            kinds = null;
            try
            {
                if (!File.Exists(file)) return null; var raw = File.ReadAllBytes(file); if (raw.Length < 16 || BitConverter.ToInt32(raw, 0) != Format || BitConverter.ToUInt64(raw, 4) != print) return null; int n = BitConverter.ToInt32(raw, 12); if (raw.Length != 16 + n * 4 && raw.Length != 16 + n * 5) return null;
                var all = new uint[n]; Buffer.BlockCopy(raw, 16, all, 0, n * 4); if (raw.Length == 16 + n * 5) { kinds = new byte[n]; Buffer.BlockCopy(raw, 16 + n * 4, kinds, 0, n); } return all;
            }
            catch (IOException) { return null; }
        }
        private static void Write(string file, ulong print, uint[] all, byte[] kinds = null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)); var raw = new byte[16 + all.Length * 4 + (kinds?.Length ?? 0)]; BitConverter.GetBytes(Format).CopyTo(raw, 0); BitConverter.GetBytes(print).CopyTo(raw, 4); BitConverter.GetBytes(all.Length).CopyTo(raw, 12); Buffer.BlockCopy(all, 0, raw, 16, all.Length * 4); kinds?.CopyTo(raw, 16 + all.Length * 4);
                File.WriteAllBytes(file + ".new", raw); if (File.Exists(file)) File.Delete(file); File.Move(file + ".new", file); // whole first, so that a crash never leaves half a file
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning("sediment: could not write " + file + ": " + e.Message); }
        }

        // ---- For tests ----
        /// How much lies at the ground nearest below a place in the world, 0 to 255: as first baked, and now. -1 when the block is not there yet.
        public static void Ask(Vector3 at, Action<int, int> answer)
        {
            var p = new Int3(Mathf.FloorToInt(at.x) - _origin.x, Mathf.FloorToInt(at.y) - _origin.y, Mathf.FloorToInt(at.z) - _origin.z);
            Do(() => { for (int down = 2; down > -4; down--) { var q = p + new Int3(0, down, 0); var b = Int3.FloorDiv(q, Block); if (!_blocks.TryGetValue(b, out var g)) { answer(-1, -1); return; } var r = q - b * Block; int key = Key(r.x, r.y, r.z), first = 0; foreach (uint c in g.First) if ((c & 0xffffff) == key) first = (int)(c >> 24); int now = g.Changed != null && g.Changed.TryGetValue(key, out byte n) ? n : first; if (first > 0 || now > 0) { answer(first, now); return; } } answer(0, 0); });
        }
        /// Compares what the small pieces after digging gave with working out the whole block again: how many cells differ by more than 3, and how many changed at all. The terrain must have been saved first.
        public static void Verify(Vector3 at, Action<string> answer)
        {
            var p = new Int3(Mathf.FloorToInt(at.x) - _origin.x, Mathf.FloorToInt(at.y) - _origin.y, Mathf.FloorToInt(at.z) - _origin.z); var b = Int3.FloorDiv(p, Block);
            Do(() =>
            {
                if (!_blocks.TryGetValue(b, out var g)) { answer("FAIL no such block"); return; } var mine = g.Changed ?? new Dictionary<int, byte>(); var whole = new Ground { First = g.First }; int count = Changed; Compare(b, whole); Changed = count; int wrong = 0, only = 0, missing = 0, worst = 0;
                var first = new Dictionary<int, byte>(); foreach (uint c in g.First) first[(int)(c & 0xffffff)] = (byte)(c >> 24); foreach (int key in mine.Keys.Union(whole.Changed.Keys)) { first.TryGetValue(key, out byte f); int x = mine.TryGetValue(key, out byte m) ? m : f, y = whole.Changed.TryGetValue(key, out byte w) ? w : f; int d = Math.Abs(x - y); worst = Math.Max(worst, d); if (d > 3) { wrong++; if (!mine.ContainsKey(key)) missing++; else if (!whole.Changed.ContainsKey(key)) only++; } }
                answer($"{(wrong == 0 ? "PASS" : "FAIL")} {mine.Count} cells changed by the small piece, {whole.Changed.Count} by the whole block, {wrong} differ by more than 3 (worst {worst}; {missing} missing, {only} too many)");
            });
        }
    }
}
