using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Jobs;
using Object = UnityEngine.Object;

namespace Photic
{
    /// Keeps the ray tracing scene in step with the game, a little work each frame.
    /// Finding and copying objects is spread out; positions are read every frame on background threads.
    [DefaultExecutionOrder(-20000)]
    public unsafe class RayScene : MonoBehaviour
    {
        private struct Row3 { public Vector4 A, B, C; }

        private class Item
        {
            public Renderer Renderer; public bool Dead; /* a lamp of an abandoned base */ public MeshFilter Filter; // no filter on animated objects
            public GameObject Object; public int Id, Slot, MeshId, Seen; public int Listing, ListAt; public bool Changed, Gone; /* in _changes; no longer in the scene */ public uint ToldMesh, ToldFlags; public bool Layer, Land; // painted over the ground; part of the ground
            public RayMesh Mesh;
            public int[] MaterialIds;      // every material on the object, to notice changes
            public int[] Used;             // those of the parts we trace
            public uint[] Table;           // and where they are in the material table
            public bool Cutout, Glows, Indoors, Still, Soft, Creature; // Still: large scenery that never moves; silt lies on it (silt.hlsl)
            public bool Pod;               // belongs to the escape pod
            public int Looks;             // the game sets an object's surroundings a little after making it, so look more than once
            public Setting Kind;          // the slider it listens to as a light source
            public RayBones.Bender Bender; // for animated objects
            public Animator Hidden; // its skeleton is hidden, see HiddenBones
            public Vehicle Craft;         // the vehicle it belongs to
            public int Born = -1;          // picture in which it appeared, while its shadow fades in
            public float Power = 1;        // 0 when a base has lost power and its glowing parts are dark
        }

        private struct ReadPositions : IJobParallelForTransform
        {
            [NativeDisableParallelForRestriction] public NativeArray<Row3> Rows;
            [ReadOnly] public NativeArray<Matrix4x4> FromBone;
            public NativeArray<byte> Moved;
            public void Execute(int i, TransformAccess t)
            {
                var m = t.localToWorldMatrix;
                if (FromBone[i].m33 != 0) m *= FromBone[i];
                var r = new Row3 { A = m.GetRow(0), B = m.GetRow(1), C = m.GetRow(2) };
                var old = Rows[i];
                if (r.A.x == old.A.x && r.A.y == old.A.y && r.A.z == old.A.z && r.A.w == old.A.w && r.B.x == old.B.x && r.B.y == old.B.y && r.B.z == old.B.z && r.B.w == old.B.w
                    && r.C.x == old.C.x && r.C.y == old.C.y && r.C.z == old.C.z && r.C.w == old.C.w) return;
                Rows[i] = r;
                Moved[i] = 1;
            }
        }

        // Time limits per frame on the main thread, in milliseconds.
        private const double CheckBudget = 0.5, SendBudget = 1.5, LoadingBudget = 25, GroundBudget = 0.7;
        private const float LookEvery = 0.3f, SendEvery = 0.1f, LongestWait = 1f;
        private const float SmallestSize = 0.12f, SmallestGlow = 0.04f; // metres; leaves out bubbles and other specks, but keeps small things that glow

        private readonly Dictionary<int, Item> _byId = new Dictionary<int, Item>();
        private readonly List<Item> _items = new List<Item>();     // same order as the native scene
        private readonly List<Renderer> _waiting = new List<Renderer>();
        private readonly List<Renderer> _newMesh = new List<Renderer>(); // waiting for a moment when the render thread is idle
        private float _newMeshSince;
        private readonly HashSet<int> _waitingIds = new HashSet<int>(), _lowerDetail = new HashSet<int>();
        private readonly List<Material> _shared = new List<Material>();
        private readonly Stopwatch _clock = new Stopwatch();
        private RayMaterials _materials;
        private RayMeshes _meshes;
        private RayBones _bones; private readonly List<RayBones.Bender> _benders = new List<RayBones.Bender>();
        /// Animated things that follow their real pose now, and all their bones.
        public string BentInfo => $"{_bones.Count} of {_benders.Count} animated things bent, {_bones.BoneCount} bones, {_opened} skeletons laid open ({_hidden.Count} parts still hidden), longest {_openMs:0.00} ms";
        private readonly List<Item> _hidden = new List<Item>(); private int _opened, _nextHidden; private double _openMs; private readonly List<Item> _again = new List<Item>();
        // Lays open one hidden skeleton close to the player, and takes its parts into the scene again.
        private readonly List<KeyValuePair<float, Item>> _closest = new List<KeyValuePair<float, Item>>(); private static readonly Comparison<KeyValuePair<float, Item>> NearFirst = (x, y) => x.Key.CompareTo(y.Key);
        private void OpenBones(Vector3 eye)
        {
            // The nearest first: taking turns, a fabricator the player walked up to stayed wrong for more than 15 s in a base with many of them.
            _closest.Clear(); int all = _hidden.Count, look = Math.Min(200, all);
            for (int k = 0; k < look; k++)
            {
                var i = _hidden[_nextHidden++ % all]; if (i.Renderer == null) continue; bool open = i.Hidden == null || i.Hidden.hasTransformHierarchy; float far = open ? -1 : i.Renderer.bounds.SqrDistance(eye);
                if (open || far <= RayBones.Reach * RayBones.Reach && i.Renderer.isVisible) _closest.Add(new KeyValuePair<float, Item>(far, i));
            }
            _closest.Sort(NearFirst);
            for (int n = 0; n < Math.Min(16, _closest.Count); n++)
            {
                var item = _closest[n].Value; var a = item.Hidden;
                var t = System.Diagnostics.Stopwatch.StartNew(); if (a != null && !HiddenBones.Open(a)) continue; _opened++; _openMs = Math.Max(_openMs, t.Elapsed.TotalMilliseconds);
                _again.Clear(); foreach (var i in _hidden) if (i.Hidden == a) _again.Add(i);
                foreach (var i in _again) { var r = i.Renderer; if (i.Born < 0) _swapped.Add(i.Id); Remove(i); if (r != null && _waitingIds.Add(r.GetInstanceID())) _waiting.Add(r); }
                return;
            }
        }
        /// For tests: off leaves everything in its resting pose.
        public static bool Bending = true; private static readonly List<RayBones.Bender> None = new List<RayBones.Bender>();
        private TransformAccessArray _transforms;
        private NativeArray<Row3> _rows;
        private NativeArray<Matrix4x4> _fromBone; // all zero for plain objects
        private int _mask = ~0;
        private NativeArray<byte> _moved; private uint[] _movedAt = new uint[1024]; // one per thing: moved since the plugin was last told
        private JobHandle _job;
        private bool _reading; private int _glowAt;
        private readonly List<Renderer> _found = new List<Renderer>();
        private int _step, _at, _round;
        private float _nextLook, _nextSend;
        private NativeRays.Instance[] _instances = new NativeRays.Instance[4096];
        private uint[] _materialOf = new uint[8192];

