using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Jobs;
using UnityEngine.Rendering;

namespace Photic
{
    /// Bends animated things near the player in the traced scene, so that reflections and shadows show them as they are drawn. Reads their bones on
    /// background threads; the plugin does the rest on the graphics card. Things further away keep the pose of their mesh, but still move and turn.
    internal unsafe class RayBones : IDisposable
    {
        public class Bender
        {
            public SkinnedMeshRenderer Skin; public Transform[] Bones; public Matrix4x4[] Poses; public Transform Root; public Matrix4x4 FromRoot;
            public uint Id; public int At, Slot; public float Order; public RayMesh Of;
        }
        public struct Row3 { public Vector4 A, B, C; }
        private struct Owner { public int At, Count, Slot; }

        // Where every bone moves the corners it holds, in the world.
        private struct ReadBones : IJobParallelForTransform
        {
            [ReadOnly] public NativeArray<Matrix4x4> Poses; public NativeArray<Matrix4x4> World;
            public void Execute(int i, TransformAccess t) { World[i] = t.localToWorldMatrix * Poses[i]; }
        }
        // The same within the object's own space.
        private struct ToObject : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Owner> Owners; [ReadOnly] public NativeArray<Matrix4x4> World; [ReadOnly, NativeDisableUnsafePtrRestriction] public Row3* Places;
            [NativeDisableParallelForRestriction] public NativeArray<Row3> Out;
            public void Execute(int i)
            {
                var o = Owners[i]; var p = Places[o.Slot]; var m = Matrix4x4.identity; m.SetRow(0, p.A); m.SetRow(1, p.B); m.SetRow(2, p.C); m = m.inverse;
                for (int k = o.At; k < o.At + o.Count; k++) { var r = m * World[k]; Out[k] = new Row3 { A = r.GetRow(0), B = r.GetRow(1), C = r.GetRow(2) }; }
            }
        }

        public const int Most = 64, MostBones = 3000, MostCorners = 300000; public static float Reach = 40; // metres
        private readonly List<Bender> _now = new List<Bender>(), _wanted = new List<Bender>();
        private TransformAccessArray _bones; private NativeArray<Matrix4x4> _poses, _world; private NativeArray<Row3> _rows; private NativeArray<Owner> _owners;
        private bool _reading;
        public int Count => _now.Count; public int BoneCount { get; private set; }

        /// What is needed to bend an object, or null if it can't be bent.
        public static Bender For(Renderer r, Mesh mesh, Transform root, Matrix4x4 fromRoot)
        {
            if (!(r is SkinnedMeshRenderer s) || fromRoot.m33 == 0) return null;
            var bones = s.bones; var poses = mesh.bindposes; int n = Math.Min(bones.Length, poses.Length); if (n < 2 || bones.Length < poses.Length) return null;
            for (int i = 0; i < n; i++) if (bones[i] == null) { bones[i] = root; poses[i] = fromRoot; } // stays where the object is
            if (bones.Length != n) Array.Resize(ref bones, n);
            return new Bender { Skin = s, Bones = bones, Poses = poses, Root = root, FromRoot = fromRoot };
        }

        /// Chooses which things to bend. Returns true when the list changed. "all": everything animated in the scene, with its mesh in Of and its place in the scene in Slot.
        public bool Choose(List<Bender> all, Vector3 eye)
        {
            _wanted.Clear();
            foreach (var b in all)
            {
                if (b.Skin == null || b.Of == null || b.Of.Id == 0 || b.Of.CantBend) continue;
                var box = b.Skin.bounds; float far = Mathf.Sqrt(box.SqrDistance(eye)); if (b.Id != 0) far *= 0.8f; // no going back and forth at the edge
                if (far > Reach) continue;
                b.Order = far / (1 + box.extents.magnitude); _wanted.Add(b);
            }
            _wanted.Sort((x, y) => x.Order.CompareTo(y.Order));
            int bones = 0, corners = 0, kept = 0;
            for (int i = 0; i < _wanted.Count && kept < Most; i++) { var b = _wanted[i]; int c = b.Skin.sharedMesh != null ? b.Skin.sharedMesh.vertexCount : 0; if (bones + b.Bones.Length > MostBones || corners + c > MostCorners) continue; bones += b.Bones.Length; corners += c; _wanted[kept++] = b; }
            _wanted.RemoveRange(kept, _wanted.Count - kept);
            bool same = _wanted.Count == _now.Count; if (same) foreach (var b in _wanted) if (b.Id == 0) { same = false; break; }
            if (same) return false;
            foreach (var b in _now) b.Order = -1; foreach (var b in _wanted) b.Order = 1;
            foreach (var b in _now) if (b.Order < 0) Free(b);
            _now.Clear();
            // Taking in a whole shoal at once once took 60 ms. The rest follows in the next rounds; until then it is traced at rest.
            var clock = System.Diagnostics.Stopwatch.StartNew(); foreach (var b in _wanted) { if (b.Id == 0 && clock.Elapsed.TotalMilliseconds < 1) b.Id = b.Of.Bent(b.Skin.sharedMesh); if (b.Id != 0) _now.Add(b); }
            Arrange(); return true;
        }
        /// The object is gone.
        public void Drop(Bender b) { if (b.Id == 0) return; Free(b); _now.Remove(b); Arrange(); }
        private static void Free(Bender b) { if (b.Id != 0) NativeRays.RemoveMesh(b.Id); b.Id = 0; }

