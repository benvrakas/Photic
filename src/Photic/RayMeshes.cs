using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// One mesh, or some of its parts, as known to the native ray tracer.
    public class RayMesh
    {
        public uint Id; public int Uses, Fill; public bool Stale; public float IdleSince; public RayMeshes.Key Key;
        internal object User; internal bool Shared; internal RayMesh Other; // the one thing that uses it, or that there are more; the next one made from the same mesh
        /// Animated shapes: what holds its corners was sent, or can't be found out.
        public bool HasSkin, CantBend; internal NativeRays.Skin Skin; // asked for together with the rest of the shape, when nobody has to wait for it. Asking later once held the game up for 68 ms
        /// A copy that can be bent, for one object. 0 if that is not possible.
        internal uint Bent(Mesh mesh)
        {
            if (!HasSkin && !CantBend) { if (mesh != null && RayBones.SendSkin(Id, mesh, ref Skin)) HasSkin = true; else CantBend = true; }
            uint id = CantBend ? 0 : NativeRays.AddBent(Id); CantBend |= id == 0; return id;
        }
    }

    public unsafe class RayMeshes
    {
        public struct Key : IEquatable<Key>
        {
            public int Mesh; public ulong Parts;
            public bool Equals(Key o) => Mesh == o.Mesh && Parts == o.Parts;
            public override int GetHashCode() => Mesh * 397 ^ Parts.GetHashCode();
        }

        private readonly Dictionary<Key, RayMesh> _meshes = new Dictionary<Key, RayMesh>();
        private readonly List<RayMesh> _idle = new List<RayMesh>();
        private readonly VertexAttributeDescriptor[] _attributes = new VertexAttributeDescriptor[16];
        private readonly uint[] _strides = new uint[4];
        private readonly List<NativeRays.SubMesh> _subs = new List<NativeRays.SubMesh>();
        private static readonly HashSet<int> Refilled = new HashSet<int>();

        public int Count => _meshes.Count;

        /// The game fills recycled terrain meshes with new shapes. All of that goes through this one function.
        public static void Install(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(UWE.MeshBuffer), "Upload"), postfix: new HarmonyMethod(typeof(RayMeshes), nameof(OnUpload)));
        private static void OnUpload(Mesh __0) { if (__0 == null) return; int id = __0.GetInstanceID(); Refilled.Add(id); Fills[id] = FillOf(id) + 1; }
        private static readonly Dictionary<int, int> Fills = new Dictionary<int, int>(); internal static int FillOf(int mesh) => Fills.TryGetValue(mesh, out int n) ? n : 0; // how often a mesh was filled anew

        /// Forgets shapes that were refilled. Objects using them notice through RayMesh.Stale, and are in Went.
        public void DropRefilled()
        {
            if (Refilled.Count == 0) return;
            foreach (int id in Refilled)
                if (_first.TryGetValue(id, out var m))
                {
                    _first.Remove(id);
                    for (RayMesh next; m != null; m = next) { next = m.Other; m.Other = null; m.Stale = true; _meshes.Remove(m.Key); if (m.Uses == 0) Remove(m); else Went.Add(m); }
                }
            Refilled.Clear();
        }
        internal readonly List<RayMesh> Went = new List<RayMesh>(); // in use and refilled, for RayScene, which empties it
        private readonly Dictionary<int, RayMesh> _first = new Dictionary<int, RayMesh>(); // by mesh; the others follow through Other
        private void Know(Key key, RayMesh m) { _meshes[key] = m; _first.TryGetValue(key.Mesh, out m.Other); _first[key.Mesh] = m; }
        private void Forget(RayMesh m)
        {
            _meshes.Remove(m.Key); if (!_first.TryGetValue(m.Key.Mesh, out var a)) return;
            if (a == m) { if (m.Other != null) _first[m.Key.Mesh] = m.Other; else _first.Remove(m.Key.Mesh); } else for (; a != null; a = a.Other) if (a.Other == m) { a.Other = m.Other; break; }
            m.Other = null;
        }

        public bool Knows(Key key) => _meshes.ContainsKey(key);

        public bool TryTake(Key key, out RayMesh m)
        {
            if (!_meshes.TryGetValue(key, out m)) return false;
            m.Uses++;
            return true;
        }

        public void Drop(RayMesh m)
        {
            if (--m.Uses > 0) return;
            if (m.Stale) { Remove(m); return; }
            m.IdleSince = Time.unscaledTime;
            _idle.Add(m);
        }

        private static void Remove(RayMesh m) { if (m.Id != 0) NativeRays.RemoveMesh(m.Id); m.Id = 0; }

        /// Shapes nobody used for a few seconds are freed. Waiting avoids rebuilding things that flick on and off.
        public void FreeIdle()
        {
            for (int i = _idle.Count - 1; i >= 0; i--)
            {
                var m = _idle[i];
                bool gone = m.Uses > 0 || m.Id == 0;
                if (!gone && Time.unscaledTime - m.IdleSince < 5f) continue;
                if (!gone) { if (!m.Stale) Forget(m); Remove(m); }
                _idle[i] = _idle[_idle.Count - 1];
                _idle.RemoveAt(_idle.Count - 1);
            }
        }

        internal static uint SizeOf(VertexAttributeFormat f)
        {
            switch (f)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.UNorm8: case VertexAttributeFormat.SNorm8: case VertexAttributeFormat.UInt8: case VertexAttributeFormat.SInt8: return 1;
                default: return 2;
            }
        }

        /// For tests: called with a description of every slow request.
        public static Action<string> OnSlow;
        private static int _asked, _frame;
        private static IntPtr Timed(Mesh m, int what, int stream)
        {
            if (OnSlow == null) return what == 2 ? m.GetNativeIndexBufferPtr() : m.GetNativeVertexBufferPtr(stream);
            if (_frame != Time.frameCount) { _frame = Time.frameCount; _asked = 0; }
            _asked++;
            bool idle = NativeRays.CaughtUp;
            var t = System.Diagnostics.Stopwatch.StartNew();
            var p = what == 2 ? m.GetNativeIndexBufferPtr() : m.GetNativeVertexBufferPtr(stream);
            double ms = t.Elapsed.TotalMilliseconds;
            if (ms > 3) OnSlow($"{ms:0.0} ms, call {_asked} of frame {_frame}, {(what == 0 ? "positions" : what == 1 ? "uvs" : "indices")} of '{m.name}' ({m.vertexCount} vertices, readable {m.isReadable}), idle before {idle}, frame so far {(Time.realtimeSinceStartup - Time.unscaledTime) * 1000:0} ms");
            return p;
        }

        private readonly List<Vector3> _positions = new List<Vector3>();
        private readonly List<Vector2> _uvs = new List<Vector2>();
        private readonly List<int> _part = new List<int>();
        private Vector3[] _p = new Vector3[4096]; private Vector2[] _u = new Vector2[4096]; private int[] _i = new int[16384];

        // Terrain and grass can be read from normal memory. That avoids waiting for Unity to make buffers for them.
        private RayMesh SendData(Mesh mesh, Key key, bool onlyGlows)
        {
            var m = new RayMesh { Key = key, Uses = 1, Fill = FillOf(key.Mesh) };
            Know(key, m);
            mesh.GetVertices(_positions); mesh.GetUVs(0, _uvs);
            int n = _positions.Count, at = 0;
            if (n == 0) return m;
            if (_p.Length < n) { _p = new Vector3[n * 2]; _u = new Vector2[n * 2]; }
            _positions.CopyTo(_p);
            bool uv = _uvs.Count == n;
            if (uv) _uvs.CopyTo(_u);
            _subs.Clear();
            for (int i = 0; i < mesh.subMeshCount && i < 64; i++)
            {
                if ((key.Parts >> i & 1) == 0) continue;
                mesh.GetIndices(_part, i, true);
                if (_i.Length < at + _part.Count) Array.Resize(ref _i, (at + _part.Count) * 2);
                _part.CopyTo(_i, at);
                _subs.Add(new NativeRays.SubMesh { IndexStart = (uint)at, IndexCount = (uint)(_part.Count / 3 * 3), Pad = onlyGlows ? 1u : 0u });
                at += _part.Count;
            }
            var b = mesh.bounds;
            var d = new NativeRays.MeshDesc { VertexCount = (uint)n, IndexCount = (uint)at, IndexSize = n <= 65536 ? 2u : 4u, PosStride = 12, UvStride = 8, UvFormat = uv ? 0u : 255u, SubCount = (uint)_subs.Count, BoundsMin = b.min, BoundsMax = b.max };
            fixed (Vector3* p = _p) fixed (Vector2* u = _u) fixed (int* x = _i) fixed (NativeRays.SubMesh* s = _subs.ToArray())
            {
                d.Positions = (IntPtr)p; d.Uvs = uv ? (IntPtr)u : IntPtr.Zero; d.Indices = (IntPtr)x; d.Subs = s;
                m.Id = NativeRays.AddMeshData(ref d);
            }
            return m;
        }

        /// Hands a mesh to the native side. Asking Unity for its buffers can wait for the render thread, so callers do this in batches.
        public RayMesh Send(Mesh mesh, Key key, bool onlyGlows = false)
        {
            if (mesh.isReadable) return SendData(mesh, key, onlyGlows);
            var d = new NativeRays.MeshDesc { UvFormat = 255 };
            Array.Clear(_strides, 0, 4);
            int posStream = -1, uvStream = -1, count = mesh.GetVertexAttributes(_attributes);
            for (int i = 0; i < count; i++)
            {
                var a = _attributes[i];
                if (a.attribute == VertexAttribute.Position) { posStream = a.stream; d.PosOffset = _strides[a.stream]; d.PosFormat = (uint)a.format; }
                if (a.attribute == VertexAttribute.TexCoord0) { uvStream = a.stream; d.UvOffset = _strides[a.stream]; d.UvFormat = (uint)a.format; }
                _strides[a.stream] += SizeOf(a.format) * (uint)a.dimension;
            }
            var m = new RayMesh { Key = key, Uses = 1 };
            Know(key, m);
            if (posStream < 0) return m;
            d.PosStride = _strides[posStream];
            d.Positions = Timed(mesh, 0, posStream);
            if (uvStream >= 0) { d.UvStride = _strides[uvStream]; d.Uvs = uvStream == posStream ? d.Positions : Timed(mesh, 1, uvStream); }
            if (d.UvFormat != 0 && d.UvFormat != 1 && d.UvFormat != 4 && d.UvFormat != 5 || d.Uvs == IntPtr.Zero) { d.UvFormat = 255; d.Uvs = IntPtr.Zero; }
            d.Indices = Timed(mesh, 2, 0); RayBones.ReadSkin(mesh, ref m.Skin);
            if (d.Positions == IntPtr.Zero || d.Indices == IntPtr.Zero) return m;
            d.VertexCount = (uint)mesh.vertexCount;
            d.IndexSize = mesh.indexFormat == IndexFormat.UInt16 ? 2u : 4u;
            _subs.Clear();
            for (int i = 0; i < mesh.subMeshCount && i < 64; i++)
            {
                uint start = mesh.GetIndexStart(i), n = mesh.GetIndexCount(i);
                d.IndexCount = Math.Max(d.IndexCount, start + n);
                if ((key.Parts >> i & 1) != 0) _subs.Add(new NativeRays.SubMesh { IndexStart = start, IndexCount = n / 3 * 3, BaseVertex = mesh.GetBaseVertex(i), Pad = onlyGlows ? 1u : 0u });
            }
            var b = mesh.bounds;
            d.BoundsMin = b.min; d.BoundsMax = b.max;
            fixed (NativeRays.SubMesh* s = _subs.ToArray()) { d.Subs = s; d.SubCount = (uint)_subs.Count; m.Id = NativeRays.AddMesh(ref d); }
            return m;
        }
    }
}
