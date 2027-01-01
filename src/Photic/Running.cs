using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Writes down what the game is doing while it starts and loads, so that a crash or a freeze on somebody else's PC can be understood from BepInEx\LogOutput.log and Player.log.
    /// While playing it costs one number per frame, and a thread that looks at it every two seconds.
    public class Running : MonoBehaviour
    {
        /// What Photic does on the main thread at this moment, or null. Named in the line that is written when the game stands still.
        internal static volatile string Doing;
        private const int StandsStill = 10000; // ms without a new picture
        private static readonly Stopwatch Clock = Stopwatch.StartNew(); private static long _beat; private static volatile bool _away, _native, _closing; private static volatile string _where = "starting", _ours = ""; public static string Where => _where;

        /// First thing of all in the mod.
        internal static void Begin(Harmony h)
        {
            CardMemory.Begin(); Take();
            Say($"DirectX in use: {SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsDeviceName} with {SystemInfo.graphicsMemorySize / 1024f:0.0} GB. Game version {Application.version}. {Memory()}");
            if (Type.GetType("Photic.EarlyStart.EarlyStart, Photic.EarlyStart") == null) { NoEarlyStart = true; Plugin.Log.LogError(@"MISSING: Photic.EarlyStart.dll. It belongs in BepInEx\patchers. Without it the game runs on DirectX 11 and keeps its original graphics."); }
            foreach (var m in typeof(WaitScreen).GetMethods().Where(m => m.Name == "Add")) h.Patch(m, postfix: new HarmonyMethod(typeof(Running), nameof(Begins)));
            h.Patch(AccessTools.Method(typeof(WaitScreen), "Remove"), prefix: new HarmonyMethod(typeof(Running), nameof(Ends)));
            var o = new GameObject("Photic running") { hideFlags = HideFlags.HideAndDontSave }; DontDestroyOnLoad(o); o.AddComponent<SceneCleanerPreserve>(); o.AddComponent<Running>();
            new Thread(Look) { IsBackground = true, Name = "Photic running" }.Start();
        }
        internal static bool NoEarlyStart { get; private set; }
        /// The main settings, once they are read.
        internal static void Chosen(bool works)
        {
            if (!works) { Say("Photic's light could not start, see the lines above."); return; }
            string level = Settings.Level >= 0 ? Settings.Levels[Settings.Level] : $"own mix, closest to {Settings.Levels[Settings.Nearest]}"; string Of(params Setting[] all) => string.Join(", ", all.Select(s => s.Name + " " + s.Text));
            Say($"Ray tracing by this card: {(NativeRays.Rays ? "yes" : "NO, so light comes from voxels")}. Settings: look {Settings.Current}{(Settings.Changed ? " (changed)" : "")}, quality {level}, {Of(Settings.Mode, Settings.Upscaling, Settings.UpscalingMethod, Settings.Rebuild, Settings.FrameGeneration, Settings.Hdr, Settings.View, Settings.Pooled)}");
        }

        // ---- The steps of loading: the game's own, and those of other mods that show theirs in the same way ----
        private class Step { public string Name; public long From; }
        private static readonly List<Step> _steps = new List<Step>(); private static long _from, _said; private static ulong _most; private static bool _loading, _seen;
        private static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            { "SaveFilesLoad", "reading the save" }, { "SceneCyclops", "the Cyclops" }, { "SceneEscapePod", "the escape pod" }, { "SceneAurora", "the Aurora" }, { "Builder", "parts for building bases, shown as \"Preloading base\" with Nautilus" },
            { "WorldMount", "opening the world" }, { "WorldTiles", "first parts of the world" }, { "Clipmap", "ground" }, { "EntityCells", "plants, creatures and things" }, { "Equipment", "what the player carries" }, { "Root", "all steps together" }
        };
        private static string Named(string step) => Words.TryGetValue(step, out string w) ? $"{step} ({w})" : step;
        private static string Seconds(long ms) => (ms / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " s";
        private static void Begins(object __result)
        {
            if (!(__result is WaitScreen.IWaitItem item) || item.stage == null || item.stage == "FadeInDummy") return; long now = Clock.ElapsedMilliseconds;
            if (!_loading) { _loading = true; _seen = false; _from = now; _most = 0; _steps.Clear(); Say("A world is being loaded."); }
            _steps.Add(new Step { Name = item.stage, From = now }); Is(item.stage == "Root" ? "loading a world" : "loading a world, step " + Named(item.stage)); Say($"loading, {Seconds(now - _from)}: {Named(item.stage)} begins. {Now()}");
        }
        private static void Ends(object __0)
        {
            if (!(__0 is WaitScreen.IWaitItem item)) return; int at = _steps.FindLastIndex(s => s.Name == item.stage); if (at < 0) return; long now = Clock.ElapsedMilliseconds, took = now - _steps[at].From; _steps.RemoveAt(at); Is("loading a world, after step " + Named(item.stage));
            if (took >= 500) Say($"loading, {Seconds(now - _from)}: {item.stage} done after {Seconds(took)}. {Now()}"); // the very short ones show by the next one beginning
        }

        // ---- Every frame ----
        private bool _menu;
        private void Update()
        {
            Doing = null; long now = Clock.ElapsedMilliseconds, gap = now - Interlocked.Exchange(ref _beat, now);
            if (gap > StandsStill && !_away) Say($"The game goes on after it stood still for {Seconds(gap)}.");
            if (!_native && !ReferenceEquals(Illumination.Main, null)) _native = true;
            if (_loading)
            {
                if (WaitScreen.IsWaiting) _seen = true;
                if (now - _said > 10000) Say($"loading, {Seconds(now - _from)}: still {(_steps.Count > 0 ? _steps[_steps.Count - 1].Name : "between two steps")}. {Now()}");
                if (_seen && !WaitScreen.IsWaiting) { _loading = false; bool world = Player.main != null; Say($"{(world ? "The world is loaded" : "Loading has ended without a world")}, after {Seconds(now - _from)}. {Now()} Most of the card's memory at the end of a step: {G(_most)}"); Is(world ? "playing" : "in the main menu"); }
                return;
            }
            bool menu = uGUI_MainMenu.main != null; if (menu == _menu) return; _menu = menu; if (menu) Is("in the main menu");
        }
        private void OnApplicationFocus(bool here) { _away = !here && !Application.runInBackground; Interlocked.Exchange(ref _beat, Clock.ElapsedMilliseconds); } // then the game stands still on purpose
        private void OnApplicationQuit() { _closing = true; if (Keeps) try { File.Delete(Note); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } }

        // ---- The other thread ----
        private static void Look()
        {
            long told = 0;
            while (!_closing)
            {
                Thread.Sleep(2000); if (_closing) return;
                try
                {
                    if (_native) NativeRays.PrintLog(); // what the native part says about faults
                    long gap = Clock.ElapsedMilliseconds - Interlocked.Read(ref _beat); if (_away || gap < StandsStill) { told = 0; continue; }
                    if (gap < told * 2) continue; told = gap; Say($"The game has stood still for {Seconds(gap)}, while {_where}. Busy with: {(Doing is string ours ? "Photic, " + ours : "the game itself, another mod or the graphics driver")}. {Memory()} {_ours}", LogLevel.Warning);
                }
                catch (Exception e) { Plugin.Log.LogWarning("the watch over the game ended: " + e.Message); return; }
            }
        }

        // ---- The lines ----
        /// Straight onto the disk. BepInEx itself writes its file only every two seconds, and a crash would swallow the lines that matter.
        private static void Say(string line, LogLevel level = LogLevel.Info) { Plugin.Log.Log(level, line); if (level == LogLevel.Info) _said = Clock.ElapsedMilliseconds; Flush(); }
        internal static void Flush() { foreach (var l in BepInEx.Logging.Logger.Listeners) if (l is DiskLogListener d) d.LogWriter?.Flush(); }
        private static string G(ulong bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        private static string Now()
        {
            if (CardMemory.Read(out ulong used, out _) && used > _most) _most = used; var scene = Illumination.Main?.Scene; _ours = "";
            if (scene != null) { var s = NativeRays.GetStats(); _ours = $"Photic: {scene.Objects} things in its scene, {scene.Waiting} to look at, {s.Meshes} shapes with {s.DataMB + s.SceneMB} MB, {s.Waiting} on their way."; }
            return Memory() + " " + _ours;
        }
        [StructLayout(LayoutKind.Sequential)] private struct PcState { public uint Size, Load; public ulong Total, Free, CommitTotal, CommitFree, A, B, C; }
        [DllImport("kernel32")] private static extern bool GlobalMemoryStatusEx(ref PcState m);
        [StructLayout(LayoutKind.Sequential)] private struct Own { public uint Size, Faults; public UIntPtr Peak, Set, A, B, C, D, Page, PeakPage; }
        [DllImport("kernel32")] private static extern bool K32GetProcessMemoryInfo(IntPtr process, out Own m, uint size);
        private static string Memory()
        {
            var pc = new PcState { Size = 64 }; GlobalMemoryStatusEx(ref pc); K32GetProcessMemoryInfo(new IntPtr(-1), out var own, (uint)Marshal.SizeOf<Own>());
            return $"Memory: game {G((ulong)own.Page)}, free in the PC {G(pc.Free)} ({G(pc.CommitFree)} with the page file), card {(CardMemory.Read(out ulong used, out ulong most) ? $"{G(used)} of {G(most)} for the game" : "unknown")}.";
        }

        // ---- The note that tells the next start how this one ended. Photic.EarlyStart puts it there (StartReport.Mark). ----
        /// Tests leave the player's folder alone.
        private static bool Keeps { get { var a = Environment.GetCommandLineArgs(); return Array.IndexOf(a, "-photic-test") < 0 || a.Any(x => x.StartsWith("photic-settings=")); } }
        private static string Note => Path.Combine(Settings.Folder, "running.txt");
        /// What the game was doing when it crashed or was cut off the last time, or null.
        public static string EndedWhile { get; private set; }
        private static void Is(string what) { _where = what; if (Keeps && !NoEarlyStart) try { File.WriteAllText(Note, what); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } }
        private static void Take()
        {
            string last = Path.Combine(Settings.Folder, "ended-early.txt"); if (!Keeps) return;
            try { if (File.Exists(last)) { EndedWhile = File.ReadAllText(last).Trim(); File.Delete(last); Report.KeepCrashLog(); } } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); }
        }
    }
}
