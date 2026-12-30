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

        private static float _ground = 512, _things = 224;
        /// How far the world is loaded, in metres: terrain, and things either as the game loads them or as our simple models.
        public static float Edge => Mathf.Clamp(Mathf.Min(_map ? 5000 : _ground, Mathf.Max(Settings.FarThings, _things)), 60, 5000);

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
            Ground.Install(h); Relief.Install(h); RawShine.Install(h);
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "ParseStreamingSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Streaming)));
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "ParseClipmapSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Terrain)));
            h.Patch(AccessTools.Method(typeof(LargeWorldStreamer), "LoadSettings"), postfix: new HarmonyMethod(typeof(ViewDistance), nameof(Objects)));
            h.Patch(AccessTools.Method(typeof(WorldStreamer), "CreateStreamers"), prefix: new HarmonyMethod(typeof(ViewDistance), nameof(Free)));
            h.Patch(AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(LargeWorldEntity), "UpdateFading")), transpiler: new HarmonyMethod(typeof(ViewDistance), nameof(SlowThings)));
            h.Patch(AccessTools.Method(typeof(ClipmapChunk), "ManagedUpdate"), transpiler: new HarmonyMethod(typeof(ViewDistance), nameof(SlowGround)));
            h.Patch(AccessTools.Method(typeof(ClipmapLevel), "UpdateCenter"), prefix: new HarmonyMethod(typeof(ViewDistance), nameof(Center)));
        }

        // The game dissolves new things and terrain in over half a second, which is too short to hide them. Both times are fixed numbers in its code.
        private static float FadeTime() => Mathf.Max(0.05f, Settings.FadeIn);
        private static float FadeSpeed() => 1 / FadeTime();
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

        public static bool NineOnly; // TRIAL(T-83): for the test
        private static void Streaming(LargeWorldStreamer.Settings __result)
        {
            // The map in blocks of 160 m. The game keeps 5 to each side, 320 to 400 m, but its fourth level reaches 512 m and more: a cave that goes on further had no wall there, and in clear water that hole shone.
            int side = Settings.View > 2.85f && !NineOnly ? 11 : Settings.View > 2 ? 9 : 7; // TRIAL(T-83): from 2.86 on the third level reaches up to 704 m, 9 blocks only 640 m for certain
            __result.octreesSettings.batchesPerSide = Mathf.Max(side, __result.octreesSettings.batchesPerSide);
            if (!Settings.FullMap.On) return;
            // The fourth level reaches 512 to 640 m around the player, but the game keeps only 320 to 400 m of the detailed map loaded. Blocks past
            // that never appear, so their whole coarse block of 256 m stayed, as near as 150 m: the other half of KI-11.
            __result.octreesSettings.batchesPerSide = Mathf.Max(9, __result.octreesSettings.batchesPerSide); __result.octreesSettings.batchesVertically = 7;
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
            _ground = last.chunksPerSide * (__result.chunkMeshRes << 3) / 2f; _things = __result.levels[2].chunksPerSide * (__result.chunkMeshRes << 2) / 2f;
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
