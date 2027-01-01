using System;
using UnityEngine;

namespace Photic
{
    /// Weather that changes by itself: calm and rough days, and now and then a storm that builds up, rages and clears. Everything that belongs to it moves together: clouds, waves, foam, spray, rain and lightning.
    /// Worked out from the game's clock alone, so it is the same for everyone in a shared world and after loading a save. The sliders set the normal day; a storm adds to them.
    public static class Weather
    {
        public static float? Force; // for tests: how much of a storm there is
        public const double Slot = 900; // seconds of game time, three quarters of a day: at most one storm in each
        private const float Rise = 100, Fall = 130;
        private static float _storm, _wind;

        /// Kinds of weather for the main menu, another one with every start: in the plan of a world most moments look alike. How much of a storm, and how far the clouds are from an ordinary day (as Swing).
        private static readonly (string Name, float Storm, float Swing)[] Kinds = { ("clear", 0, -1), ("cloudy", 0, 1), ("rain", 0.72f, 0.6f), ("storm", 1, 1) };
        public static int Kind = -1; public static string KindName => Kind < 0 ? "none yet" : Kinds[Kind].Name;
        /// Not the same twice in a row, also not after a new start of the game. Without storms in the settings only the dry ones.
        public static void ChooseKind()
        {
            string file = System.IO.Path.Combine(Settings.Folder, "menu-weather.txt"); int last = -1; try { if (System.IO.File.Exists(file)) int.TryParse(System.IO.File.ReadAllText(file), out last); } catch (System.IO.IOException) { }
            int n = Settings.Storms > 0 ? Kinds.Length : 2; do Kind = new System.Random().Next(n); while (Kind == last);
            try { System.IO.File.WriteAllText(file, Kind.ToString()); } catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException) { } // then it may come twice
            Plugin.Log.LogInfo("menu: weather " + KindName);
        }
        internal static void Tick()
        {
            if (!Watch.HasClock) { _storm = _wind = 0; return; }
            if (Watch.InMenu && !Force.HasValue)
            {
                if (Kind < 0) ChooseKind(); _storm = Mathf.Clamp(Kinds[Kind].Storm * (0.94f + 0.06f * Swing(Watch.WeatherClock)) * Settings.StormPower, 0, 1.5f); _wind = 0.4f * Swing(Watch.WeatherClock + 300) * Settings.CloudChange; return;
            }
            double time = Watch.WeatherClock; _storm = Mathf.Clamp(Force ?? Storm(time, Settings.Storms) * Settings.StormPower, 0, 1.5f); _wind = Force.HasValue ? 0 : Swing(time + 300) * Settings.CloudChange;
        }
        /// How much of a storm there is at a time, 0 to 1. often: chance of one in each slot.
        public static float Storm(double time, float often)
        {
            if (often <= 0) return 0; float most = 0; long now = (long)Math.Floor(time / Slot);
            for (long n = Math.Max(1, now - 1); n <= now; n++) // not in the first quarter of an hour of a new game
            {
                var r = new System.Random(unchecked((int)(n * 7919 + 1871))); r.NextDouble(); if (r.NextDouble() >= often) continue;
                double start = n * Slot + r.NextDouble() * (Slot - 400), hold = 150 + r.NextDouble() * 250, power = 0.6 + 0.4 * r.NextDouble(), t = time - start;
                most = Mathf.Max(most, (float)power * Mathf.SmoothStep(0, 1, (float)(t / Rise)) * (1 - Mathf.SmoothStep(0, 1, (float)((t - Rise - hold) / Fall))));
            }
            return most;
        }
        /// Slow ups and downs of an ordinary day, about -1 to 1.
        internal static float Swing(double time) { double t = time / 1200 * 2 * Math.PI; return (float)(0.45 * Math.Sin(t * 1.31) + 0.35 * Math.Sin(t * 0.37 + 1) + 0.2 * Math.Sin(t * 3.17 + 2)); }

        /// 0: a normal day. 1: a full storm.
        public static float Now => _storm;
        private static float Part(float from, float to) => Mathf.SmoothStep(0, 1, (_storm - from) / (to - from)); // clouds come first, rain last
        public static float Cover(double time) { float c = Settings.CloudCover; if (c > 0) c = Mathf.Clamp01(Watch.InMenu && Kind >= 0 && !Force.HasValue ? c + (Kinds[Kind].Swing + 0.2f * Swing(time)) * 0.38f : c + Swing(time) * 0.45f * (Force.HasValue ? 0 : (float)Settings.CloudChange) * Mathf.Min(1, c * 4)); return Mathf.Lerp(c, Mathf.Max(c, 0.96f), Part(0, 0.6f)); }
        public static float CloudDense => Settings.CloudDense * Mathf.Lerp(1, 1.9f, Part(0.1f, 0.9f));
        public static float CloudBase => Mathf.Lerp(Settings.CloudBase, Mathf.Min(Settings.CloudBase, 750), Part(0, 0.9f));
        public static float CloudHeight => Settings.CloudHeight * Mathf.Lerp(1, 1.35f, Part(0.1f, 0.9f));
        public static float Haze => Settings.SkyHaze * Mathf.Lerp(1, 2.5f, Part(0.3f, 1));
        public static float Waves => Settings.WaveHeight * (1 + 0.3f * _wind) * Mathf.LerpUnclamped(1, 2.4f, _storm);
        public static float Foam => Settings.SeaFoam; // taller waves break more by themselves
        public static float Spray => Settings.Spray * Mathf.LerpUnclamped(1, 1.6f, _storm);
        public static float Rain => Mathf.Clamp01(Settings.Rain + 0.75f * Part(0.4f, 1));
        public static float Lightning => Settings.Lightning * Mathf.Clamp01(Rain * 1.6f);
    }
}