        /// Main thread time of the last frame, split by kind of work.
        /// Ask (getting mesh buffers) and Copy (textures) are parts of Send.
        public struct Cost { public double Find, Check, Send, Submit, Ask, Copy; public double Total => Find + Check + Send + Submit; }
        public Cost LastCost { get; private set; }
        private Cost _cost;
        /// Called for the player's camera, while the ray tracer still has everything where it was last frame.
        public event Action<Camera> AfterUpdate; // runs for the player's camera, once this frame's changes are packed up
        public int Rounds => _round;
        public int Objects => _items.Count;
        public int Waiting => _waiting.Count + _newMesh.Count;
        public int AskedIdle, AskedLate; // batches of new meshes sent while the render thread was idle, or because they had waited too long
        public string MaterialInfo => $"{_materials.InUse} materials, {_materials.TexturesInUse} textures";
        public int FramesMoved { get; private set; }

        public static RayScene Create()
        {
            var go = new GameObject("Photic ray scene") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<SceneCleanerPreserve>();
            return go.AddComponent<RayScene>();
        }

        private void Awake()
        {
            _materials = new RayMaterials();
            _meshes = new RayMeshes(); _bones = new RayBones(); Ground.Begin(this);
            _transforms = new TransformAccessArray(4096);
            _rows = new NativeArray<Row3>(4096, Allocator.Persistent);
            _fromBone = new NativeArray<Matrix4x4>(4096, Allocator.Persistent);
            _moved = new NativeArray<byte>(4096, Allocator.Persistent);
        }
        private void OnEnable() { Camera.onPreCull += BeforeCamera; Application.onBeforeRender += AskAgain; }
        private void OnDisable() { Camera.onPreCull -= BeforeCamera; Application.onBeforeRender -= AskAgain; FinishReading(); }
        private void OnDestroy()
        {
            FinishReading(); _bones.Dispose();
            for (int i = _items.Count - 1; i >= 0; i--) Remove(_items[i]);
            NativeRays.SetScene(_instances, 0, _materialOf, 0, _materials.Table, 0);
            _transforms.Dispose(); _rows.Dispose(); _fromBone.Dispose(); _moved.Dispose(); _materials.Dispose();
        }

        private void FinishReading() { if (_reading) { _job.Complete(); _reading = false; } }

        // A full look round takes a third of a second or more. Close by that would show: a fish that was just picked up would keep its reflection. So near things are checked every frame.
        private readonly List<Item> _near = new List<Item>();
        private void NoteNear(Vector3 eye)
        {
            _near.Clear(); foreach (var i in _items) { var p = _rows[i.Slot]; if (_near.Count < 600 && (new Vector3(p.A.w, p.B.w, p.C.w) - eye).sqrMagnitude < 30 * 30) _near.Add(i); }
        }
        private void DropHidden()
        {
            for (int n = _near.Count - 1; n >= 0; n--)
            {
                var i = _near[n]; if (i.Renderer != null && (Ground.Knows(i.Id) || i.Renderer.enabled && i.Object.activeInHierarchy)) continue;
                _near.RemoveAt(n); if (!i.Gone) Remove(i);
            }
        }
        // Runs early in the frame, when the render thread is most likely to be idle.
        private void Update()
        {
            Running.Doing = "looking through the scene and sending shapes"; FinishReading();
            LastCost = _cost; _cost = default; DropHidden();
            bool loading = WaitScreen.IsWaiting;
            if (_settings != Settings.Version) { _settings = Settings.Version; _materials.ApplyNearby(); _materials.ApplyShine(); _compare = true; }
            _materials.Repaint();
            if (!ReferenceEquals(_aboard, Glass.Aboard)) { _aboard = Glass.Aboard; _compare = true; }
            if (GlowStrengths.Changed()) _materials.ApplyStrengths();
            if (LightChange.Watching) { int n = _near.Count / 3 + 1; for (int k = 0; k < n && _near.Count > 0; k++) { var i = _near[_glowAt++ % _near.Count]; if (i.Glows) ReadState(i); } }
            _meshes.DropRefilled(); foreach (var m in _meshes.Went) if (m.Shared) _compare = true; else if (m.User is Item i && !i.Gone) Change(i); _meshes.Went.Clear(); // or a block of ground that is used again stands in its new place with its old shape until something else changes
            var active = RenderTexture.active;

            _clock.Restart();
            if (_step == 0 && Time.unscaledTime >= _nextLook)
            {
                _found.Clear();
                _found.AddRange(Object.FindObjectsOfType<MeshRenderer>());
                _step = 1; _at = 0; _round++; if (_round % 8 == 0) _tooSmall.Clear();
                _cost.Find = _clock.Elapsed.TotalMilliseconds;
            }
            else if (_step == 1) { _found.AddRange(Object.FindObjectsOfType<SkinnedMeshRenderer>()); ReadDetailLevels(); _step = 2; _cost.Find = _clock.Elapsed.TotalMilliseconds; }
            else if (_step >= 2)
            {
                Check(loading ? LoadingBudget : CheckBudget);
                _cost.Check = _clock.Elapsed.TotalMilliseconds;
            }

            _clock.Restart();
            // With a lot to catch up on, send every frame. Otherwise save them up, because each batch sends the whole object list again.
            if (_waiting.Count > 0 && (loading || _waiting.Count > 200 || Time.unscaledTime >= _nextSend))
            {
                Send(loading ? LoadingBudget : SendBudget, loading);
                _nextSend = Time.unscaledTime + SendEvery;
                _cost.Send = _clock.Elapsed.TotalMilliseconds;
            }
            RenderTexture.active = active;
            if (_newMesh.Count > 0) NativeRays.Mark(); Running.Doing = null;
        }

        // Asking Unity for a mesh's buffers waits until the render thread has finished everything it was given.
        // So look twice per frame whether it already has, and only insist when something has waited too long.
        private void SendNewMeshes(bool last)
        {
            if (_newMesh.Count == 0) return;
            bool idle = NativeRays.CaughtUp;
            if (!idle && !(last && Time.unscaledTime - _newMeshSince > LongestWait)) { if (!last) NativeRays.Mark(); return; }
            if (idle) AskedIdle++; else AskedLate++;
            FinishReading();
            var active = RenderTexture.active;
            _clock.Restart();
            int n = 0;
            while (n < _newMesh.Count && (n < 2 || _clock.Elapsed.TotalMilliseconds < SendBudget))
            {
                var r = _newMesh[n++];
                if (r == null) continue;
                _waitingIds.Remove(r.GetInstanceID());
                if (r.gameObject.activeInHierarchy && !Ground.Hidden(r.GetInstanceID()) && Wanted(r) && (!_byId.TryGetValue(r.GetInstanceID(), out var old) || !Same(old))) Add(r, true);
            }
            _newMesh.RemoveRange(0, n);
            _newMeshSince = Time.unscaledTime;
            _cost.Send += _clock.Elapsed.TotalMilliseconds;
            RenderTexture.active = active;
        }
        private void AskAgain() { SendNewMeshes(true); }

