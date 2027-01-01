using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Photic
{
    /// How strongly each kind of glowing material lights its surroundings. Read from photic.glow.txt, again whenever that file changes.
    public static class GlowStrengths
    {
        private static readonly List<KeyValuePair<string, float>> Rules = new List<KeyValuePair<string, float>>();
        private static readonly List<KeyValuePair<string, Vector3>> Tints = new List<KeyValuePair<string, Vector3>>();
        /// What a colour of its own in the file makes of a material's glow, for the rays only.
        internal static Vector3 Tint(string material) { foreach (var t in Tints) if (material.IndexOf(t.Key, StringComparison.OrdinalIgnoreCase) >= 0) return t.Value; return Vector3.one; }
        private static string _path;
        private static DateTime _read;
        private static float _nextLook;
        private static bool _changed;

        public static void Load(string path) { _path = path; Read(); }

        private static void Read()
        {
            if (!File.Exists(_path)) return;
            _read = File.GetLastWriteTimeUtc(_path);
            var rules = new List<KeyValuePair<string, float>>(); var tints = new List<KeyValuePair<string, Vector3>>();
            try
            {
                foreach (var line in File.ReadAllLines(_path))
                {
                    var t = line.Trim();
                    if (t.Length == 0 || t[0] == '#') continue;
                    int gap = t.IndexOfAny(new[] { ' ', '\t' });
                    if (gap > 0 && t.IndexOf('/') is int cut && cut > 0 && cut < gap)
                    {
                        var c = t.Substring(0, gap).Split('/'); var rgb = new Vector3(); bool good = c.Length == 3; for (int i = 0; good && i < 3; i++) { good = float.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float one); rgb[i] = Mathf.Clamp(one, 0, 100); }
                        if (!good || rgb.y <= 0) { Plugin.Log.LogWarning("photic.glow.txt: cannot read this line: " + t); continue; } string thing = t.Substring(gap).Trim(); rules.Add(new KeyValuePair<string, float>(thing, rgb.y)); tints.Add(new KeyValuePair<string, Vector3>(thing, rgb / rgb.y));
                    }
                    else if (gap > 0 && float.TryParse(t.Substring(0, gap), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) rules.Add(new KeyValuePair<string, float>(t.Substring(gap).Trim(), Mathf.Clamp(v, 0, 100)));
                    else Plugin.Log.LogWarning("photic.glow.txt: cannot read this line: " + t);
                }
            }
            catch (IOException) { _read = default; return; } // still being saved
            Rules.Clear(); Rules.AddRange(rules); Tints.Clear(); Tints.AddRange(tints); Levels++;
            _changed = true;
        }

        /// True once after every change.
        internal static bool Changed()
        {
            if (_path != null && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 1;
                if (File.Exists(_path) && File.GetLastWriteTimeUtc(_path) != _read) Read();
            }
            float inside = Settings.GlowInside; if (inside != _inside) { _inside = inside; _changed = true; } float painted = Settings.GlowPainted; if (painted != _painted) { _painted = painted; Levels++; _changed = true; }
            bool c = _changed; _changed = false;
            return c;
        }

        // Set in the menu for single materials; these go before the file.
        private static readonly Dictionary<string, float> _own = new Dictionary<string, float>();
        public static IReadOnlyDictionary<string, float> Own => _own;
        public static void SetOwn(string material, float v) { if (float.IsNaN(v) || _own.TryGetValue(material, out float was) && was == v) return; _own[material] = Mathf.Clamp(v, 0, 100); _changed = true; Settings.Version++; }
        public static void DropOwn(string material) { if (_own.Remove(material)) { _changed = true; Settings.Version++; } }
        public static void ClearOwn() { if (_own.Count > 0) { _own.Clear(); _changed = true; Settings.Version++; } }

        // Screens and lamps inside vehicles have a slider of their own: they shine right in the player's face. Lockers and fabricators also stand in bases, so they are not in here.
        private static readonly string[] Inside = { "SeaMoth_indoor", "exosuit_01_fp", "cyclops_emissives", "submarine_control_room", "submarine_engine_", "submarine_lower_engine", "submarine_launch_bay", "submarine_main_room", "submarine_diving_chamber", "submarine_ladder_hallway", "submarine_decal" };
        private static float _inside = 1, _painted = -1;
        public static bool IsInside(string material) => Array.Exists(Inside, n => material.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
        /// What the rays use: the strength of the material and the slider for vehicle interiors.
        internal static float Lit(string material) => Of(material) * (IsInside(material) ? Settings.GlowInside : 1);
        /// Goes up whenever the light of judged things changes.
        internal static int Levels { get; private set; } = 1;
        private static readonly Dictionary<string, Vector2> _tried = new Dictionary<string, Vector2>();
        /// Tries other light for a thing than glow-rule.txt says, by day and at night, in shares of its strongest glow in the game.
        public static void TryLevel(string material, float day, float night) { _tried[material] = new Vector2(day, night); Levels++; _changed = true; }
        public static void ClearLevels() { if (_tried.Count == 0) return; _tried.Clear(); Levels++; _changed = true; }
        internal static bool Level(string material, out Vector2 level) => _tried.TryGetValue(material, out level) || Rule(material, out level);
        // Glow that was looked at and judged, by exact name: the light it gives by day and at night, in shares of its strongest glow in the game. See GlowLevels.
        private static Dictionary<string, Vector2> _rule;
        private static bool Rule(string material, out Vector2 real)
        {
            if (_rule == null)
            {
                _rule = new Dictionary<string, Vector2>(StringComparer.Ordinal);
                using (var s = typeof(GlowStrengths).Assembly.GetManifestResourceStream("Photic.glow-rule.txt")) if (s != null) using (var r = new StreamReader(s)) for (string t; (t = r.ReadLine()) != null;)
                {
                    var p = t.Split(new[] { ' ' }, 3); if (p.Length == 3 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float a) && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float b)) _rule[p[2]] = new Vector2(a, b);
                }
            }
            return _rule.TryGetValue(material, out real);
        }

        public static float Of(string material)
        {
            return _own.TryGetValue(material, out float own) ? own : Normal(material);
        }
        /// The tuned strength, from the file. The menu shows this as 1.
        public static float Normal(string material)
        {
            foreach (var r in Rules) if (material.IndexOf(r.Key, StringComparison.OrdinalIgnoreCase) >= 0) return r.Value;
            return 1;
        }
    }
}
