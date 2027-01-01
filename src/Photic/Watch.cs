using UnityEngine;

namespace Photic
{
    /// Which camera shows the world, and what time it is there. In the main menu the game's "main camera" only draws the buttons, and there is no clock.
    public static class Watch
    {
        private static Camera _menu; private static float _look; private static double _day = 1200.0 * (10 + new System.Random().Next(400)); private static bool _chosen;

        /// The scene behind the main menu is on show.
        public static bool Menu { get { Look(); return _menu != null && _menu.isActiveAndEnabled; } }
        public static Camera Camera => Menu ? _menu : MainCamera.camera;
        private static void Look()
        {
            if (Player.main != null) { _menu = null; _chosen = false; Weather.Kind = -1; return; }
            if (_menu != null || Time.unscaledTime < _look && Time.unscaledTime > _look - 1) return; _look = Time.unscaledTime + 0.3f;
            var fade = Object.FindObjectOfType<MenuSceneFadeIn>(); _menu = fade != null ? fade.GetComponent<Camera>() : null;
        }

        /// Choose a new day for the menu when the clock is next asked for.
        internal static void Again() => _chosen = false;
        /// The main menu, which has no clock of its own.
        internal static bool InMenu => DayNightCycle.main == null;
        public static bool HasClock => DayNightCycle.main != null || Menu;
        /// Seconds of game time. The menu has a day of its own, another one with every start, so its weather differs.
        public static double Clock
        {
            get
            {
                if (DayNightCycle.main != null) return DayNightCycle.main.timePassedAsDouble;
                if (!_chosen && Menu && Heavens.Working && uSkyManager.main != null) { _chosen = true; if (Settings.PlanetPath.On) Heavens.ShowPlanet(uSkyManager.main, _menu, ref _day); }
                return _day + Time.time;
            }
        }
        /// The clock the planet goes by. In the menu it stands still, or it would be gone after a few minutes.
        public static double PlanetClock => DayNightCycle.main == null ? Clock - Time.time : Clock;
        /// The clock the weather goes by. Three times as fast in the menu, or nobody would ever see it change there.
        public static double WeatherClock => DayNightCycle.main == null ? Clock + Time.time * 2 : Clock;
    }
}