        private void LateUpdate()
        {
            Running.Doing = "sending shapes of the ground"; SendNewMeshes(false); _clock.Restart(); Ground.Tick(WaitScreen.IsWaiting ? LoadingBudget : GroundBudget); _cost.Send += _clock.Elapsed.TotalMilliseconds; Running.Doing = null;
            if (_items.Count == 0) return;
            if (_fadeEnds != int.MaxValue && Picture > _fadeEnds + 15) EndFades(); // done fading: rays go faster past things that are simply there
            _job = new ReadPositions { Rows = _rows, FromBone = _fromBone, Moved = _moved }.Schedule(_transforms); _job = _bones.Read(_job, _rows.GetUnsafeReadOnlyPtr());
            JobHandle.ScheduleBatchedJobs();
            _reading = true;
        }

        private void BeforeCamera(Camera cam)
        {
            var eye = Watch.Camera; if (eye != null && eye.isActiveAndEnabled ? cam != eye : !cam.CompareTag("MainCamera")) return; // while loading there is none, but the scene still has to reach the card
            if (cam.cullingMask != 0) _mask = cam.cullingMask;
            Running.Doing = "handing the scene to the graphics card"; _clock.Restart();
            FinishReading();
            _bones.Send();
            _pace = Mathf.Lerp(_pace, Mathf.Clamp(Time.unscaledDeltaTime, 0.004f, 0.1f), 0.05f);
            if (NativeRays.SceneLost) { _all = true; Lost++; } if (Pending) SendChanges();
            SendMoves();
            NativeRays.Budget = WaitScreen.IsWaiting ? 500000u : 60000u; var f = new NativeRays.Frame { TriangleBudget = NativeRays.Budget, Check = NativeRays.InFrame ? 2 : 0 };
            NativeRays.Submit(ref f);
            AfterUpdate?.Invoke(cam); Running.Doing = null;
            _cost.Submit = _clock.Elapsed.TotalMilliseconds;
        }

        private readonly Dictionary<int, int[]> _levels = new Dictionary<int, int[]>(); private readonly List<int> _lower = new List<int>(); private static readonly int[] None_ = new int[0];
        private readonly HashSet<int> _tooSmall = new HashSet<int>(); private readonly List<KeyValuePair<float, Renderer>> _keyed = new List<KeyValuePair<float, Renderer>>(); private static readonly Comparison<KeyValuePair<float, Renderer>> FarFirst = (a, b) => b.Key.CompareTo(a.Key);
        private void ReadDetailLevels()
        {
            // Asking a group for its levels makes a heap of garbage, and they hardly ever change: each is asked once, and again now and then.
            _lowerDetail.Clear(); if (_round % 64 == 0) _levels.Clear();
            foreach (var g in Object.FindObjectsOfType<LODGroup>())
            {
                int id = g.GetInstanceID();
                if (!_levels.TryGetValue(id, out var lower))
                {
                    var lods = g.GetLODs(); _lower.Clear();
                    for (int i = 1; i < lods.Length; i++)
                        foreach (var r in lods[i].renderers) if (r != null && Array.IndexOf(lods[0].renderers, r) < 0) _lower.Add(r.GetInstanceID());
                    _levels[id] = lower = _lower.Count > 0 ? _lower.ToArray() : None_;
                }
                foreach (int r in lower) _lowerDetail.Add(r);
            }
        }

        /// False for helper shapes on layers the player's camera leaves out, such as the boxes that keep water out of vehicles.
        public bool Drawn(Renderer r) => (_mask >> r.gameObject.layer & 1) != 0;

        // World bounds grow and shrink as a thing turns, so for small things look at the object's own size instead.
        private static bool BigEnough(Renderer r) => BigEnough(r, SmallestSize) || (BigEnough(r, SmallestGlow) && AnyGlow(r));
        private static readonly List<Material> _look = new List<Material>();
        private static bool AnyGlow(Renderer r)
        {
            r.GetSharedMaterials(_look);
            foreach (var m in _look) if (RayMaterials.Glows(m)) return true;
            return false;
        }
        private static bool BigEnough(Renderer r, float size)
        {
            float limit = size * size * 0.25f;
            float around = r.bounds.extents.sqrMagnitude;
            if (around <= limit || around > limit * 3) return around > limit;
            var s = r as SkinnedMeshRenderer;
            var f = s == null ? r.GetComponent<MeshFilter>() : null;
            var mesh = f != null ? f.sharedMesh : null;
            if (s == null && mesh == null) return false;
            return Vector3.Scale(s != null ? s.localBounds.extents : mesh.bounds.extents, r.transform.lossyScale).sqrMagnitude > limit;
        }

        /// True for objects that belong in the scene, whatever their materials.
        public bool Wanted(Renderer r) => r.enabled && !StandIns.Has(r.GetInstanceID()) && Drawn(r) && BigEnough(r) && !_lowerDetail.Contains(r.GetInstanceID()) && !r.isPartOfStaticBatch && !(Player.main != null && r.transform.IsChildOf(Player.main.transform));

        // Blocks of ground come and go by themselves, see Ground.cs, and most of them are in store. Here only those are looked at that are traced, in case their materials change, and any that Ground does not know.
        private bool LeaveToGround(int id)
        {
            if (!Ground.Piece(id)) return false; bool traced = _byId.TryGetValue(id, out var item); if (!Ground.Knows(id)) return false; if (!traced) return true; item.Seen = _round; return !Look(item, _eyeAt, id);
        }
        private Vector3 _eyeAt;
        internal void PutIn(Renderer r) { int id = r.GetInstanceID(); FinishReading(); if (_byId.ContainsKey(id) || !r.gameObject.activeInHierarchy || !Wanted(r)) return; _swapped.Add(id); Add(r, true); }
        internal void TakeOut(int id) { if (_byId.TryGetValue(id, out var item)) { FinishReading(); Remove(item); } }
        /// Sends the shape of something that will be put in later, and keeps it until Release.
        internal RayMesh Prepare(Renderer r)
        {
            if (r == null) return null; var f = r.GetComponent<MeshFilter>(); var mesh = f != null ? f.sharedMesh : null; if (mesh == null || mesh.vertexCount == 0 || !mesh.isReadable) return null; r.GetSharedMaterials(_shared); ulong use = 0;
            for (int k = 0; k < Math.Min(Math.Min(mesh.subMeshCount, _shared.Count), 64); k++) if (RayMaterials.IsTraced(_shared[k]) && mesh.GetTopology(k) == MeshTopology.Triangles && mesh.GetIndexCount(k) >= 3) use |= 1ul << k; if (use == 0) return null;
            var key = new RayMeshes.Key { Mesh = mesh.GetInstanceID(), Parts = use }; return _meshes.TryTake(key, out var m) ? m : _meshes.Send(mesh, key, OnlyGlows(use));
        }
        internal void Release(RayMesh m) => _meshes.Drop(m);

