using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The air inside (test "air-inside"). While the eye is in a base, the Cyclops or the lifepod, the fog on the card (volume.hlsl) gets the rooms of it that hold air, as boxes: there is no water in them, only a faint haze, so the water's fog begins at the window.
    /// Flooded rooms are left out, up to their water level, and so hold the water they stand in; the game's own fog in them goes. The game itself has no fog indoors, and seen through a window it begins at the eye.
    /// Pockets of air under water (alien bases one walks in) have the air of the surface instead of water. The alien caches and the lab in the bone cave are flooded: their door leaves the player swimming (Precursor_Gun_Terminal2Door, motor mode None).
    public static unsafe class Rooms
    {
        public const int Most = 64;
        private const float Haze = 0.0015f; // share of light per metre at the slider's 1: across a large room 1.5 %. Water takes at least 1 % a metre
        private const float SurfaceHaze = 0.00015f; // as AirFog.cs
        private const float Murk = 0.055f; // the same for *Flooded Room Murk* at 1: 10 m leave 58 % of the far wall.
        private struct Box { public Vector3 Low, High; }
        private static readonly List<Box> _flooded = new List<Box>();
        private static readonly List<Box> _boxes = new List<Box>(); private static Transform _hull; private static float _next; private static object _of;
        /// The eye is in a base or ship whose rooms are known. The fog then holds for everything in the picture, not only for what is outdoors.
        public static bool Known { get; private set; }
        public static string State => !Known ? "no rooms known" : $"{_boxes.Count} boxes of {_hull.name}, eye {(Holds(Watch.Camera.transform.position) ? "in one of them" : "in none")}";
        internal static bool Holds(Vector3 p) { if (_hull == null) return false; var q = _hull.InverseTransformPoint(p); foreach (var b in _boxes) if (q.x > b.Low.x && q.y > b.Low.y && q.z > b.Low.z && q.x < b.High.x && q.y < b.High.y && q.z < b.High.z) return true; return false; }

        internal static void Install(Harmony h) => h.Patch(AccessTools.Method(typeof(BaseWaterPlane), "UpdateMaterial"), postfix: new HarmonyMethod(typeof(Rooms), nameof(Flood)));

        /// Fills in what volume.hlsl needs.
        internal static void Fill(ref NativeRays.Volume v, Vector3 eye)
        {
            Find(eye);
            fixed (float* to = v.Rooms)
            {
                to[12] = Known ? _boxes.Count : 0; to[13] = Haze * Settings.RoomHaze; to[15] = 0; if (!Known) return;
                var m = _hull.worldToLocalMatrix; for (int r = 0; r < 3; r++) for (int c = 0; c < 4; c++) to[r * 4 + c] = m[r, c];
                int wet = Settings.RoomMurk > 0 ? Mathf.Min(_flooded.Count, Most - _boxes.Count) : 0; to[15] = wet > 0 ? wet + Mathf.Min(Murk * Settings.RoomMurk, 0.9f) : 0;
                for (int i = 0; i < _boxes.Count + wet; i++) { var one = i < _boxes.Count ? _boxes[i] : _flooded[i - _boxes.Count]; float* b = to + 16 + i * 8; b[0] = one.Low.x; b[1] = one.Low.y; b[2] = one.Low.z; b[4] = one.High.x; b[5] = one.High.y; b[6] = one.High.z; }
            }
        }
        /// For VolumeFog.shader, when the eye is above the sea: the grid adds up from the water line on, so the haze of the room comes from the light in its cells. -1: no rooms are known.
        internal static float HazeAbove => Known ? Haze * Settings.RoomHaze : -1;

        private static void Find(Vector3 eye)
        {
            var p = Player.main; var free = MainCameraControl.main != null ? MainCameraControl.main.GetComponent<FreecamController>() : null;
            Component of = !Settings.RoomsOn.On || p == null || !p.IsInsideWalkable() || free != null && free.GetActive() ? null : p.GetCurrentSub() != null ? (Component)p.GetCurrentSub() : p.currentEscapePod;
            if (of == null) { Known = false; _of = null; _hull = null; _boxes.Clear(); _flooded.Clear(); return; }
            if (ReferenceEquals(of, _of) && Time.unscaledTime < _next && _hull != null) return;
            _of = of; _next = Time.unscaledTime + 0.3f; _boxes.Clear(); _flooded.Clear();
            var home = of.GetComponent<Base>(); if (home != null) { _hull = home.transform; OfBase(home, _hull.InverseTransformPoint(eye)); } else OfShip(of);
            Known = _hull != null && (_boxes.Count > 0 || home != null); // a base without a box is full of water
        }

        // ---- Bases: cells of 5 x 3.5 x 5 m ----
        private static readonly Func<BaseFloodSim, Int3, float> LevelIn = AccessTools.MethodDelegate<Func<BaseFloodSim, Int3, float>>(AccessTools.Method(typeof(BaseFloodSim), "GetVisualWaterLevel"));
        private static float[] _level = new float[0];
        private static void OfBase(Base home, Vector3 eye)
        {
            var shape = home.Shape; int n = shape.Size; if (home.flowData == null || home.flowData.Length < n) return; if (_level.Length < n) _level = new float[n];
            for (int i = 0; i < n; i++) _level[i] = -1; var flood = home.GetComponent<BaseFloodSim>();
            foreach (int i in home.OccupiedCellIndexes) if ((home.flowData[i] & 0x40) != 0) { float level = flood != null ? Mathf.Clamp01(LevelIn(flood, shape.GetPointAsInt3(i))) : 0; _level[i] = level > 0.98f ? -1 : level; if (level > 0.02f) Water(shape.GetPointAsInt3(i), level); } // 0x40: a room that can be flooded, so no foundation
            var half = Base.halfCellSize; Vector3 At(Int3 c) => home.transform.InverseTransformPoint(home.GridToWorld(c)); void Water(Int3 c, float level) { var low = At(c) - Base.halfCellSize; var size = Base.cellSize; size.y *= level > 0.98f ? 1 : level; _flooded.Add(new Box { Low = low, High = low + size }); }
            // Neighbours with the same water level become one box: along x, then z, then upwards.
            bool Same(int x0, int x1, int y, int z0, int z1, float level) { for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) { int k = shape.GetIndex(x, y, z); if (k < 0 || k >= n || _level[k] < 0 || Mathf.Abs(_level[k] - level) > 0.01f) return false; } return true; }
            for (int y = 0; y < shape.y; y++) for (int z = 0; z < shape.z; z++) for (int x = 0; x < shape.x; x++)
            {
                float level = _level[shape.GetIndex(x, y, z)]; if (level < 0) continue; int a = x, b = y, c = z;
                while (a + 1 < shape.x && Same(a + 1, a + 1, y, z, z, level)) a++; while (c + 1 < shape.z && Same(x, a, y, c + 1, c + 1, level)) c++; if (level == 0) while (b + 1 < shape.y && Same(x, a, b + 1, z, c, 0)) b++;
                for (int k = z; k <= c; k++) for (int j = y; j <= b; j++) for (int i = x; i <= a; i++) _level[shape.GetIndex(i, j, k)] = -1;
                var low = At(new Int3(x, y, z)) - half; low.y += level * Base.cellSize.y; _boxes.Add(new Box { Low = low, High = At(new Int3(a, b, c)) + half });
            }
            float Far(Box b) => (Vector3.Max(Vector3.Max(b.Low - eye, eye - b.High), Vector3.zero)).sqrMagnitude; if (_flooded.Count > 1) _flooded.Sort((a, b) => Far(a).CompareTo(Far(b))); // the nearest count when there is not room for all
            if (_boxes.Count > Most) { _boxes.Sort((a, b) => Far(a).CompareTo(Far(b))); _boxes.RemoveRange(Most, _boxes.Count - Most); }
        }

        // ---- Cyclops and lifepod: the shape that keeps the sea out of them, a small picture of distances to the hull, cut into slices along its longest side ----
        private static readonly AccessTools.FieldRef<WaterClipProxy, Texture3D> Field = AccessTools.FieldRefAccess<WaterClipProxy, Texture3D>("distanceFieldTexture");
        private static readonly AccessTools.FieldRef<WaterClipProxy, Vector3> FieldMin = AccessTools.FieldRefAccess<WaterClipProxy, Vector3>("distanceFieldMin"), FieldSize = AccessTools.FieldRefAccess<WaterClipProxy, Vector3>("distanceFieldSize");
        private static readonly Dictionary<Texture3D, List<Box>> _slices = new Dictionary<Texture3D, List<Box>>(); // null while the card is being asked
        private static void OfShip(Component of)
        {
            var clip = of.GetComponentInChildren<WaterClipProxy>(true); _hull = clip != null ? clip.transform : null; if (clip == null) return;
            if (clip.shape == WaterClipProxy.Shape.Box) { _boxes.Add(new Box { Low = Vector3.one * -0.5f, High = Vector3.one * 0.5f }); return; }
            var t = Field(clip); if (t == null) return; if (_slices.TryGetValue(t, out var had)) { if (had != null) _boxes.AddRange(had); return; }
            _slices[t] = null; Vector3 low = FieldMin(clip), size = FieldSize(clip); int w = t.width, h = t.height, d = t.depth;
            AsyncGPUReadback.Request(t, 0, 0, w, 0, h, 0, d, r =>
            {
                if (r.hasError) { Plugin.Log.LogWarning($"rooms: {t.name} ({t.format}) can't be read"); return; }
                int each = r.GetData<byte>(0).Length / (w * h), at = t.format == TextureFormat.RGBA32 || t.format == TextureFormat.BGRA32 ? 3 : 0; var inside = new bool[w * h * d];
                for (int z = 0; z < d; z++) { var layer = r.GetData<byte>(z); for (int i = 0; i < w * h; i++) inside[z * w * h + i] = layer[i * each + at] < 128; }
                _slices[t] = Slice(inside, new Int3(w, h, d), low, size); Plugin.Log.LogInfo($"rooms: {t.name}, {t.format}, {w} x {h} x {d} cells, {size.ToString("0.0")} m, {_slices[t].Count} slices");
            });
        }
        private static List<Box> Slice(bool[] inside, Int3 n, Vector3 low, Vector3 size)
        {
            int axis = size.x > size.y && size.x > size.z ? 0 : size.y > size.z ? 1 : 2, count = Mathf.Min(48, n[axis]); var cell = new Vector3(size.x / n.x, size.y / n.y, size.z / n.z); var all = new List<Box>();
            for (int s = 0; s < count; s++)
            {
                var a = new Int3(n.x, n.y, n.z); var b = new Int3(-1, -1, -1); int from = s * n[axis] / count, to = (s + 1) * n[axis] / count - 1; bool any = false;
                for (int z = axis == 2 ? from : 0; z <= (axis == 2 ? to : n.z - 1); z++) for (int y = axis == 1 ? from : 0; y <= (axis == 1 ? to : n.y - 1); y++) for (int x = axis == 0 ? from : 0; x <= (axis == 0 ? to : n.x - 1); x++)
                    if (inside[(z * n.y + y) * n.x + x]) { any = true; a = Int3.Min(a, new Int3(x, y, z)); b = Int3.Max(b, new Int3(x, y, z)); }
                if (any) all.Add(new Box { Low = low + Vector3.Scale(new Vector3(a.x, a.y, a.z), cell), High = low + Vector3.Scale(new Vector3(b.x + 1, b.y + 1, b.z + 1), cell) });
            }
            return all;
        }

        // ---- The game's own fog in flooded rooms ----
        private static readonly AccessTools.FieldRef<BaseWaterPlane, Renderer[]> FogOf = AccessTools.FieldRefAccess<BaseWaterPlane, Renderer[]>("fogRenderers"); private static bool _ours;
        private static void Flood(BaseWaterPlane __instance) { foreach (var r in FogOf(__instance)) if (r != null && r.enabled == _ours) r.enabled = !_ours; }
        /// Whether ours fills them.
        internal static void Water(bool ours) { if (ours == _ours) return; _ours = ours; foreach (var w in UnityEngine.Object.FindObjectsOfType<BaseWaterPlane>()) Flood(w); }

        // ---- Pockets of air under water ----
        // The game's kinds of water that are air: places one walks in, by the triggers in their doors (PrecursorDoorMotorModeSetter: ForceWalk inside, Auto outside), or without any loss in the game's own list. Known by name, so that they are clear at once and from everywhere, also from the flooded side of a door.
        // Not in here: Precursor_Gun_MoonPoolWater, PrecursorCache (flooded, its door says None), Precursor_LostRiverBase, PrecursorCave_GhostTree, Prison_Aquarium and its parts.
        private static readonly HashSet<string> _pockets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Precursor_Gun_InnerRooms", "Precursor_Gun_OuterRooms", "Precursor_Gun_ControlRoom", "Precursor_LavaCastleBase", "PrecursorThermalRoom", "Prison_Antechamber", "Prison_Moonpool", "Prison_UpperRoom", "PrecursorCave_MushroomForest", "PrecursorCave_KooshZone", "PrecursorCave_Cragfield" };
        internal static bool Dry(string water) => _pockets.Contains(water);
        /// Large boxes around the gun that only say that no loot lies there. The game's list of waters does not have the name, so they got its neutral water, green with the light of the strips, between the rooms and in their walls (KI-111). See WaterMap.NameAt.
        // TRIAL(T-136): decided by air-inside:rooms, dry rooms clear from everywhere and the moonpool still water.
        internal const string Wrap = "Precursor_Gun_NoLoot"; internal const float WrapDry = 8;
        /// Changes when WaterMap has to look at its levels again.
        internal static float Stamp => Settings.RoomsOn.On ? 1000 + Settings.AirAmount : 0;
        /// How thick a kind of water is made: by its region, or as thin as the air at the surface where there is air. loss: per metre, in the game.
        internal static float Level(string water, float loss) => Settings.RoomsOn.On && Dry(water) ? Mathf.Clamp(SurfaceHaze * Settings.AirAmount / Mathf.Max(loss, 1e-6f), 1e-4f, 1) : RegionFog.Of(water);
    }
}
