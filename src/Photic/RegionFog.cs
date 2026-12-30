using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Photic
{
    /// How thick the water of each region is, compared with the others. WaterMap multiplies loss, scatter and own light of every kind of water by it, so the colour stays as it is, everything that looks up the fog follows by itself, and borders blend.
    /// Light of lamps and bounced light on its way through the water goes with it, as with Turbidity; light that falls on things does not.
    /// The levels: with 1 one sees about a fifth farther than in the original.
    public static class RegionFog
    {
        private struct Region { public string Key, Name; public float Level; public string[] Waters; }
        // Waters: how the names of the game's kinds of water begin.
        private static readonly Region[] All =
        {
            R("shallows", "Safe Shallows", 0.6f, "safeShallows"), R("kelp", "Creepvine Forests", 1, "kelpForest"), R("plateaus", "Grassy Plateaus", 0.7f, "grassyPlateaus"), R("river", "Lost River", 1.95f, "LostRiver", "Precursor_LostRiverBase", "PrecursorCave_GhostTree"),
            R("mushroom", "Mushroom Forest", 1.1f, "mushroomForest", "PrecursorCave_MushroomForest"), R("jelly", "Jellyshroom Caves", 1.2f, "jellyshroomCaves"), R("bloodkelp", "Blood Kelp Zones", 1.15f, "bloodKelp"), R("bulb", "Bulb Zone", 1.15f, "kooshZone", "PrecursorCave_KooshZone"),
            R("dunes", "Dunes", 1.15f, "dunes"), R("crash", "Crash Zone", 1, "crashZone"), R("mountains", "Mountains", 0.9f, "mountains"), R("sparse", "Sparse Reef", 1, "sparseReef"), R("treader", "Sea Treader's Path", 1.1f, "seaTreaderPath"),
            R("grandreef", "Grand Reef", 0.85f, "grandReef", "deepGrandReef"), R("islands", "Underwater and Floating Islands", 1, "underwaterIslands", "floatingIsland"), R("lava", "Lava Zones", 1, "ilz", "InactiveLavaZone", "ALZ", "Lava", "Precursor_LavaCastleBase"),
        };
        // Pockets the original has thick water in already: with the full level of their region one could not find the way. The Ghost Tree: a leviathan lives there, so it is seen from as far as in the original.
        private static readonly (string Water, float Most)[] Thick = { ("LostRiver_SkeletonCave_Skeleton", 1), ("LostRiver_BonesField_Cave", 1.2f), ("LostRiver_BonesField_LakePit", 1.4f), ("LostRiver_GhostTree", 1.25f) };
        private static Region R(string key, string name, float level, params string[] waters) => new Region { Key = key, Name = name, Level = level, Waters = waters };
        private static Setting[] _levels;
        /// Key and level of every region, for files from when the sliders showed the levels themselves.
        internal static IEnumerable<(string Key, float Level)> Levels => All.Select(r => ("fog.in." + r.Key, r.Key == "islands" || r.Key == "sparse" ? 0.9f : r.Key == "river" ? 2.05f : r.Level));

        internal static Setting[] Make(Func<string, string, float, string, Setting> add) => _levels = Array.ConvertAll(All, r => add("fog.in." + r.Key, r.Name, r.Level, "How cloudy the water is in this region, on top of Turbidity."));
        /// Changes with every number here.
        internal static float Stamp { get { float s = Settings.Regions; for (int i = 0; i < _levels.Length; i++) s = s * 1.37f + _levels[i]; return s; } }
        internal static bool IsLava(string water) => !string.IsNullOrEmpty(water) && Array.Find(All, r => r.Key == "lava").Waters.Any(w => water.StartsWith(w, StringComparison.OrdinalIgnoreCase));
        /// For a kind of water of the game, by its name.
        public static float Of(string water)
        {
            if (string.IsNullOrEmpty(water) || Settings.Regions <= 0) return 1; float level = 1;
            for (int i = 0; i < All.Length; i++) foreach (string w in All[i].Waters) if (water.StartsWith(w, StringComparison.OrdinalIgnoreCase)) level = _levels[i];
            foreach (var t in Thick) if (water.StartsWith(t.Water, StringComparison.OrdinalIgnoreCase)) level = Mathf.Min(level, t.Most);
            return Mathf.Pow(Mathf.Max(level, 0.05f), Settings.Regions);
        }
    }
}