        // Goes through everything found, a slice at a time: notes what is still there, what changed and what is new.
        private void Check(double budget)
        {
            var watcher = Watch.Camera; var here = _eyeAt = watcher != null ? watcher.transform.position : Vector3.zero;
            for (int n = 0; _step == 2 && _at < _found.Count; _at++)
            {
                if ((++n & 15) == 0 && _clock.Elapsed.TotalMilliseconds > budget) return;
                // Every question to Unity costs time, and there are thousands of things. So what is known already gets as few as possible, and what is known to be left out none at all.
                var r = _found[_at]; if (ReferenceEquals(r, null)) continue; int id = r.GetInstanceID(); if (LeaveToGround(id) || StandIns.Has(id)) continue; // stand-ins are too far away for the light here
                bool known = _byId.TryGetValue(id, out var item), all = _round % 8 == 0, glass = Glass.Has(id), small = !known && _tooSmall.Contains(id); if (small && !all && !glass || r == null) continue;
                // How big a thing is hardly changes, and is the slowest to find out: only every eighth round.
                var thing = known ? item.Object : r.gameObject; if (!thing.activeInHierarchy) continue;
                if (all || !known && !small) NearFog.Look(r); if (all || glass || !known && !small) Glass.Look(r); // the materials of a known thing are compared below
                if (!r.enabled || (_mask >> thing.layer & 1) == 0 || small && !all) continue;
                if (known && !all ? _lowerDetail.Contains(id) || r.isPartOfStaticBatch : !Wanted(r)) { if (!known && !_lowerDetail.Contains(id)) _tooSmall.Add(id); continue; }
                if (known)
                {
                    if (item.Mesh.Stale || Look(item, here, id) && !Same(item)) { Glass.Look(r); if (item.Mesh.Stale) Remove(item); else item.Seen = _round; if (_waitingIds.Add(id)) _waiting.Add(r); Changed++; continue; } // the old one stays until the new one is ready, or its shadow would be gone for a moment
                    item.Seen = _round;
                    if (item.Glows || item.Looks < 3) ReadState(item);
                    continue;
                }
                if (_waitingIds.Add(id)) _waiting.Add(r);
            }
            // What is left to do at the end of a round goes one step in each frame. While loading nobody sees a stutter.
            var eyes = Watch.Camera; bool loading = WaitScreen.IsWaiting;
            if (_step == 2)
            {
                for (int i = _items.Count - 1; i >= 0; i--) if (_items[i].Seen != _round) Remove(_items[i]);
                _meshes.FreeIdle(); Glass.LookedRound(); _step = 3; if (!loading) return;
            }
            if (_step == 3) { if (eyes != null) NoteNear(eyes.transform.position); _step = 4; if (!loading) return; }
            if (_step == 4) { if (eyes != null && Bending) OpenBones(eyes.transform.position); _step = 5; if (!loading) return; }
            if (_step == 5) { _step = 6; if (eyes != null && _bones.Choose(Bending ? _benders : None, eyes.transform.position)) foreach (var b in _benders) { var i = _items[b.Slot]; if (i.ToldMesh != (b.Id != 0 ? b.Id : b.Of.Id)) Change(i); } if (_round % 8 == 0) LookForMissed(); if (!loading) return; }
            if (_waiting.Count > 1)
            {
                // Nearest last, because the list is emptied from the end.
                var cam = Watch.Camera;
                var eye = cam != null ? cam.transform.position : Vector3.zero;
                var keyed = _keyed; keyed.Clear();
                foreach (var r in _waiting) if (r != null) keyed.Add(new KeyValuePair<float, Renderer>(r.bounds.SqrDistance(eye), r));
                keyed.Sort(FarFirst);
                _waiting.Clear(); _waitingIds.Clear();
                foreach (var r in _newMesh) if (r != null) _waitingIds.Add(r.GetInstanceID());
                foreach (var k in keyed) { _waiting.Add(k.Value); _waitingIds.Add(k.Value.GetInstanceID()); }
                keyed.Clear();
            }
            _found.Clear();
            _step = 0;
            _nextLook = Time.unscaledTime + (WaitScreen.IsWaiting ? 0 : LookEvery);
        }

        private static Mesh MeshOf(Renderer r, MeshFilter f) => r is SkinnedMeshRenderer s ? s.sharedMesh : f != null ? f.sharedMesh : null;

        // Animated objects are placed by the bone nearest the root of their skeleton: they move and turn, but do not bend.
        private static Transform PlacedBy(Renderer r, Mesh mesh, out Matrix4x4 fromBone)
        {
            fromBone = default;
            if (!(r is SkinnedMeshRenderer s)) return r.transform;
            var bones = s.bones; var poses = mesh.bindposes;
            int best = -1, least = int.MaxValue;
            for (int i = 0; i < bones.Length && i < poses.Length; i++)
            {
                if (bones[i] == null) continue;
                int depth = 0;
                for (var p = bones[i]; p != null; p = p.parent) depth++;
                if (depth < least) { least = depth; best = i; }
            }
            if (best < 0) return r.transform;
            fromBone = poses[best];
            return bones[best];
        }

        private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        private static readonly int PowerLoss = Shader.PropertyToID("_UwePowerLoss"), Exposure = Shader.PropertyToID("_ExposureIBL"), IsOutdoors = Shader.PropertyToID("_Outdoors");

        private static MaterialPropertyBlock _asked;
        /// Whether the game counts a thing as inside a base or vehicle.
        internal static bool IsIndoors(Renderer r) { if (!r.HasPropertyBlock()) return false; _asked = _asked ?? new MaterialPropertyBlock(); r.GetPropertyBlock(_asked); return IsIndoors(_asked); }
        private static bool IsIndoors(MaterialPropertyBlock b) => b.GetVector(Exposure).w != 0 && b.GetFloat(IsOutdoors) == 0;
        // TRIAL(T-170): when the escape pod is hit, the game dims the even light in it to let the red alarm lamps show, but the white ring on its ceiling goes on glowing. There that ring lights nothing; here its light drowned the red. So the pod's glowing parts give the same share of their light as the even light has left.
        public static bool PodGlowFollows = true; private static float _podLight = 1; private static int _podAt = -1;
        /// The even light in the pod, as a share of what it is when the pod is whole.
        public static float PodLight
        {
            get
            {
                if (_podAt == Time.frameCount) return _podLight; _podAt = Time.frameCount; _podLight = 1; var pod = EscapePod.main; var c = pod != null ? pod.escapePodCinematicControl : null; if (!PodGlowFollows || c == null || c.interiorSky == null || c.lightingControl == null) return 1;
                foreach (var s in c.lightingControl.skies) if (s.sky == c.interiorSky && s.masterIntensities.Length > 0 && s.diffIntensities.Length > 0) { float whole = s.masterIntensities[0] * s.diffIntensities[0]; if (whole > 0) _podLight = Mathf.Clamp01(c.interiorSky.MasterIntensity * c.interiorSky.DiffIntensity / whole); } return _podLight;
            }
        }

