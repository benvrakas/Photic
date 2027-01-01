using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Photic
{
    /// Plants, corals and wrecks beyond the distance at which the game loads them: only their simplest model, without scripts, physics or shadows.
    /// Where they stand comes from FarObjects. They wait in cells, as in the game: once the game has woken a cell, its stand-ins dissolve; when it puts the cell to sleep, they come back.
    /// Which ones are big enough to be seen from here is worked out on another thread.
    public static class StandIns
    {
        private struct Part { public Mesh Mesh; public Material[] Skins; public Matrix4x4 At; }
        private class Kind { public int State; public bool Room; public Bounds Shell; public Part[] Parts; public float Size; public UWE.IPrefabRequest Asked; } // state: 0 unknown, 1 asked for, 2 known, 3 nothing to draw
        private class Cell { public Int3 Block, Id; public int Level, First, Count; public Vector3 Middle; public volatile bool Awake; public float Bare, Left; public bool Seen; } // Awake: the game has the real ones there, or there is no ground. Bare: when there was none last. Left: what is still to be seen of its stand-ins, 1 to 0. Seen: we know whether it is awake
        private class Shown { public int Cell; public Renderer[] Drawn; }
        private static Cell[] _cells; private static FarObjects.Thing[] _things; private static Kind[] _kinds; private static object _from;
        private static readonly Dictionary<int, Shown> _shown = new Dictionary<int, Shown>(); private static readonly Stack<MeshRenderer> _spare = new Stack<MeshRenderer>(); private static readonly List<int> _fading = new List<int>(), _gone = new List<int>();
        private class Choice { public List<int> Want = new List<int>(), Cells = new List<int>(); public HashSet<int> Set = new HashSet<int>(); public List<int> Ask = new List<int>(); public double Ms; }
        private static Choice _now; private static Task<Choice> _choosing; private static Task _sorting; private static float _next; private static int _at, _look, _asked; private static MaterialPropertyBlock _block;
        public static Transform Root { get; private set; }
        private static readonly HashSet<int> _ours = new HashSet<int>(); internal static bool Has(int renderer) => _ours.Contains(renderer); // asking for the parent of every thing in the world took longer
        public static string State { get { int k = 0, none = 0; if (_kinds != null) foreach (var i in _kinds) if (i != null) { if (i.State == 2) k++; if (i.State == 3) none++; } return $"{_shown.Count} stand-ins of {_now?.Want.Count ?? 0} wanted, {k} kinds known, {none} without a model, {_asked} being loaded, {_now?.Cells.Count ?? 0} cells near, {_fading.Count} dissolving, chosen in {_now?.Ms ?? 0:0.0} ms on another thread"; } }
        /// For tests: whether things of this kind have a model of ours at all.
        public static bool Draws(int kind) => _kinds != null && kind < _kinds.Length && _kinds[kind].State == 2;
        /// For tests: where they stand.
        public static IEnumerable<Vector3> Places { get { foreach (var s in _shown) if (_cells[s.Value.Cell].Left >= 1) yield return _things[s.Key].At; } }
        public static int Count => _shown.Count; public static bool Settled => _now != null && _asked == 0 && _at >= _now.Want.Count && _fading.Count == 0;

        private static readonly AccessTools.FieldRef<CellManager, Dictionary<Int3, BatchCells>> Blocks = AccessTools.FieldRefAccess<CellManager, Dictionary<Int3, BatchCells>>("batch2cells");
        private static readonly Func<BatchCells, Int3, int, EntityCell> Get = AccessTools.MethodDelegate<Func<BatchCells, Int3, int, EntityCell>>(AccessTools.Method(typeof(BatchCells), "Get")); private static readonly Func<EntityCell, bool> IsAwake = AccessTools.MethodDelegate<Func<EntityCell, bool>>(AccessTools.Method(typeof(EntityCell), "IsAwake"));
        private static readonly int Outdoors = Shader.PropertyToID("_Outdoors"); // the game sets it on all it places; what lacks it counts as part of a room, and gets no fog while one is inside (black kelp behind windows)
        private const float Smallest = 0.014f; // size against distance; smaller things are left out

        internal static void Tick()
        {
            var eye = Watch.Camera; bool on = Settings.FarThings > 0 && eye != null && LargeWorldStreamer.main != null && LargeWorldStreamer.main.IsReady() && !WaitScreen.IsWaiting;
            if (!on) { if (_shown.Count > 0 && Settings.FarThings <= 0) Clear(); return; }
            FarObjects.Follow(); if (!FarObjects.Ready) return;
            if (_from != FarObjects.World) { if (_sorting == null) { Clear(); object world = FarObjects.World; _sorting = Task.Run(() => Sort(world)); } if (!_sorting.IsCompleted) return; if (_sorting.IsFaulted) Plugin.Log.LogError("stand-ins: " + _sorting.Exception.GetBaseException()); _from = FarObjects.World; _sorting = null; }
            if (_cells == null) return;
            if (Root == null) { var r = new GameObject("Photic stand-ins"); Object.DontDestroyOnLoad(r); Root = r.transform; }
            _block = _block ?? new MaterialPropertyBlock();

            if (_choosing != null && _choosing.IsCompleted)
            {
                if (_choosing.IsFaulted) Plugin.Log.LogError("stand-ins: " + _choosing.Exception.GetBaseException()); else { _now = _choosing.Result; _at = 0; }
                _choosing = null;
            }
            if (_choosing == null && Time.unscaledTime > _next) { _next = Time.unscaledTime + 0.4f; Vector3 at = eye.transform.position; float reach = Settings.FarThings, less = Mathf.Tan(eye.fieldOfView * 0.5f * Mathf.Deg2Rad) / 0.577f; _choosing = Task.Run(() => Choose(at, reach, Smallest * less)); }
            if (_now == null) return;
            var clock = System.Diagnostics.Stopwatch.StartNew(); LookAtCells(); Ask();
            if (_at == 0) { foreach (var s in _shown) if (!_now.Set.Contains(s.Key)) _gone.Add(s.Key); foreach (int i in _gone) Drop(i); _gone.Clear(); }
            for (; _at < _now.Want.Count && clock.Elapsed.TotalMilliseconds < 0.4; _at++) { int i = _now.Want[_at]; if (!_shown.ContainsKey(i)) Add(i); }
            Dissolve();
        }

        // ---- On other threads ----
        private static void Sort(object world)
        {
            var cells = new List<Cell>(); var things = new List<FarObjects.Thing>(); var by = new Dictionary<(Int3, byte), List<FarObjects.Thing>>(); int kinds = 0;
            foreach (var b in FarObjects.Blocks)
            {
                by.Clear(); foreach (var t in b.Value) if (t.Level == 1 || t.Level == 2) { if (!by.TryGetValue((t.Cell, t.Level), out var l)) by[(t.Cell, t.Level)] = l = new List<FarObjects.Thing>(); l.Add(t); kinds = Math.Max(kinds, t.Kind + 1); }
                foreach (var c in by) { Vector3 middle = Vector3.zero; foreach (var t in c.Value) middle += t.At / c.Value.Count; cells.Add(new Cell { Block = b.Key, Id = c.Key.Item1, Level = c.Key.Item2, First = things.Count, Count = c.Value.Count, Middle = middle, Left = 1 }); things.AddRange(c.Value); }
            }
            var all = new Kind[kinds]; for (int i = 0; i < kinds; i++) all[i] = new Kind(); _things = things.ToArray(); _kinds = all; _cells = cells.ToArray();
        }
        private static Choice Choose(Vector3 eye, float reach, float least)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); var c = new Choice(); var ask = new Dictionary<int, float>();
            var rooms = new List<(Matrix4x4 To, Bounds Shell)>(); for (int i = 0; i < _cells.Length; i++) if ((_cells[i].Middle - eye).magnitude <= reach + 160) for (int k = _cells[i].First; k < _cells[i].First + _cells[i].Count; k++) if (_kinds[_things[k].Kind].Room) { ref var t = ref _things[k]; rooms.Add((Matrix4x4.TRS(t.At, t.Turn, t.Scale).inverse, _kinds[t.Kind].Shell)); }
            bool InRoom(Vector3 p) { foreach (var r in rooms) if (r.Shell.Contains(r.To.MultiplyPoint3x4(p))) return true; return false; }
            for (int i = 0; i < _cells.Length; i++)
            {
                var cell = _cells[i]; float d = (cell.Middle - eye).magnitude; if (d > reach + 60) continue; c.Cells.Add(i); if (cell.Awake && cell.Left <= 0) continue;
                for (int k = cell.First; k < cell.First + cell.Count; k++)
                {
                    ref var t = ref _things[k]; float far = (t.At - eye).magnitude; if (far > reach) continue; var kind = _kinds[t.Kind];
                    if (kind.State == 0) { if (!ask.TryGetValue(t.Kind, out float was) || far < was) ask[t.Kind] = far; continue; }
                    if (kind.State != 2) continue; float size = kind.Size * Mathf.Max(Mathf.Abs(t.Scale.x), Mathf.Max(Mathf.Abs(t.Scale.y), Mathf.Abs(t.Scale.z))); if (size < far * least || rooms.Count > 0 && InRoom(t.At)) continue; c.Want.Add(k); c.Set.Add(k);
                }
            }
            c.Ask.AddRange(ask.Keys); c.Ask.Sort((a, b) => ask[a].CompareTo(ask[b])); c.Want.Sort((a, b) => (_things[a].At - eye).sqrMagnitude.CompareTo((_things[b].At - eye).sqrMagnitude)); c.Ms = clock.Elapsed.TotalMilliseconds; return c;
        }

        // ---- What the game has awake ----
        private static void LookAtCells()
        {
            var blocks = Blocks(LargeWorldStreamer.main.cellManager); var near = _now.Cells;
            for (int n = Math.Min(near.Count, Math.Max(100, near.Count / 6)); n > 0; n--)
            {
                if (_look >= near.Count) _look = 0; int i = near[_look++]; var cell = _cells[i]; bool awake = false;
                if (blocks.TryGetValue(cell.Block, out var b)) { var c = Get(b, cell.Id, cell.Level); awake = c != null && IsAwake(c); }
                // TRIAL(T-124): the ground ends as near as 350 m on one side of the player. Beyond it they hung in the air. The game keeps ground that goes for 1.5 s more, and ground that comes needs its time to appear.
                if (!awake) { if (!ViewDistance.HasGround(cell.Middle)) cell.Bare = Time.unscaledTime; awake = cell.Bare > 0 && Time.unscaledTime - cell.Bare < Settings.FadeIn; }
                cell.Seen = true; if (awake == cell.Awake) continue; cell.Awake = awake;
                if (awake) { if (!Any(cell)) cell.Left = 0; else if (!_fading.Contains(i)) _fading.Add(i); } else { _fading.Remove(i); cell.Left = 1; Fade(i, 1); _next = 0; }
            }
        }
        private static bool Any(Cell c) { for (int k = c.First; k < c.First + c.Count; k++) if (_shown.ContainsKey(k)) return true; return false; }
        private static void Dissolve()
        {
            if (_fading.Count == 0) return; float step = Time.unscaledDeltaTime / Mathf.Max(0.05f, Settings.FadeIn);
            for (int n = _fading.Count - 1; n >= 0; n--)
            {
                int i = _fading[n]; var cell = _cells[i]; cell.Left -= step;
                if (cell.Left > 0) Fade(i, cell.Left); else { cell.Left = 0; for (int k = cell.First; k < cell.First + cell.Count; k++) Drop(k); _fading.RemoveAt(n); }
            }
        }
        private static void Fade(int at, float left) { var cell = _cells[at]; for (int k = cell.First; k < cell.First + cell.Count; k++) if (_shown.TryGetValue(k, out var s)) foreach (var r in s.Drawn) if (r != null) r.SetFadeAmount(left); }

        // ---- Models ----
        private static void Ask()
        {
            _asked = 0; for (int i = 0; i < _kinds.Length; i++) if (_kinds[i].State == 1) { if (Known(_kinds[i])) _next = 0; else _asked++; }
            foreach (int i in _now.Ask) { if (_asked >= 3) return; var k = _kinds[i]; if (k.State != 0) continue; k.Asked = UWE.PrefabDatabase.GetPrefabAsync(FarObjects.KindOf(i)); k.State = 1; _asked++; }
        }
        // What has such a shell is a room. The game loads the outer walls first (level 3, which has no stand-ins) and the rooms last; as stand-ins the rooms stood there alone, lit by the sun, and one saw into the base from outside. So rooms get none, nor does what stands in them.
        // Rooms of the aliens hold shells on this layer that only tell the game what hides what; its camera never draws them. As stand-ins they were drawn, and their shader's colour is a distance over a number that can be 0:
        // endless brightness, which the bloom spread to a big white patch (KI-81).
        private static readonly int Occluder = LayerMask.NameToLayer("Occluder");
        private static bool Known(Kind k)
        {
            if (k.Asked != null && k.Asked.MoveNext()) return false; GameObject o = null; bool there = k.Asked != null && k.Asked.TryGetPrefab(out o); k.Asked = null; if (!there || o == null) { k.State = 3; return true; }
            var parts = new List<Part>(); var skip = new HashSet<Renderer>(); var home = o.transform.worldToLocalMatrix; Bounds all = default;
            foreach (var g in o.GetComponentsInChildren<LODGroup>(true))
            {
                var levels = g.GetLODs(); int use = -1; for (int i = levels.Length - 1; i >= 0 && use < 0; i--) foreach (var r in levels[i].renderers) if (r is MeshRenderer) { use = i; break; }
                for (int i = 0; i < levels.Length; i++) if (i != use) foreach (var r in levels[i].renderers) if (r != null) skip.Add(r); if (use >= 0) foreach (var r in levels[use].renderers) if (r != null) skip.Remove(r);
            }
            foreach (var r in o.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.gameObject.layer == Occluder) { var shell = r.GetComponent<MeshFilter>(); if (shell == null || shell.sharedMesh == null) continue; var to = home * r.transform.localToWorldMatrix; var wide = shell.sharedMesh.bounds; for (int c = 0; c < 8; c++) { var p = to.MultiplyPoint3x4(wide.center + Vector3.Scale(wide.extents, new Vector3((c & 1) * 2 - 1, (c >> 1 & 1) * 2 - 1, (c >> 2) * 2 - 1))); if (!k.Room) { k.Room = true; k.Shell = new Bounds(p, Vector3.zero); } else k.Shell.Encapsulate(p); } continue; }
                if (skip.Contains(r) || !r.enabled || FishSchools.Is(r)) continue; /* without its script all fish of a school lie on top of each other, in one still lump */ bool on = true; for (var t = r.transform; t != null && t != o.transform; t = t.parent) on &= t.gameObject.activeSelf; var f = r.GetComponent<MeshFilter>(); if (!on || f == null || f.sharedMesh == null) continue;
                var skins = r.sharedMaterials; bool solid = skins.Length > 0; foreach (var m in skins) solid &= m != null && RayMaterials.IsSolid(m); if (!solid) continue; bool alive = Replaced.IsAlive(r); foreach (var m in skins) { Replaced.Found(m, alive); RawShine.Found(m); TextureSharpness.Found(m); GlowLevels.Found(m); }
                var at = home * r.transform.localToWorldMatrix; parts.Add(new Part { Mesh = f.sharedMesh, Skins = skins, At = at }); var b = f.sharedMesh.bounds; var here = new Bounds(at.MultiplyPoint3x4(b.center), Vector3.Scale(b.size, at.lossyScale)); if (parts.Count == 1) all = here; else all.Encapsulate(here);
            }
            k.Parts = parts.ToArray(); k.Size = all.size.magnitude; k.State = parts.Count > 0 && !k.Room ? 2 : 3; return true;
        }

        // ---- In the world ----
        private static void Add(int i)
        {
            ref var t = ref _things[i]; var kind = _kinds[t.Kind]; if (kind.State != 2) return; int c = CellOf(i); var cell = _cells[c]; if (!cell.Seen || cell.Awake && cell.Left <= 0) return; // comes up again with the next choice
            var s = new Shown { Cell = c, Drawn = new Renderer[kind.Parts.Length] }; var place = Matrix4x4.TRS(t.At, t.Turn, t.Scale);
            for (int n = 0; n < kind.Parts.Length; n++)
            {
                ref var p = ref kind.Parts[n]; MeshRenderer r = null; while (_spare.Count > 0 && r == null) r = _spare.Pop();
                if (r == null) { var g = new GameObject("Photic stand-in", typeof(MeshFilter), typeof(MeshRenderer)); g.transform.SetParent(Root, false); r = g.GetComponent<MeshRenderer>(); _ours.Add(r.GetInstanceID()); r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; _block.SetFloat(Outdoors, 1); r.SetPropertyBlock(_block); }
                var at = place * p.At; var tr = r.transform; tr.SetPositionAndRotation(at.GetColumn(3), at.rotation); tr.localScale = at.lossyScale; r.GetComponent<MeshFilter>().sharedMesh = p.Mesh; r.sharedMaterials = p.Skins; r.SetFadeAmount(cell.Left); r.gameObject.SetActive(true); s.Drawn[n] = r;
            }
            _shown[i] = s;
        }
        private static int CellOf(int thing) { int a = 0, b = _cells.Length - 1; while (a < b) { int m = (a + b + 1) / 2; if (_cells[m].First <= thing) a = m; else b = m - 1; } return a; }
        private static void Drop(int i) { if (!_shown.TryGetValue(i, out var s)) return; _shown.Remove(i); foreach (var r in s.Drawn) if (r != null) { r.gameObject.SetActive(false); _spare.Push((MeshRenderer)r); } }
        private static void Clear()
        {
            _gone.AddRange(_shown.Keys); foreach (int i in _gone) Drop(i); _gone.Clear(); _fading.Clear(); _now = null; if (_cells != null) foreach (var c in _cells) { c.Awake = c.Seen = false; c.Left = 1; }
        }
    }
}
