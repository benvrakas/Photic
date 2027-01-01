using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using Mono.Cecil;

namespace Photic.EarlyStart
{
    /// Runs before the game opens its window (BepInEx/patchers), because normal mods start too late for two things: choosing DirectX 12, and frame generation,
    /// which has to be there when the game asks Windows for its screen buffers. Changes nothing in the game's code or files.
    public static class EarlyStart
    {
        public static IEnumerable<string> TargetDLLs => new string[0];
        public static void Patch(AssemblyDefinition _) { }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryExW(string file, IntPtr none, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int TakeScreen(string folder, int frames, int hdr);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Possible();

        public static void Initialize()
        {
            var log = Logger.CreateLogSource("Photic early start"); var args = Environment.GetCommandLineArgs();
            StartReport.Write(log); if (!args.Contains("-photic-test") || args.Any(a => a.StartsWith("photic-settings="))) StartReport.Mark(Folder, log); // tests leave the player's folder alone
            try
            {
                if (DirectX12(log) == false) { log.LogInfo("no DirectX 12, so no frame generation"); return; }
                bool frames = Wanted("framegen"); int hdr = Hdr(); if (!frames && hdr == 0) { log.LogInfo("frame generation and HDR output are off"); return; }
                string folder = Directory.GetFiles(BepInEx.Paths.PluginPath, "PhoticUpscale.dll", SearchOption.AllDirectories).Select(Path.GetDirectoryName).FirstOrDefault();
                if (folder == null) { log.LogWarning("PhoticUpscale.dll is missing"); return; }
                if (frames && !File.Exists(Path.Combine(folder, "PhoticFrames.dll"))) { log.LogWarning("frame generation is on, but its files are missing"); frames = false; }
                var module = LoadLibraryExW(Path.Combine(folder, "PhoticUpscale.dll"), IntPtr.Zero, 0x1100); // looks for what it needs next to itself
                var at = module != IntPtr.Zero ? GetProcAddress(module, "SNU_TakeScreen") : IntPtr.Zero; var can = module != IntPtr.Zero ? GetProcAddress(module, "SNU_HdrPossible") : IntPtr.Zero;
                if (at == IntPtr.Zero || can == IntPtr.Zero) { log.LogWarning("could not load PhoticUpscale.dll: " + Marshal.GetLastWin32Error()); return; }
                if (hdr == 1 && ((Possible)Marshal.GetDelegateForFunctionPointer(can, typeof(Possible)))() != 1) hdr = 0; // no such screen: the game keeps its own way to the screen
                if (!frames && hdr == 0) { log.LogInfo("no HDR screen, and frame generation is off"); return; }
                int ok = ((TakeScreen)Marshal.GetDelegateForFunctionPointer(at, typeof(TakeScreen)))(folder, frames ? 1 : 0, hdr);
                log.LogInfo(ok == 1 ? $"ready for the game's window: frame generation {(frames ? "on" : "off")}, HDR output {(hdr > 0 ? "on" : "off")}" : "frame generation and HDR output could not start");
            }
            catch (Exception e) { log.LogError(e); } // the game must always start
            finally { StartReport.Flush(); }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int Redirect(string name, string copy);
        private static readonly string Folder = Path.Combine(Environment.GetCommandLineArgs().Where(a => a.StartsWith("photic-settings=")).Select(a => a.Substring(16)).FirstOrDefault() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\Unknown Worlds\Subnautica"), "Photic"); // the same as Settings.Folder
        private static string Chosen(string name) { string file = Path.Combine(Folder, "last-used.txt"); return File.Exists(file) ? File.ReadAllLines(file).Select(l => l.Replace(" ", "")).Where(l => l.StartsWith(name + "=")).Select(l => l.Substring(name.Length + 1)).LastOrDefault() : null; }

        /// Puts DirectX 12 first for this start of the game. The game reads which system to use from a file; it gets a changed copy of that file, and the file itself stays as it is.
        private static bool DirectX12(ManualLogSource log)
        {
            var args = Environment.GetCommandLineArgs(); bool test = args.Contains("-photic-test"); if (test && !args.Contains("-photic-dx12")) return true; // the test script chooses
            if (!test && Chosen("dx12") == "0") { log.LogInfo("DirectX 12 is switched off in the settings"); return false; }
            // Never keep the game from starting: after two starts in a row that did not get to the main menu, the next one is on DirectX 11. Photic removes the note.
            string tries = Path.Combine(Folder, "dx12-tries.txt"); int n = 0; if (!test && File.Exists(tries)) int.TryParse(File.ReadAllText(tries), out n);
            if (n >= 2) { log.LogWarning("DirectX 12 did not get to the main menu twice, so this start is on DirectX 11. Switch it off and on in the settings to try again."); return false; }
            string game = Path.Combine(BepInEx.Paths.GameRootPath, BepInEx.Paths.ProcessName + "_Data", "globalgamemanagers"); var changed = GraphicsApi.Change(File.ReadAllBytes(game), out string why);
            if (changed == null) { if (why == "") { log.LogInfo("the game is set to DirectX 12 already"); return true; } log.LogWarning("no DirectX 12: " + why); return false; }
            string dll = Directory.GetFiles(BepInEx.Paths.BepInExRootPath, "PhoticStart.dll", SearchOption.AllDirectories).FirstOrDefault(); if (dll == null) { log.LogWarning("no DirectX 12: PhoticStart.dll is missing"); return false; }
            string copy = Path.Combine(BepInEx.Paths.CachePath, "photic-globalgamemanagers"); Directory.CreateDirectory(BepInEx.Paths.CachePath); File.WriteAllBytes(copy, changed);
            var module = LoadLibraryExW(dll, IntPtr.Zero, 0x1100); var at = module != IntPtr.Zero ? GetProcAddress(module, "SNS_Redirect") : IntPtr.Zero; if (at == IntPtr.Zero) { log.LogWarning("could not load PhoticStart.dll: " + Marshal.GetLastWin32Error()); return false; }
            int ok = ((Redirect)Marshal.GetDelegateForFunctionPointer(at, typeof(Redirect)))("globalgamemanagers", copy); if (ok != 1) { log.LogWarning("no DirectX 12: could not follow the game's files (" + ok + ")"); return false; }
            if (!test) { Directory.CreateDirectory(Folder); File.WriteAllText(tries, (n + 1).ToString()); }
            log.LogInfo("this start is on DirectX 12"); return true;
        }

        // The player's own settings, or for tests an option on the command line.
        private static bool Wanted(string what)
        {
            var args = Environment.GetCommandLineArgs(); if (args.Contains("-photic-test")) return args.Contains("-photic-" + what);
            string on = Chosen(what); return on != null && on != "0";
        }
        // 0 = off, 1 = where there is an HDR screen (also when the player never chose), 2 = always.
        private static int Hdr()
        {
            if (Environment.GetCommandLineArgs().Contains("-photic-test")) return Wanted("hdr") ? 2 : 0;
            string on = Chosen("hdr"); return on == null ? 0 : on == "0" ? 0 : on == "2" ? 2 : 1;
        }
    }
}
