using System.Collections.Generic;
using System.IO;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using WorldStreaming;

namespace Photic
{
    /// How far away the world is loaded: terrain detail, and with it grass, plants, props and creatures, because the game ties those to its terrain
    /// levels. Near things such as small plants come with the finest level, which reaches only about 56 m. All levels grow together here.
    /// The game also has a fifth, very coarse level (steps of 16 m) that can cover the whole map, but ships with it switched off.
    public static class ViewDistance
    {
        private static float _distance = 1, _detail = 1; private static bool _map;  // what the terrain was loaded with
        public static bool Changed => Settings.View != _distance || Settings.Detail != _detail || Settings.FullMap.On != _map;
        public static bool Loading => LargeWorldStreamer.main != null && LargeWorldStreamer.main.streamerV2 != null && (bool)Reloading.GetValue(LargeWorldStreamer.main.streamerV2);
        private static readonly System.Reflection.FieldInfo Reloading = AccessTools.Field(typeof(WorldStreamer), "reloading");

        /// Up to here the world is loaded for certain, in metres: what the slider says, less the half block by which its end can lie nearer. Under water the Distance Fade closes here (WaterFog.Haze).
        public static float Edge { get; private set; } = 192;
        private static int _side = 7, _last = 8, _maps = 7; // blocks of the third terrain level, of the fourth and of the map, from one side to the other
        private static void Measure() { Edge = Sure(_side, (int)Block); LandEdge = Settings.FullMap.On ? 5000 : Sure(_last, 128); }
        /// The same for the ground alone, which is loaded farther than the things on it.
        internal static float LandEdge { get; private set; } = 352;
        // The nearest end of a level for the worst place of the player. A block also needs the map around it, which comes in blocks of 160 m, and at some settings that ends first.
        private static float Sure(int side, int block)
        {
            float least = 5000;
            for (int x = 0; x < 640; x++) // after that both grids lie the same way again
            {
                Span(x, side, block, out int first, out int last); least = Mathf.Min(least, x - first * block, (last + 1) * block - x);
            }
            return Mathf.Max(least, 60);
        }
        // The first and the last block of a level that can be loaded with the player at x.
        private static void Span(int x, int side, int block, out int first, out int last)
        {
            const int map = 160, round = 24; int from = (x / map - _maps / 2) * map, to = from + _maps * map; first = x / block - side / 2; last = first + side - 1;
            while (first * block - round < from) first++; while ((last + 1) * block + round > to) last--;
        }