        // Whether the object is inside a base, and whether its glowing parts have power. The game keeps both on the object itself.
        private void ReadState(Item item)
        {
            if (item.Looks++ == 0) { item.Pod = item.Renderer.GetComponentInParent<EscapePod>() != null; if (item.Dead = BaseLamps.Dead(item.Renderer)) BaseLamps.Leave(item.Renderer); }
            bool lamp = item.Kind == Settings.BaseInside || item.Kind == Settings.BaseOutside; if (!lamp && !item.Dead && !item.Renderer.HasPropertyBlock()) return;
            item.Renderer.GetPropertyBlock(_block);
            float power = 1 - Mathf.Clamp01(_block.GetFloat(PowerLoss)); if (item.Pod) power *= PodLight; if (item.Dead && BaseLamps.Dark) power = 0;
            bool indoors = IsIndoors(_block); if (lamp) { var kind = indoors ? Settings.BaseInside : Settings.BaseOutside; if (kind != item.Kind) { item.Kind = kind; Change(item); } BaseLamps.Set(item.Renderer, _block, kind); }
            if (power == item.Power && indoors == item.Indoors) return;
            LightChange.Panel(Mathf.Abs(power - item.Power)); item.Power = power; item.Indoors = indoors; Change(item);
        }
        private static Setting Kind(Renderer r)
        {
            if (r.GetComponentInParent<Vehicle>() != null) return Settings.GlowVehicle;
            var sub = r.GetComponentInParent<SubRoot>(); if (sub != null && sub.isCyclops) return Settings.GlowVehicle;
            if (BaseLamps.Any(r)) return Settings.BaseOutside; // or inside: ReadState
            if (r.GetComponentInParent<Creature>() != null || r.GetComponentInParent<VFXSchoolFish>() != null) return Settings.GlowCreature;
            string name = "";
            r.GetSharedMaterials(Seen); foreach (var m in Seen) if (m != null) name += m.name.ToLowerInvariant() + " ";
            bool Has(params string[] parts) => Array.Exists(parts, p => name.Contains(p));
            if (Has("fish", "school", "creature")) return Settings.GlowCreature;
            return Has("coral", "kelp", "plant", "flora", "tree", "mushroom", "flower", "vine", "grass", "seed", "jelly", "root", "anemone") ? Settings.GlowPlant : Settings.GlowOther;
        }
        private static readonly List<Material> Seen = new List<Material>();
        private int _settings = -1; private Vehicle _aboard; // the vehicle around the eye: the view out of its glass goes past its own hull and arms
        public int IndoorObjects { get { int n = 0; foreach (var i in _items) if (i.Indoors) n++; return n; } }

        // Comparing shape and materials is the slowest part. Things further than 40 m away take turns, one in four each round.
        private bool Look(Item i, Vector3 eye, int id) { if ((_round + id & 3) == 0) return true; var p = _rows[i.Slot]; return (new Vector3(p.A.w, p.B.w, p.C.w) - eye).sqrMagnitude < 40 * 40; }
        private bool Same(Item i)
        {
            if (i.Mesh.Stale) return false;
            var mesh = MeshOf(i.Renderer, i.Filter);
            if (mesh == null || mesh.GetInstanceID() != i.MeshId) return false;
            i.Renderer.GetSharedMaterials(_shared);
            if (_shared.Count != i.MaterialIds.Length) return false;
            for (int k = 0; k < _shared.Count; k++) if ((_shared[k] != null ? _shared[k].GetInstanceID() : 0) != i.MaterialIds[k]) return false;
            return true;
        }

        private void Send(double budget, bool ask)
        {
            while (_waiting.Count > 0 && _clock.Elapsed.TotalMilliseconds < budget)
            {
                var r = _waiting[_waiting.Count - 1];
                _waiting.RemoveAt(_waiting.Count - 1);
                if (r == null) continue;
                _waitingIds.Remove(r.GetInstanceID());
                if (r.gameObject.activeInHierarchy && !Ground.Hidden(r.GetInstanceID()) && Wanted(r) && (!_byId.TryGetValue(r.GetInstanceID(), out var old) || !Same(old)) && !Add(r, ask))
                {
                    if (_newMesh.Count == 0) _newMeshSince = Time.unscaledTime;
                    _newMesh.Add(r); _waitingIds.Add(r.GetInstanceID());
                }
            }
            if (Waiting == 0) _waitingIds.Clear();
        }

