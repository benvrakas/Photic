using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using WorldStreaming;

namespace Photic
{
    /// Which blocks of ground the rays meet. The game shows two shapes of the same ground for a few seconds when it changes to a finer or coarser one: the new one dissolves in, and only later the old one dissolves out. They never lie at
    /// quite the same height, and with both traced the lower one is a black square in the shadow of the upper one. So only one is traced, and they change places in one step: the old one stays until everything that takes its place is ready for rays.
    /// The game also keeps thousands of blocks in store and uses them again somewhere else with another shape. So a block is taken out in the moment it goes back to the store, not when the next look round the scene finds out.
    public static class Ground
    {
        internal class Block
        {
            public ClipmapChunk Chunk; public ClipmapCell Cell; public int Level; public Int3 Id; public float Since; public bool Going, Traced, AtOnce, Busy, Off, Leaves; // Leaves: goes in this exchange
            public readonly List<MeshRenderer> Parts = new List<MeshRenderer>(); public readonly List<RayMesh> Held = new List<RayMesh>(); public int Sent;
            public bool Holds(Block b) => Level >= b.Level && b != this && b.Id >> (Level - b.Level) == Id; // b lies inside this one, or at the same place
        }
        private static readonly Dictionary<ClipmapChunk, Block> _blocks = new Dictionary<ClipmapChunk, Block>(); private static readonly Dictionary<int, Block> _parts = new Dictionary<int, Block>();
        private static readonly List<Block> _busy = new List<Block>(), _traced = new List<Block>(), _now = new List<Block>(), _new = new List<Block>(), _old = new List<Block>(); private static readonly HashSet<int> _pieces = new HashSet<int>();
        // By place: the block the game shows there, how many traced ones there are, and how many lie there or inside.
        private static readonly Dictionary<long, Block> _shown = new Dictionary<long, Block>(); private static readonly Dictionary<long, int> _tracedAt = new Dictionary<long, int>(), _inside = new Dictionary<long, int>(); private const int Top = 5;
        private static long Place(int level, Int3 id) => (long)level << 60 | (long)(id.x & 0xfffff) << 40 | (long)(id.y & 0xfffff) << 20 | (long)(id.z & 0xfffff);
        private static void Count(Dictionary<long, int> all, long at, int n) { all.TryGetValue(at, out int had); if (had + n == 0) all.Remove(at); else all[at] = had + n; }
        private static void Count(Block b, int n) { Count(_tracedAt, Place(b.Level, b.Id), n); for (int l = b.Level; l <= Top; l++) Count(_inside, Place(l, b.Id >> (l - b.Level)), n); }
        private static void Unshow(Block b) { long at = Place(b.Level, b.Id); if (_shown.TryGetValue(at, out var o) && o == b) _shown.Remove(at); }
        private static AccessTools.FieldRef<ClipmapCell, ClipmapChunk> _chunkOf; private static RayScene _scene; private static float _next, _tidy;
        /// For tests: how often blocks changed places, how often a block had to go before anything could take its place, and the longest time from being shown to being traced.
        public static int Swaps, Early; public static float Longest;
        /// For tests: main-thread time of the last frame's work here, in ms.
        public static double Cost; public static double Worst; public static string WorstIs = ""; private static double _sent, _searched; private static int _put; // of the most expensive frame: sending, searching, exchanging
        public static string State => $"{_blocks.Count} blocks shown, {_traced.Count} traced, {_busy.Count} changing; {Swaps} swaps, {Early} went early, longest wait {Longest:0.00} s";