        /// Whether the game has loaded the ground at a place, in any detail. A block without any rock in it counts as loaded.
        public static bool HasGround(Vector3 at)
        {
            var s = LargeWorldStreamer.main != null ? LargeWorldStreamer.main.streamerV2 : null; if (s == null || s.clipmapStreamer == null) return false; var p = (Int3)s.transform.InverseTransformPoint(at);
            for (int i = _map ? 4 : 3; i > 0; i--) { var l = s.clipmapStreamer.GetLevel(i); if (l != null && ClipmapCell.IsLoaded(l.GetCell(Int3.FloorDiv(p, l.cellSize)))) return true; } return false;
        }
        /// TRIAL(T-125): where the ground ends on each side (least x and z, greatest x and z): the fourth level, blocks of 128 m, of which an even number leaves one side a block shorter. Blocks that go once the player has moved 30 m on
        /// count as gone already, and beyond "now", what was the end before, only blocks that are there. at: at the height of the sea.
        internal static Vector4 GroundEnds(Vector3 at, Vector4 now)
        {
            if (_map) return new Vector4(-1e5f, -1e5f, 1e5f, 1e5f); var s = LargeWorldStreamer.main != null ? LargeWorldStreamer.main.streamerV2 : null; var l = s != null && s.clipmapStreamer != null ? s.clipmapStreamer.GetLevel(3) : null; if (l == null) return now;
            Vector3 p = s.transform.InverseTransformPoint(at), off = at - p; int size = l.cellSize, y = Mathf.FloorToInt(p.y / size); int Of(float v) => Mathf.FloorToInt(v / size);
            void Both(float v, out int first, out int last) { Span((int)v - 30, _last, size, out int a, out int b); Span((int)v + 30, _last, size, out first, out last); first = Mathf.Max(first, a); last = Mathf.Min(last, b); }
            Both(p.x, out int x0, out int x1); Both(p.z, out int z0, out int z1); bool There(int x, int z) => ClipmapCell.IsLoaded(l.GetCell(new Int3(x, y, z))) && ClipmapCell.IsLoaded(l.GetCell(new Int3(x, y + 1, z)));
            bool Row(int x, int z, bool alongX) { if (alongX) { for (int i = x0; i <= x1; i++) if (!There(i, z)) return false; } else for (int i = z0; i <= z1; i++) if (!There(x, i)) return false; return true; }
            int a0 = Mathf.Clamp(Of(now.x - off.x), x0, Of(p.x)), b0 = Mathf.Clamp(Of(now.y - off.z), z0, Of(p.z)), a1 = Mathf.Clamp(Of(now.z - off.x - 1), Of(p.x), x1), b1 = Mathf.Clamp(Of(now.w - off.z - 1), Of(p.z), z1);
            while (a0 > x0 && Row(a0 - 1, 0, false)) a0--; while (a1 < x1 && Row(a1 + 1, 0, false)) a1++; while (b0 > z0 && Row(0, b0 - 1, true)) b0--; while (b1 < z1 && Row(0, b1 + 1, true)) b1++;
            return new Vector4(a0 * size + off.x, b0 * size + off.z, (a1 + 1) * size + off.x, (b1 + 1) * size + off.z);
        }

        // Plants and props have two to four models of different detail, and this one number of Unity's says how large they must be on the screen for each. The game never sets it itself.
        private static float _bias, _theirs;
        private static void Models()
        {
            if (QualitySettings.lodBias != _bias) _theirs = QualitySettings.lodBias; float want = _theirs * Settings.Detail; if (want != QualitySettings.lodBias) QualitySettings.lodBias = want; _bias = want;
        }