        // Returns false if the object needs a mesh we do not have yet and may not ask for now.
        private bool Add(Renderer r, bool ask)
        {
            var filter = r.GetComponent<MeshFilter>();
            var mesh = MeshOf(r, filter);
            _byId.TryGetValue(r.GetInstanceID(), out var before); if (mesh == null || mesh.vertexCount == 0) { if (before != null) Remove(before); return true; }
            r.GetSharedMaterials(_shared);
            int parts = FishSchools.Is(r) ? 0 : Math.Min(Math.Min(mesh.subMeshCount, _shared.Count), 64); // schools: see FishSchools
            var ids = new int[_shared.Count];
            for (int k = 0; k < ids.Length; k++) ids[k] = _shared[k] != null ? _shared[k].GetInstanceID() : 0;
            ulong use = 0; int used = 0;
            for (int k = 0; k < parts; k++)
                if (RayMaterials.IsTraced(_shared[k]) && mesh.GetTopology(k) == MeshTopology.Triangles && mesh.GetIndexCount(k) >= 3) { use |= 1ul << k; used++; }

            var key = new RayMeshes.Key { Mesh = mesh.GetInstanceID(), Parts = use };
            if (!ask && used > 0 && !mesh.isReadable && !_meshes.Knows(key)) return false;
            var item = new Item { Renderer = r, Object = r.gameObject, Filter = filter, Id = r.GetInstanceID(), MeshId = mesh.GetInstanceID(), Seen = _round, MaterialIds = ids, Used = new int[used], Table = new uint[used] };
            // Objects with nothing to trace are kept too, so they are not looked at again every round.
            double t0 = _clock.Elapsed.TotalMilliseconds;
            if (!_meshes.TryTake(key, out item.Mesh)) item.Mesh = used > 0 ? _meshes.Send(mesh, key, OnlyGlows(use)) : new RayMesh { Key = key, Uses = 2 };
            if (item.Mesh.User == null) item.Mesh.User = item; else item.Mesh.Shared = true;
            double t1 = _clock.Elapsed.TotalMilliseconds; _cost.Ask += t1 - t0;
            // Pieces of ground come and go by the dozen, and all with the same material are of the same sort.
            bool land = Ground.Piece(item.Id) && used > 0, alive, creature; Setting sort = null; if (land && _landKinds.TryGetValue(ids[0], out var known)) { alive = known.alive; sort = known.kind; creature = false; }
            else { alive = Replaced.IsAlive(r); creature = alive && Replaced.IsCreature(r); if (land && !creature) { if (_landKinds.Count > 2000) _landKinds.Clear(); _landKinds[ids[0]] = (alive, sort = Kind(r)); } }
            for (int k = 0, n = 0; k < parts; k++)
            {
                if ((use >> k & 1) == 0) continue;
                int at = _materials.Take(_shared[k], alive, creature, creature ? r.bounds.size.magnitude : 0); item.Soft |= (_materials.Table[at].Ground & RayMaterials.SoftKinds) != 0;
                item.Used[n] = ids[k]; item.Table[n++] = (uint)at;
                item.Cutout |= _materials.Table[at].Cutoff > 0;
                item.Glows |= _materials.Table[at].GlowMap >= 0 || ((_materials.Table[at].Ground & 3) == 2 && _materials.Table[at].CapGlow >= 0);
                item.Layer |= (_materials.Table[at].Ground & 4) != 0;
            }
            item.Kind = item.Glows ? sort ?? Kind(r) : Settings.GlowOther; item.Creature = creature; item.Craft = land ? null : r.GetComponentInParent<Vehicle>();
            ReadState(item);
            // Only things that come into the world some way off: what the player puts down is there at once, and the ground must never let light through.
            bool ground = false; foreach (uint t in item.Table) ground |= (_materials.Table[t].Ground & 3) != 0; var eye = Watch.Camera;
            item.Still = !ground && filter != null && used > 0 && !item.Cutout && !item.Layer && Mathf.Max(r.bounds.size.x, r.bounds.size.y, r.bounds.size.z) > 3 && r.GetComponentInParent<Rigidbody>() == null && r.GetComponentInParent<Constructable>() == null && r.GetComponentInParent<SubRoot>() == null && r.GetComponentInParent<Base>() == null;
            item.Land = ground; if (before != null) { item.Born = before.Born; Remove(before); } else if (!ground && used > 0 && !WaitScreen.IsWaiting && !_swapped.Remove(item.Id) && eye != null && r.bounds.SqrDistance(eye.transform.position) > 15 * 15) { item.Born = Picture; Faded++; }
            if (item.Born >= 0) { _fading.Add(item); _fadeEnds = Math.Min(_fadeEnds, item.Born + FadePictures); }
            _cost.Copy += _clock.Elapsed.TotalMilliseconds - t1;
            item.Slot = _items.Count;
            _items.Add(item);
            _byId[item.Id] = item;
            var place = PlacedBy(r, mesh, out var fromBone);
            _transforms.Add(place);
            if (_rows.Length < _items.Count)
            {
                var bigger = new NativeArray<Row3>(_rows.Length * 2, Allocator.Persistent);
                NativeArray<Row3>.Copy(_rows, bigger, _rows.Length);
                _rows.Dispose(); _rows = bigger;
                var more = new NativeArray<Matrix4x4>(bigger.Length, Allocator.Persistent);
                NativeArray<Matrix4x4>.Copy(_fromBone, more, _fromBone.Length);
                _fromBone.Dispose(); _fromBone = more; var told = new NativeArray<byte>(bigger.Length, Allocator.Persistent); NativeArray<byte>.Copy(_moved, told, _moved.Length); _moved.Dispose(); _moved = told;
            }
            _fromBone[item.Slot] = fromBone;
            item.Bender = used > 0 ? RayBones.For(r, mesh, place, fromBone) : null; if (item.Bender != null) { item.Bender.Of = item.Mesh; item.Bender.Slot = item.Slot; _benders.Add(item.Bender); }
            else if (used > 0 && (item.Hidden = HiddenBones.For(r)) != null) _hidden.Add(item);
            var m = place.localToWorldMatrix;
            if (fromBone.m33 != 0) m *= fromBone;
            _rows[item.Slot] = new Row3 { A = m.GetRow(0), B = m.GetRow(1), C = m.GetRow(2) };
            _lists += used; Change(item);
            return true;
        }

        // Nothing but glowing grass: no ray has to find it, so the graphics card can skip most of the work.
        private bool OnlyGlows(ulong use)
        {
            for (int k = 0; k < _shared.Count && k < 64; k++) if ((use >> k & 1) != 0 && !RayMaterials.OnlyGlows(_shared[k])) return false;
            return use != 0;
        }

        private void Remove(Item item)
        {
            if (item.Bender != null) { _bones.Drop(item.Bender); _benders.Remove(item.Bender); }
            if (item.Hidden != null || _hidden.Count > 0) _hidden.Remove(item);
            item.Gone = true; _lists -= item.Table.Length; if (item.Mesh.User == item) item.Mesh.User = null; _meshes.Drop(item.Mesh);
            foreach (int id in item.Used) _materials.Drop(id);
            int last = _items.Count - 1;
            _items[item.Slot] = _items[last]; _items[item.Slot].Slot = item.Slot; if (_items[item.Slot].Bender != null) _items[item.Slot].Bender.Slot = item.Slot;
            _rows[item.Slot] = _rows[last]; _fromBone[item.Slot] = _fromBone[last];
            _items.RemoveAt(last); if (item.Slot != last) Change(_items[item.Slot]);
            _transforms.RemoveAtSwapBack(item.Slot);
            _byId.Remove(item.Id);
        }

        public int Faded, Changed; private readonly HashSet<int> _swapped = new HashSet<int>(); private int _fadeEnds = int.MaxValue;
        private static int Picture => Illumination.Main != null ? Illumination.Main.Picture & 0xffffff : 0;
        /// Pictures in which the shadow of something new fades in: as long as the thing itself takes to appear.
        public static int FadePictures { get; private set; } = 90; private static float _pace = 1 / 60f;
private readonly Dictionary<int, (bool alive, Setting kind)> _landKinds = new Dictionary<int, (bool, Setting)>();

