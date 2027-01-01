using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The graphics overhaul itself.
    [BepInPlugin("photic", "Photic", "0.3.0")]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log { get; private set; }
        public static AssetBundle Shaders { get; private set; }
        public static ConfigEntry<KeyboardShortcut> OnOff { get; private set; }
        public static ConfigEntry<KeyboardShortcut> MenuKey { get; private set; }

        /// Tests switch features on themselves, to be able to compare with and without. "main-menu:as-played", "player-logs" and "nautilus" start everything the way it starts for a player.
        private static bool ForTests { get { var a = Environment.GetCommandLineArgs(); return Array.IndexOf(a, "-photic-test") >= 0 && !Array.Exists(a, x => x.StartsWith("only=main-menu:as-played") || x.StartsWith("only=player-logs") || x.StartsWith("only=nautilus")); } }

        private void Awake()
        {
            Log = Logger; var harmony = new Harmony("photic");
            try { Running.Begin(harmony); } catch (Exception e) { Log.LogWarning(e); } // what it writes down is only for reports
            Running.Doing = "starting its effects";
            string path = Path.Combine(Path.GetDirectoryName(Info.Location), "photic.shaders");
            Shaders = AssetBundle.LoadFromFile(path);
            if (Shaders == null) { Log.LogError("Could not load " + path + ". All features are off."); return; }
            Dither.Install(harmony); ToneMap.Install(harmony); Floating.Install(harmony); HdrOutput.Install();
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return;
            GlowStrengths.Load(Path.Combine(Path.GetDirectoryName(Info.Location), "photic.glow.txt"));
            Dx12Waves.Install(harmony);
            RayMeshes.Install(harmony);
            Ambient.Install(harmony);
            WaterFog.Install(harmony); Rooms.Install(harmony); Pools.Install(harmony);
            Sea.Install(harmony); Heavens.Install(harmony); AirFog.Install(); Afloat.Install(harmony); KickedUp.Install(harmony); CreatureDust.Install(harmony); Gas.Install(harmony); Flat.Install(harmony); Splashdown.Install(harmony); MaskWater.Install(harmony); Wildlife.Install(harmony); Holograms.Init(harmony);
            Lens.Install(harmony);
            ViewDistance.Install(harmony);
            Upscaler.Install(harmony);
        }

        private void Start()
        {
            Begin(); if (!ForTests) { StartCheck.Create(); CrashNote.Create(); }
        }
        private void Begin()
        {
            if (Shaders != null && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 && !ForTests)
            {
                MenuKey = Config.Bind("Keys", "Settings menu", new KeyboardShortcut(KeyCode.F9), "Opens and closes the settings menu.");
                OnOff = Config.Bind("Keys", "Photic on and off", new KeyboardShortcut(KeyCode.F10), "Switches the whole mod off and on again while playing, to compare it with the original game.");
                var light = Illumination.Create();
                if (light == null) { Running.Chosen(false); return; }
                Settings.Begin();
                light.FollowSettings = true;
                SettingsMenu.Create(); Dlss.StartEarly(); Running.Chosen(true);
            }
        }

        public static T Shader<T>(string file) where T : UnityEngine.Object
        {
            var a = Shaders.LoadAsset<T>("assets/shaders/" + file.ToLowerInvariant());
            if (a == null) throw new Exception("Missing from shader bundle: " + file);
            return a;
        }
    }
}