        internal static void Install(Harmony h)
        {
            _chunkOf = AccessTools.FieldRefAccess<ClipmapCell, ClipmapChunk>("chunk"); var task = new[] { typeof(object), typeof(object) };
            void On(Type type, string method, Type[] with, string ours) => h.Patch(AccessTools.Method(type, method, with), prefix: new HarmonyMethod(typeof(Ground), ours));
            On(typeof(ClipmapCell), "FadeInMesh", task, nameof(Fades)); On(typeof(ClipmapCell), "ShowMesh", task, nameof(Shows)); On(typeof(ClipmapCell), "HideMesh", task, nameof(Hides));
            On(typeof(ClipmapChunk), "Show", Type.EmptyTypes, nameof(Swapped)); On(typeof(ClipmapChunk), "OnReturnToPool", Type.EmptyTypes, nameof(Stored));
            h.Patch(AccessTools.Method(typeof(TerrainPoolManager), "CreateNewPiece"), postfix: new HarmonyMethod(typeof(Ground), nameof(Made)));
        }
        private static void Made(TerrainChunkPiece __result) { if (__result != null && __result.meshRenderer != null) _pieces.Add(__result.meshRenderer.GetInstanceID()); }
        private static void Fades(object __0) { var cell = (ClipmapCell)__0; Come(_chunkOf(cell), cell, false); }
        private static void Shows(object __0) { var cell = (ClipmapCell)__0; Come(_chunkOf(cell), cell, true); }
        private static void Hides(object __0) { var c = _chunkOf((ClipmapCell)__0); if (c == null || !_blocks.TryGetValue(c, out var b)) return; b.Going = true; b.Off = false; b.Since = Time.unscaledTime; Unshow(b); Work(b); }
        // Digging puts a new block in the place of the old one without asking the cell.
        private static void Swapped(ClipmapChunk __instance)
        {
            if (_blocks.ContainsKey(__instance)) return; var at = __instance.transform; Block same = null;
            foreach (var b in _blocks.Values) if (b.Chunk != null && b.Chunk.transform.position == at.position && b.Chunk.transform.localScale == at.localScale && (same == null || !b.Going)) same = b;
            if (same != null) Come(__instance, same.Cell, true);
        }
        private static void Come(ClipmapChunk c, ClipmapCell cell, bool atOnce)
        {
            if (c == null) return;
            if (!_blocks.TryGetValue(c, out var b))
            {
                b = _blocks[c] = new Block { Chunk = c }; b.Parts.AddRange(c.hiRenders); b.Parts.AddRange(c.grassRenders); foreach (var r in b.Parts) if (r != null) _parts[r.GetInstanceID()] = b;
            }
            if (b.Cell != null && (b.Level != cell.level.id || b.Id != cell.id)) { if (b.Traced) Out(b); Unshow(b); }
            b.Cell = cell; b.Level = cell.level.id; b.Id = cell.id; b.Going = false; _shown[Place(b.Level, b.Id)] = b; b.AtOnce = atOnce; b.Since = Time.unscaledTime; Work(b);
        }
        private static void Work(Block b) { if (!b.Busy) { b.Busy = true; _busy.Add(b); } }
        private static void Stored(ClipmapChunk __instance) { if (!_blocks.TryGetValue(__instance, out var b)) return; if (b.Traced && b.Going) Early++; Forget(b); }
        private static void Forget(Block b)
        {
            if (b.Traced) Out(b); LetGo(b); Unshow(b); if (b.Busy) _busy.Remove(b); _blocks.Remove(b.Chunk); foreach (var r in b.Parts) if (!ReferenceEquals(r, null)) _parts.Remove(r.GetInstanceID());
        }
        private static void LetGo(Block b) { if (_scene != null) foreach (var m in b.Held) _scene.Release(m); b.Held.Clear(); b.Sent = 0; }
        private static void Out(Block b) { b.Traced = false; _traced.Remove(b); Count(b, -1); if (_scene != null) foreach (var r in b.Parts) if (!ReferenceEquals(r, null)) _scene.TakeOut(r.GetInstanceID()); }
        private static void In(Block b) { b.Traced = true; _traced.Add(b); Count(b, 1); foreach (var r in b.Parts) if (r != null) _scene.PutIn(r); LetGo(b); if (!b.AtOnce) Longest = Mathf.Max(Longest, Time.unscaledTime - b.Since); }

        /// One of the pieces blocks are made of, in use or in store.
        internal static bool Piece(int renderer) => _pieces.Contains(renderer);
        /// A piece of a block that is shown: it is put in and taken out here, not by the look round the scene.
        internal static bool Knows(int renderer) => _parts.ContainsKey(renderer);
        internal static bool Hidden(int renderer) => _parts.TryGetValue(renderer, out var b) && !b.Traced;
        /// A new scene starts empty.
        internal static void Begin(RayScene scene) { _scene = scene; _busy.Clear(); _traced.Clear(); _tracedAt.Clear(); _inside.Clear(); foreach (var b in _blocks.Values) { b.Held.Clear(); b.Sent = 0; b.Traced = false; b.AtOnce = true; b.Busy = false; if (!b.Going) Work(b); } }