        // ---- What the plugin knows ----
        // It keeps the list of traced things itself, so it only has to be told what changed: things that came, went (the last one takes the place), or look different.
        private readonly List<Item> _changes = new List<Item>(), _fading = new List<Item>(); private bool _all = true, _compare; private int _told; private uint[] _changedAt = new uint[512], _looksAt = new uint[64]; private NativeRays.Instance[] _changedTo = new NativeRays.Instance[512]; private NativeRays.Material[] _looks = new NativeRays.Material[64];
        private int _listed, _lists, _listing = 1; // how long the list of materials is, how much of it is in use, and how often it was started anew
        /// For tests: times the whole list was sent, times only changes were, how many things that were, changes that nobody had noted (must stay 0), times the plugin had missed some (0 too).
        public int SentAll, SentSome, SentThings, Missed, Lost;
        private void Change(Item i) { if (i.Changed) return; i.Changed = true; _changes.Add(i); }
        private bool Pending => _all || _compare || _changes.Count > 0 || _items.Count != _told || _materials.Changed.Count > 0;
        private void EndFades()
        {
            int now = Picture; _fadeEnds = int.MaxValue;
            for (int n = _fading.Count - 1; n >= 0; n--)
            {
                var i = _fading[n]; if (!i.Gone && now - i.Born <= FadePictures && now >= i.Born) { _fadeEnds = Math.Min(_fadeEnds, i.Born + FadePictures); continue; }
                if (!i.Gone) { i.Born = -1; Change(i); } _fading[n] = _fading[_fading.Count - 1]; _fading.RemoveAt(_fading.Count - 1);
            }
        }
        private void Look(Item item, out uint mesh, out float glow, out uint flags)
        {
            var m = item.Mesh; mesh = item.Bender != null && item.Bender.Id != 0 ? item.Bender.Id : m.Id; glow = item.Power * item.Kind;
            flags = (item.Cutout ? 1u : 0u) | (item.Indoors ? 2u : 0u) | (item.Layer ? 5u : 0u) | (m.Stale ? 16u : 0u) | (item.Still ? 32u : 0u) | (item.Soft ? 64u : 0u) | (item.Creature ? 128u : 0u) | (!ReferenceEquals(item.Craft, null) && ReferenceEquals(item.Craft, _aboard) ? 0x100u : item.Born >= 0 ? 8u | (uint)item.Born << 8 : 0u);
        }
        private bool Differs(Item item) { ref var to = ref _instances[item.Slot]; Look(item, out uint mesh, out float glow, out uint flags); return to.Mesh != mesh || to.Glow != glow || to.Flags != flags || item.Listing != _listing || to.FirstMaterial != (uint)item.ListAt; }
        private void Put(Item item)
        {
            if (item.Listing != _listing)
            {
                // Each thing's list of materials keeps its place until too many of the lists before it belong to things that are gone.
                item.Listing = _listing; item.ListAt = _listed; if (_materialOf.Length < _listed + item.Table.Length) Array.Resize(ref _materialOf, _materialOf.Length * 2);
                foreach (uint t in item.Table) _materialOf[_listed++] = t;
            }
            ref var to = ref _instances[item.Slot]; Look(item, out to.Mesh, out to.Glow, out to.Flags); to.FirstMaterial = (uint)item.ListAt; var p = _rows[item.Slot]; to.Row0 = p.A; to.Row1 = p.B; to.Row2 = p.C; item.ToldMesh = to.Mesh; item.ToldFlags = to.Flags;
        }
        // Everything whose look follows from a setting is compared with what was sent.
        private int Compare() { int n = 0; foreach (var i in _items) if (!i.Changed && Differs(i)) { Change(i); n++; } return n; }
        private void LookForMissed() { if (_all || _compare || _instances.Length < _items.Count) return; Missed += Compare(); }
        private void SendChanges()
        {
            FadePictures = Mathf.Clamp(Mathf.RoundToInt(Settings.FadeIn / Mathf.Max(_pace, 0.004f)), 8, 600); int n = _items.Count;
            if (_instances.Length < n) Array.Resize(ref _instances, n * 2);
            if (_listed > 60000 && _listed > _lists * 2) _all = true;
            if (_compare) { EndFades(); if (!_all) Compare(); }
            if (!_all)
            {
                int k = 0, from = _listed; if (_changedAt.Length < _changes.Count) { Array.Resize(ref _changedAt, _changes.Count * 2); Array.Resize(ref _changedTo, _changes.Count * 2); }
                foreach (var i in _changes) { if (i.Gone) continue; Put(i); _changedAt[k] = (uint)i.Slot; _changedTo[k++] = _instances[i.Slot]; }
                var looks = _materials.Changed; if (_looks.Length < looks.Count) { _looks = new NativeRays.Material[looks.Count * 2]; _looksAt = new uint[looks.Count * 2]; }
                for (int i = 0; i < looks.Count; i++) { _looksAt[i] = (uint)looks[i]; _looks[i] = _materials.Table[looks[i]]; }
                if (NativeRays.ChangeScene(_changedAt, _changedTo, k, n, _materialOf, from, _listed, _looksAt, _looks, looks.Count, _materials.Count)) { SentSome++; SentThings += k; } else _all = true;
            }
            if (_all) { _listed = 0; _listing++; foreach (var i in _items) Put(i); NativeRays.SetScene(_instances, n, _materialOf, _listed, _materials.Table, _materials.Count); SentAll++; }
            foreach (var i in _changes) i.Changed = false; _changes.Clear(); _materials.Changed.Clear(); _all = _compare = false; _told = n;
        }
        private void SendMoves()
        {
            int n = _items.Count, k = 0, whole = n & ~7; var m = (byte*)_moved.GetUnsafePtr(); if (_movedAt.Length < n) _movedAt = new uint[_moved.Length];
            for (int i = 0; i < whole; i += 8) { if (*(ulong*)(m + i) == 0) continue; for (int j = i; j < i + 8; j++) if (m[j] != 0) { m[j] = 0; _movedAt[k++] = (uint)j; } }
            for (int i = whole; i < n; i++) if (m[i] != 0) { m[i] = 0; _movedAt[k++] = (uint)i; }
            if (k > 0) { NativeRays.MoveThings(_movedAt, _rows.GetUnsafeReadOnlyPtr(), k); FramesMoved++; }
        }
        /// For tests, at the end of a frame: is the plugin's list the same as one made afresh?
        public string CompareList(out bool good)
        {
            NativeRays.Mark(); GL.Flush(); var t = Stopwatch.StartNew(); while (!NativeRays.CaughtUp && t.Elapsed.TotalMilliseconds < 500) System.Threading.Thread.Sleep(1);
            FinishReading(); int differ = 0; bool waits = Pending || _instances.Length < _items.Count, there = NativeRays.CaughtUp; if (!waits) foreach (var i in _items) { if (Differs(i)) differ++; var p = _rows[i.Slot]; ref var to = ref _instances[i.Slot]; to.Row0 = p.A; to.Row1 = p.B; to.Row2 = p.C; }
            int bad = waits || !there ? 0 : NativeRays.CompareScene(_instances, _items.Count, _materialOf, _listed, _materials.Table, _materials.Count); good = differ == 0 && bad == 0 && Missed == 0 && Lost == 0;
            return $"list of {_items.Count} things: {differ} out of date, {bad} not the same in the plugin{(waits ? " (NOT COMPARED: changes on their way)" : there ? "" : " (NOT COMPARED: the render thread did not get there)")}; {Missed} changes nobody noted, lost {Lost} times; sent whole {SentAll} times, changes {SentSome} times, {SentThings / Math.Max(1f, SentSome):0.0} things each";
        }