        private void Arrange()
        {
            Finish(); Clear(); int n = 0; foreach (var b in _now) { b.At = n; n += b.Bones.Length; }
            BoneCount = n; if (n == 0) return;
            var all = new Transform[n]; _poses = new NativeArray<Matrix4x4>(n, Allocator.Persistent); _world = new NativeArray<Matrix4x4>(n, Allocator.Persistent);
            _rows = new NativeArray<Row3>(n, Allocator.Persistent); _owners = new NativeArray<Owner>(_now.Count, Allocator.Persistent);
            foreach (var b in _now) for (int i = 0; i < b.Bones.Length; i++) { all[b.At + i] = b.Bones[i] != null ? b.Bones[i] : b.Root; _poses[b.At + i] = b.Bones[i] != null ? b.Poses[i] : b.FromRoot; }
            _bones = new TransformAccessArray(all);
        }
        private JobHandle _job;
        private void Finish() { if (_reading) { _job.Complete(); _reading = false; } }
        private void Clear() { if (_bones.isCreated) _bones.Dispose(); if (_poses.IsCreated) { _poses.Dispose(); _world.Dispose(); _rows.Dispose(); _owners.Dispose(); } }

        /// Starts reading this frame's pose. "after" works out where the objects are, into "places".
        public JobHandle Read(JobHandle after, void* places)
        {
            if (_now.Count == 0 || !_bones.isCreated) return after;
            for (int i = 0; i < _now.Count; i++) _owners[i] = new Owner { At = _now[i].At, Count = _now[i].Bones.Length, Slot = _now[i].Slot };
            var read = new ReadBones { Poses = _poses, World = _world }.Schedule(_bones);
            _job = new ToObject { Owners = _owners, World = _world, Places = (Row3*)places, Out = _rows }.Schedule(_now.Count, 4, JobHandle.CombineDependencies(after, read));
            _reading = true; return _job;
        }
        /// Hands the pose to the plugin, with the next frame that is packed up.
        public void Send()
        {
            if (!_reading) return; Finish();
            var rows = (Row3*)_rows.GetUnsafeReadOnlyPtr(); foreach (var b in _now) NativeRays.Bend(b.Id, rows + b.At, b.Bones.Length);
        }
        public void Dispose() { Finish(); foreach (var b in _now) Free(b); _now.Clear(); Clear(); }

        // ---- Which bones hold which corner ----
        private static readonly VertexAttributeDescriptor[] Attributes = new VertexAttributeDescriptor[16];
        public static bool SendSkin(uint id, Mesh mesh, ref NativeRays.Skin known)
        {
            if (mesh.isReadable)
            {
                var w = mesh.boneWeights; if (w.Length == 0) return false; // 4 shares, then 4 bones, 32 bits each
                fixed (BoneWeight* p = w) { var d = new NativeRays.Skin { Data = (IntPtr)p, Bytes = (uint)w.Length * 32, Stride = 32, Weights = 4, BoneAt = 16, BoneFormat = 11, Bones = 4 }; NativeRays.SetSkin(id, ref d); }
                return true;
            }
            if (known.Data == IntPtr.Zero && !ReadSkin(mesh, ref known)) return false; NativeRays.SetSkin(id, ref known); return true;
        }
        internal static bool ReadSkin(Mesh mesh, ref NativeRays.Skin s)
        {
            int n = mesh.GetVertexAttributes(Attributes), stream = -1; var strides = new uint[4]; s = new NativeRays.Skin(); int shares = -1;
            for (int i = 0; i < n; i++)
            {
                var a = Attributes[i];
                if (a.attribute == VertexAttribute.BlendWeight) { shares = a.stream; s.WeightAt = strides[a.stream]; s.WeightFormat = (uint)a.format; s.Weights = (uint)a.dimension; }
                if (a.attribute == VertexAttribute.BlendIndices) { stream = a.stream; s.BoneAt = strides[a.stream]; s.BoneFormat = (uint)a.format; s.Bones = (uint)a.dimension; }
                strides[a.stream] += RayMeshes.SizeOf(a.format) * (uint)a.dimension;
            }
            if (stream < 0 || (shares >= 0 && shares != stream)) return false;
            s.Stride = strides[stream]; s.Data = mesh.GetNativeVertexBufferPtr(stream); return s.Data != IntPtr.Zero;
        }
    }
}
