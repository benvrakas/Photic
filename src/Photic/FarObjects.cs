using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Photic
{
    /// Where the world's bigger things stand, read from the game's own files on worker threads: the game itself only loads what is within 160 to 320 m of the player.
    /// Each file holds one block of the map (160 m). It is a list of cells, each with a detail level, and in each cell a list of objects: which prefab, on what it hangs, and where.
    public static class FarObjects
    {
        public struct Thing { public int Kind; public byte Level; public Int3 Cell; public Vector3 At, Scale; public Quaternion Turn; }
        private static readonly ConcurrentDictionary<Int3, Thing[]> _blocks = new ConcurrentDictionary<Int3, Thing[]>(); private static readonly Dictionary<string, int> _numbers = new Dictionary<string, int>(); private static readonly List<string> _kinds = new List<string>();
        private static int _left, _bad; private static string _world; private static double _ms; private static CancellationTokenSource _stop;
        public static bool Ready => _world != null && _left == 0; public static ICollection<Thing[]> All => _blocks.Values; internal static ConcurrentDictionary<Int3, Thing[]> Blocks => _blocks; internal static object World => _world;
        public static string KindOf(int kind) { lock (_kinds) return _kinds[kind]; }
        public static string State { get { int n = 0; foreach (var b in _blocks.Values) n += b.Length; return $"{n} things of {_kinds.Count} kinds in {_blocks.Count} blocks, {_left} blocks to go, {_bad} not understood, {_ms:0} ms of work on other threads"; } }

        /// Starts reading once the world is there, and again for another save: things the player removed are missing in the save's own copy of a block.
        public static void Follow()
        {
            var s = LargeWorldStreamer.main; if (s == null || !s.IsReady() || s.land == null) return; string world = s.pathPrefix + "|" + s.tmpPathPrefix; if (world == _world) return;
            _stop?.Cancel(); _stop = new CancellationTokenSource(); _world = world; _blocks.Clear(); _bad = 0; _ms = 0; var stop = _stop.Token; var land = s.land.transform.localToWorldMatrix; var size = s.blocksPerBatch; string shipped = Path.Combine(s.pathPrefix, "CellsCache"), saved = Path.Combine(s.tmpPathPrefix, "CellsCache");
            var files = Directory.Exists(shipped) ? Directory.GetFiles(shipped, "baked-batch-cells-*.bin") : new string[0]; _left = files.Length; int next = -1;
            for (int t = 0; t < Mathf.Clamp((SystemInfo.processorCount - 4) / 4, 1, 2); t++)
                new Thread(() =>
                {
                    int i; while (!stop.IsCancellationRequested && (i = Interlocked.Increment(ref next)) < files.Length)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            string name = Path.GetFileName(files[i]), own = Path.Combine(saved, name); var parts = Path.GetFileNameWithoutExtension(name).Split('-'); var block = new Int3(int.Parse(parts[3]), int.Parse(parts[4]), int.Parse(parts[5]));
                            var found = Read(File.ReadAllBytes(File.Exists(own) ? own : files[i]), block, size, land); if (!stop.IsCancellationRequested && found.Length > 0) _blocks[block] = found;
                        }
                        catch (Exception e) { if (Interlocked.Increment(ref _bad) == 1) Plugin.Log.LogWarning($"far objects, {Path.GetFileName(files[i])}: {e.Message}"); }
                        if (stop.IsCancellationRequested) return; Interlocked.Decrement(ref _left); lock (_kinds) _ms += clock.Elapsed.TotalMilliseconds;
                    }
                }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Photic far objects" }.Start();
        }

        // ---- The files: messages in Google's protobuf format, each with its length in front ----
        private struct Reader
        {
            public byte[] B; public int P, End;
            public int Number() { uint r = 0; int s = 0; while (true) { byte c = B[P++]; if (s < 32) r |= (uint)(c & 127) << s; s += 7; if (c < 128) return (int)r; } }
            public Reader Message() { int n = Number(); var r = new Reader { B = B, P = P, End = P + n }; if (n < 0 || r.End > End) throw new InvalidDataException("a message runs past the end"); P = r.End; return r; }
            public bool Field(out int id, out int kind) { id = kind = 0; if (P >= End) return false; int k = Number(); id = k >> 3; kind = k & 7; return true; }
            public float Real() { P += 4; return BitConverter.ToSingle(B, P - 4); }
            public string Text() { int n = Number(); P += n; return Encoding.UTF8.GetString(B, P - n, n); }
            public void Skip(int kind) { if (kind == 0) Number(); else if (kind == 1) P += 8; else if (kind == 2) { int n = Number(); P += n; } else if (kind == 5) P += 4; else throw new InvalidDataException("unknown kind of field"); }
            public Vector4 Numbers(Vector4 v) { while (Field(out int id, out int kind)) if (kind == 5 && id >= 1 && id <= 4) v[id - 1] = Real(); else Skip(kind); return v; }
        }
        private static Int3 Whole(Reader r) { var v = new Int3(0, 0, 0); while (r.Field(out int id, out int kind)) if (kind == 0) { int n = r.Number(); if (id == 1) v.x = n; else if (id == 2) v.y = n; else if (id == 3) v.z = n; } else r.Skip(kind); return v; }
        private static Thing[] Read(byte[] bytes, Int3 block, Int3 size, Matrix4x4 land)
        {
            var found = new List<Thing>(); var r = new Reader { B = bytes, End = bytes.Length }; var head = r.Message(); int version = 0, cells = 0; while (head.Field(out int id, out int kind)) if (id == 1) version = head.Number(); else if (id == 2) cells = head.Number(); else head.Skip(kind);
            if (version < 9) throw new InvalidDataException("version " + version);
            for (int c = 0; c < cells; c++)
            {
                var h = r.Message(); Int3 cell = new Int3(0, 0, 0); int level = 0, now = 0, old = 0, wait = 0;
                while (h.Field(out int id, out int kind)) if (id == 1) cell = Whole(h.Message()); else if (id == 2) level = h.Number(); else if (id == 3) now = h.Number(); else if (id == 4) old = h.Number(); else if (id == 5) wait = h.Number(); else h.Skip(kind);
                if (level > 0 && level <= 3 && now > 0)
                {
                    Int3 wide = BatchCells.GetCellSize(level, size), least = block * size + cell * wide; var middle = land.MultiplyPoint3x4((least.ToVector3() + (least + wide).ToVector3()) / 2);
                    Objects(new Reader { B = bytes, P = r.P, End = r.P + now }, (byte)level, cell, middle, found);
                }
                r.P += now + old + wait;
            }
            return found.ToArray();
        }
        private static void Objects(Reader r, byte level, Int3 cell, Vector3 middle, List<Thing> to)
        {
            var places = new Dictionary<string, Thing>(); var start = r.Message(); int count = 0; bool stream = false; { var s = start; while (s.Field(out int id, out int kind)) if (id == 1) count = s.Number(); else { stream = true; s.Skip(kind); } }
            if (stream) { count = 0; var s = r.Message(); while (s.Field(out int id, out int kind)) if (id == 1) count = s.Number(); else s.Skip(kind); }
            for (int i = 0; i < count; i++)
            {
                bool empty = false, active = false, part = false; string own = null, prefab = null, on = null; var g = r.Message();
                while (g.Field(out int id, out int kind)) switch (id) { case 1: empty = g.Number() != 0; break; case 2: active = g.Number() != 0; break; case 6: own = g.Text(); break; case 7: prefab = g.Text(); break; case 8: on = g.Text(); break; case 10: part = g.Number() != 0; break; default: g.Skip(kind); break; }
                var t = new Thing { Level = level, Cell = cell, Scale = Vector3.one, Turn = Quaternion.identity }; int parts = 0; { var s = r.Message(); while (s.Field(out int id, out int kind)) if (id == 1) parts = s.Number(); else s.Skip(kind); }
                for (int k = 0; k < parts; k++)
                {
                    var what = r.Message(); string type = null; while (what.Field(out int id, out int kind)) if (id == 1) type = what.Text(); else what.Skip(kind); var body = r.Message(); if (type != "UnityEngine.Transform") continue;
                    while (body.Field(out int id, out int kind)) if (id == 1) t.At = body.Message().Numbers(Vector4.zero); else if (id == 2) { var q = body.Message().Numbers(Vector4.zero); t.Turn = new Quaternion(q.x, q.y, q.z, q.w); } else if (id == 3) t.Scale = body.Message().Numbers(Vector4.zero); else body.Skip(kind);
                }
                if (i == 0) { t.At = middle; t.Turn = Quaternion.identity; t.Scale = Vector3.one; }
                else if (!string.IsNullOrEmpty(on) && places.TryGetValue(on, out var up)) { t.At = up.At + up.Turn * Vector3.Scale(up.Scale, t.At); t.Turn = up.Turn * t.Turn; t.Scale = Vector3.Scale(up.Scale, t.Scale); }
                if (!string.IsNullOrEmpty(own)) places[own] = t; if (i == 0 || empty || part || !active || string.IsNullOrEmpty(prefab)) continue;
                lock (_kinds) if (!_numbers.TryGetValue(prefab, out t.Kind)) { _numbers[prefab] = t.Kind = _kinds.Count; _kinds.Add(prefab); }
                to.Add(t);
            }
        }
    }
}