        private static bool Ready(Block b)
        {
            if (b.Traced) return true; if (b.Sent < b.Parts.Count) return false; foreach (var m in b.Held) if (m.Id != 0 && !NativeRays.Built(m.Id)) return false; return true;
        }
        // Whether everything finer is there that takes the place of a block, and what that is.
        private static bool Finer(ClipmapStreamer s, int level, Int3 id, float before)
        {
            var below = s.GetLevel(level - 1); if (below == null) return false;
            foreach (var child in ClipmapCell.GetChildIds(id))
            {
                var cell = below.GetCell(child); if (!ClipmapCell.IsLoaded(cell)) return false; var c = _chunkOf(cell); if (c == null) continue; // no ground there
                if (_blocks.TryGetValue(c, out var b) && !b.Going) { if (b.Since > before && !b.Traced || !Ready(b)) return false; if (!b.Traced) _new.Add(b); }
                else if (level == 1 || !Finer(s, level - 1, child, before)) return false;
            }
            return true;
        }
        private static bool Shown(Block b) => b.Parts.Count > 0 && b.Parts[0] != null && b.Parts[0].enabled;
        // Something finer or coarser at the same place is on its way to the card.
        private static bool Awaited(Block b) { foreach (var o in _busy) if (!o.Going && !o.Traced && (o.Holds(b) || b.Holds(o))) return true; return false; }
        /// Once a frame, before the list of traced things is made. Shapes are sent a few at a time; blocks change places ten times a second, so that many go with one list.
        internal static void Tick(double budget) { long from = System.Diagnostics.Stopwatch.GetTimestamp(); _sent = _searched = 0; _put = 0; Work(budget); Cost = (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; if (Cost > Worst) { Worst = Cost; WorstIs = $"{Cost:0.00} ms: sending until {_sent:0.00}, searching until {_searched:0.00}, then {_put} pieces exchanged"; } }
        private const int AtATime = 40; // pieces put in within one frame; the rest follows in the next one
        private static void Leave(Block b) { b.Leaves = true; _old.Add(b); }
        private static int Coming() { int n = 0; foreach (var b in _new) n += b.Parts.Count; return n; }
        private static void Work(double budget)
        {
            float now = Time.unscaledTime; if (now > _tidy) { _tidy = now + 5; _now.Clear(); foreach (var b in _blocks.Values) if (b.Chunk == null) _now.Add(b); foreach (var b in _now) Forget(b); }
            if (_busy.Count == 0) return; var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var b in _busy) { if (b.Going || b.Traced) continue; while (b.Sent < b.Parts.Count) { if (clock.Elapsed.TotalMilliseconds > budget) goto sent; var m = _scene.Prepare(b.Parts[b.Sent++]); if (m != null) b.Held.Add(m); } }
            sent: _sent = clock.Elapsed.TotalMilliseconds; foreach (var b in _busy) if (b.Going && b.Traced && !b.Off && !Shown(b)) { b.Off = true; _next = 0; } // the game has just switched it off
            if (now < _next) return; _next = now + 0.1f; var s = LargeWorldStreamer.main != null && LargeWorldStreamer.main.streamerV2 != null ? LargeWorldStreamer.main.streamerV2.clipmapStreamer : null; if (s == null) return;
            _old.Clear(); _now.Clear(); _now.AddRange(_busy); bool more = false;
            // What goes, once something else can stand in for it.
            foreach (var b in _now)
            {
                if (!b.Going || !b.Traced || b.Leaves) continue; if (Coming() >= AtATime) { more = true; break; } bool shown = Shown(b);
                Block over = null; for (int l = b.Level; l <= Top && over == null; l++) _shown.TryGetValue(Place(l, b.Id >> (l - b.Level)), out over);
                if (over != null)
                {
                    bool all = Ready(over); if (all && !over.Traced) foreach (var t in _traced) if (!t.Going && over.Holds(t)) all = false; // the others are still to come
                    if (all) { foreach (var t in _traced) if (t.Going && !t.Leaves && over.Holds(t)) Leave(t); if (!over.Traced && !_new.Contains(over)) _new.Add(over); continue; }
                }
                else { int from = _new.Count; if (Finer(s, b.Level, b.Id, now - Settings.FadeIn * 0.7f)) { Leave(b); Swaps++; continue; } _new.RemoveRange(from, _new.Count - from); }
                if (!shown && (!Awaited(b) || now - b.Since > Settings.FadeIn * 2.5f + 3)) { Leave(b); Early++; } // nothing takes its place: out of reach
            }
            _searched = clock.Elapsed.TotalMilliseconds; foreach (var b in _old) { _put += b.Parts.Count; b.Leaves = false; Out(b); }
            // What comes: with the swap above, or by itself where no other ground is traced.
            foreach (var b in _now)
            {
                if (b.Going || b.Traced || _new.Contains(b)) continue; if (Coming() >= AtATime) { more = true; break; } if (!Ready(b)) continue; bool free = true; if (now - b.Since < 10) { free = !_inside.ContainsKey(Place(b.Level, b.Id)); for (int l = b.Level + 1; l <= Top && free; l++) free = !_tracedAt.ContainsKey(Place(l, b.Id >> (l - b.Level))); }
                if (free && (b.AtOnce || now - b.Since > Settings.FadeIn * 0.5f)) _new.Add(b);
            }
            _put += Coming(); foreach (var b in _new) if (!b.Traced && !b.Going) In(b); _new.Clear(); if (more) _next = 0;
            for (int i = _busy.Count - 1; i >= 0; i--) { var b = _busy[i]; if (b.Going == b.Traced) continue; if (b.Going) LetGo(b); b.Busy = false; _busy.RemoveAt(i); }
        }
    }
}