        // ---- In metres ----
        // What the menu shows is how far the third terrain level reaches, the last with things and more than the coarsest ground: 7 blocks of 64 m in the game, so 224 m to each side, 5 with its Low detail.
        // The player is somewhere in the middle block, so the edge is up to half a block nearer or farther.
        public const float Block = 64; private static int _blocks = 7, _blocksOf = -1;
        private static int Blocks
        {
            get
            {
                int level = QualitySettings.GetQualityLevel(); if (level == _blocksOf) return _blocks; _blocksOf = level;
                try { _blocks = JsonUtility.FromJson<ClipMapManager.Settings>(File.ReadAllText(ClipMapManager.GetClipMapSettingsFileForQualityLevel(level))).levels[2].chunksPerSide; } catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); }
                return _blocks;
            }
        }
        /// How far a view distance reaches that is so many times the game's.
        public static float Metres(float times) => Side(Blocks, times) * Block / 2;
        /// How many times the game's reaches so far. It goes in steps of a block to each side; the usual value stands for its whole step.
        public static float Times(float metres)
        {
            float usual = Settings.View.Default, times = Mathf.Clamp((2 * Mathf.Round(metres / Block - 0.5f) + 1) / Blocks, Settings.View.Min, Settings.View.Max);
            return Metres(times) == Metres(usual) ? usual : times;
        }

        /// Rebuilds all terrain around the player with the current settings, if they changed. Only does something once the world is loaded.
        public static void Follow()
        {
            Models();
            if (!Changed || Player.main == null || LargeWorldStreamer.main == null || !LargeWorldStreamer.main.IsReady() || WaitScreen.IsWaiting || Loading) return;
            LargeWorldStreamer.main.ReloadSettings();
        }

        internal static void Install(Harmony h)
        {
            Ground.Install(h); Relief.Install(h); RawShine.Install(h); Glossy.Install(h);
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "ParseStreamingSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Streaming)));
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "ParseClipmapSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Terrain)));
            h.Patch(AccessTools.Method(typeof(LargeWorldStreamer), "LoadSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Objects)));
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "CreateStreamers"), prefix: new HarmonyMethod(typeof(ViewDistance), nameof(Free)));
            h.Patch(AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(LargeWorldEntity), "UpdateFading")), transpiler: new HarmonyMethod(typeof(ViewDistance), nameof(SlowThings)));
            h.Patch(AccessTools.Method(typeof(ClipmapChunk), "ManagedUpdate"), transpiler: new HarmonyMethod(typeof(ViewDistance), nameof(SlowGround)));
            foreach (var name in new[] { "SetRenderersFadeAmount", "SetRenderersEnabled" }) h.Patch(AccessTools.Method(typeof(ClipmapChunk), name), postfix: new HarmonyMethod(typeof(ViewDistance), name == "SetRenderersEnabled" ? nameof(ThinOn) : nameof(Thin)));
            h.Patch(AccessTools.Method(typeof(ClipmapLevel), "UpdateCenter"), prefix: new HarmonyMethod(typeof(ViewDistance), nameof(Center)));
        }

        // The game dissolves new things and terrain in over half a second, which is too short to hide them. Both times are fixed numbers in its code.
        private static float FadeTime() => Mathf.Max(0.05f, Settings.FadeIn);
        private static float FadeSpeed() => 1 / FadeTime();
        // Ground that is nearly gone is switched off. The game leaves the coarser shape on for two seconds at a fade of 0.001. Its pattern has 16 steps, so a sixteenth of the points is still drawn, and a picture without the pattern shows all of it.
        private const float Thinnest = 1 / 16f;
        private static void Thin(List<MeshRenderer> __0, float __1) { foreach (var r in __0) r.enabled = __1 >= Thinnest; }
        private static void ThinOn(List<MeshRenderer> __0, bool __1, float __2) { if (__1 && __2 < Thinnest) foreach (var r in __0) r.enabled = false; }
        public static int Slowed { get; private set; }
        private static IEnumerable<CodeInstruction> SlowThings(IEnumerable<CodeInstruction> code) => Swap(code, 0.5f, nameof(FadeTime));
        private static IEnumerable<CodeInstruction> SlowGround(IEnumerable<CodeInstruction> code) => Swap(code, 2f, nameof(FadeSpeed));
        private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code, float number, string with)
        {
            int n = 0; foreach (var c in code) if (c.opcode == OpCodes.Ldc_R4 && (float)c.operand == number) { n++; Slowed++; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ViewDistance), with)) { labels = c.labels, blocks = c.blocks }; } else yield return c;
            if (n == 0) Plugin.Log.LogWarning($"fade-in: {number} not found, the game's own time stays");
        }

        // When the game reloads its terrain it drops the old mesh builders without giving back their memory, about 500 MB every time. By now
        // they are idle and their threads have been told to stop.
        private static void Free(WorldStreamer __instance)
        {
            var old = __instance.clipmapStreamer; if (old == null) return;
            foreach (var builder in old.meshBuilderPool) builder.Dispose();
        }

        // Blocks of terrain per side, for a level that has "normal" of them in the game. Odd numbers keep the player in the middle.
        private static int Side(int normal, float by) => Mathf.RoundToInt((normal * by - 1) / 2) * 2 + 1;

        private static void Streaming(LargeWorldStreamer.Settings __result)
        {
            // The map in blocks of 160 m. The game keeps 5 to each side, 320 to 400 m, but its fourth level reaches 512 m and more: a cave that goes on further had no wall there, and in clear water that hole shone.
            int side = Settings.View > 2.85f ? 11 : Settings.View > 2 ? 9 : 7; // at 3 times the third level reaches up to 704 m, 9 blocks only 640 m for certain: 176 of the 576 blocks of the fourth level then never came (T-83)
            __result.octreesSettings.batchesPerSide = Mathf.Max(side, __result.octreesSettings.batchesPerSide);
            _maps = __result.octreesSettings.batchesPerSide; Measure(); if (!Settings.FullMap.On) return;
            // The fourth level reaches 512 to 640 m around the player, but the game keeps only 320 to 400 m of the detailed map loaded. Blocks past
            // that never appear, so their whole coarse block of 256 m stayed, as near as 150 m: the other half of KI-11.
            _maps = __result.octreesSettings.batchesPerSide = Mathf.Max(9, __result.octreesSettings.batchesPerSide); Measure(); __result.octreesSettings.batchesVertically = 7;
            // The whole map is 26 x 20 x 26 of them. Only the coarsest shape is kept in memory for this level.
            var far = __result.lowDetailOctreesSettings;
            far.batchesPerSide = 26; far.batchesVertically = 20;
            far.centerMin = far.centerMax = new Int3(13, 10, 13);
        }

        private static void Terrain(ClipMapManager.Settings __result)
        {
            _distance = Settings.View; _map = Settings.FullMap.On; _detail = Settings.Detail;
            for (int i = 0; i < 3; i++)
            {
                var l = __result.levels[i];
                l.chunksPerSide = Side(l.chunksPerSide, _distance); l.chunksVertically = Side(l.chunksVertically, 1 + (_distance - 1) * 0.6f);
            }
            var last = __result.levels[3]; if (_distance > 1.3f && !_map) last.chunksPerSide = 12;
            _side = __result.levels[2].chunksPerSide; _last = last.chunksPerSide; Measure();
            // The same reach in more or less detail: how far the simplified shape may be off, how many kinds of ground a block shows, and for much more detail also twice as many points along each side.
            if (_detail != 1) for (int i = 1; i < 4; i++) { var l = __result.levels[i]; l.visual.simplify.maxError /= _detail; if (_detail >= 1.5f) l.maxBlockTypes *= 2; if (_detail >= 2 && l.downsamples > 0) l.downsamples--; }
            // Above 2, grass (T-63): the second level loses its thinning, and the third, twice as far out, gets grass too, which the game never gives it. A second step of finer points
            // would make the blocks of the fourth level eight times as large to build. Only where the points are a metre apart: grass grows with the size of the points.
            float more = Mathf.Clamp01(_detail - 2);
            if (more > 0)
            {
                var near = __result.levels[1].grassSettings; near.reduction *= 1 - more; near.maxVerts = near.maxTris = 20000;
                var third = __result.levels[2]; if (third.downsamples == 0) { third.grass = true; third.grassSettings.reduction = 1 - 0.5f * more; third.grassSettings.maxVerts = third.grassSettings.maxTris = 40000; }
            }
            if (!_map) return;
            var far = __result.levels[4]; // blocks of 256 m
            far.ignoreMeshes = false; far.chunksPerSide = 16; far.chunksVertically = 13; far.maxBlockTypes = 4; far.fadeMeshes = true;
            far.visual.simplify.maxError = 1;
        }

        // A coarse block is only hidden when all eight finer blocks inside it are there. The fourth level is a box of 8 x 4 x 8 blocks around the
        // player's own block, so half of the time its outer layer fills only half of the coarse blocks, which then showed instead, as close as a
        // few metres above or below. Moving the box in steps of two blocks keeps it lined up.
        private static void Center(ClipmapLevel __instance, ref Int3 position)
        {
            if (!_map || __instance.id != 3) return;
            int step = __instance.cellSize * 2;
            Int3 Even(Int3 p) => Int3.FloorDiv(p + step / 2, step) * step;
            position = Even(position);
        }

        private static void Objects(LargeWorldStreamer.Settings ___settings) { if (Settings.View > 1.15f) ___settings.batchLoadRings = Mathf.Max(2, ___settings.batchLoadRings); }
    }
}