        /// at is output's GetNativeTexturePtr, and f.Surface that of surface. Keep them rather than asking each frame, which makes the main thread wait.
        public void Trace(ref NativeRays.Frame f, RenderTexture output, IntPtr at, Texture surface = null, RenderTexture shine = null, RenderTexture[] fog = null, RenderTexture[] sea = null, RenderTexture[] glass = null, Texture sky = null, UnityEngine.Rendering.CommandBuffer here = null)
        {
            f.Output = at;
            f.AlbedoMaps = _materials.AlbedoMaps;
            f.GlowMaps = _materials.GlowMaps; f.Sharp = _materials.SharpMaps; f.Sharp2 = _materials.SharpMaps2;
            if (f.Trace == 0) f.Trace = 1;
            if (here != null) NativeRays.Cast(here, ref f, output, surface, _materials.Albedo, _materials.Glow, shine, fog, sea, glass, sky, _materials.SharpPair);
            else NativeRays.Submit(ref f, output, surface, _materials.Albedo, _materials.Glow, shine, fog, sea, glass, sky, _materials.SharpPair);
        }
        public string SharpInfo => _materials.SharpInfo; public string CompareSharp() => _materials.CompareSharp();

        public string MaterialAt(int index) => _materials.NameAt(index);
        /// What sort of thing a glowing material was first found on: one of the settings for emissive light.
        public Setting KindAt(int index) { foreach (var i in _items) if (i.Glows && Array.IndexOf(i.Table, (uint)index) >= 0) return i.Kind; return Settings.GlowOther; }

        /// Number of objects the ray tracer should be showing right now.
        public int Traceable { get { int n = 0; foreach (var i in _items) if (i.Mesh.Id != 0) n++; return n; } }

        /// For tests: what became of an object.
        public string Describe(Renderer r)
        {
            string shaders = string.Join(" + ", r.sharedMaterials.Where(m => m != null).Select(m => $"{m.name} ({m.shader.name}{(RayMaterials.IsTraced(m) ? "" : ", not traced")})"));
            if (!_byId.TryGetValue(r.GetInstanceID(), out var i)) return $"{r.name}: not in the scene, enabled {r.enabled}, visible {r.isVisible}, {shaders}";
            return $"{r.name}: {i.Used.Length} parts, shape {i.Mesh.Id}, {(i.Bender == null ? "no bones" : i.Bender.Id != 0 ? "bent" : i.Mesh.CantBend ? "can't bend" : "at rest")}, {(r is SkinnedMeshRenderer s && s.sharedMesh != null ? s.sharedMesh.vertexCount : 0)} corners, {(i.Indoors ? "indoors" : "outdoors")}, visible {r.isVisible}, {shaders}";
        }
        public bool Has(Renderer r) => _byId.ContainsKey(r.GetInstanceID());

        /// The object behind a number returned by a Bounces = -1 trace. Only right when every shape has been built.
        public Renderer ObjectAt(int traced)
        {
            foreach (var i in _items) if (i.Mesh.Id != 0 && traced-- == 0) return i.Renderer;
            return null;
        }

        public IEnumerable<Renderer> Renderers { get { foreach (var i in _items) if (i.Renderer != null) yield return i.Renderer; } }

        /// For tests: the renderers in the order in which the card numbers them now.
        public List<Renderer> InOrder() { var l = new List<Renderer>(); foreach (var i in _items) if (i.ToldMesh != 0 && (NativeRays.Built(i.ToldMesh) || i.Mesh.Id != 0 && NativeRays.Built(i.Mesh.Id))) l.Add(i.Renderer); return l; }
        /// For tests: a block of ground as the card was last told about it. Shown: rays can meet it.
        public struct Traced { public Renderer Renderer; public int Id; public bool Shown, SameShape; public Vector3 Place; }
        public void TracedGround(List<Traced> to)
        {
            FinishReading(); to.Clear();
            foreach (var i in _items)
            {
                if (!i.Land) continue; var p = _rows[i.Slot]; bool built = i.ToldMesh != 0 && NativeRays.Built(i.ToldMesh);
                to.Add(new Traced { Renderer = i.Renderer, Id = i.Id, Shown = built && (i.ToldFlags & 16) == 0, SameShape = i.Mesh.Fill == RayMeshes.FillOf(i.MeshId), Place = new Vector3(p.A.w, p.B.w, p.C.w) });
            }
        }

        /// Compares the scene with a fresh look at everything in the game. For tests; call it at the end of a frame.
        /// Pass the same set twice, a few rounds apart: only problems that were already there the first time count as bad.
        public string Audit(HashSet<int> problems, out bool good)
        {
            var before = new HashSet<int>(problems); problems.Clear();
            FinishReading();
            ReadDetailLevels();
            var now = new HashSet<int>();
            int missing = 0, extra = 0, misplaced = 0, wrongMesh = 0; string example = "";
            var all = new List<Renderer>(Object.FindObjectsOfType<MeshRenderer>());
            all.AddRange(Object.FindObjectsOfType<SkinnedMeshRenderer>());
            foreach (var r in all)
            {
                if (!Wanted(r)) continue;
                var mesh = MeshOf(r, r.GetComponent<MeshFilter>());
                if (mesh == null || mesh.vertexCount == 0) continue;
                now.Add(r.GetInstanceID());
                if (!_byId.TryGetValue(r.GetInstanceID(), out var item)) { missing++; problems.Add(r.GetInstanceID()); if (example == "") example = " missing " + r.name; continue; }
                if (!Same(item)) { wrongMesh++; problems.Add(item.Id); }
                var a = _rows[item.Slot]; var m = PlacedBy(r, mesh, out var fromBone).localToWorldMatrix;
                if (fromBone.m33 != 0) m *= fromBone;
                if ((new Vector3(a.A.w, a.B.w, a.C.w) - new Vector3(m.m03, m.m13, m.m23)).magnitude > 0.05f) { misplaced++; problems.Add(item.Id); example += " misplaced " + r.name; }
            }
            foreach (var i in _items) if (!now.Contains(i.Id)) { extra++; problems.Add(i.Id); if (example.Length < 60) example += " extra " + (i.Renderer != null ? i.Renderer.name : "deleted"); }
            before.IntersectWith(problems);
            good = before.Count == 0;
            return $"{now.Count} in the game, {_items.Count} in the scene: {missing} missing, {extra} extra, {misplaced} in the wrong place, {wrongMesh} with old contents, {before.Count} of these lasting{(example.Length > 160 ? example.Substring(0, 160) : example)}";
        }
    }
}
