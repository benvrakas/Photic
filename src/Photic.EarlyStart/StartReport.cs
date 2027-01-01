using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using Microsoft.Win32;
using Mono.Cecil;

namespace Photic.EarlyStart
{
    /// The first lines of every start in BepInEx\LogOutput.log: the PC, and whether the files of Photic are where they belong. Written here and not in Photic.dll, because a missing Photic.dll is one of the faults to be noticed.
    internal static class StartReport
    {
        private static readonly string[] Own = { "Photic.dll", "photic.shaders", "photic.glow.txt", "PhoticNative.dll", "PhoticStart.dll", "PhoticUpscale.dll", "PhoticFrames.dll" };
        private static readonly (string File, string What)[] Extra =
        {
            ("photic.pictures", "2D effects"), ("nvngx_dlss.dll", "DLSS upscaling"), ("nvngx_dlssd.dll", "DLSS ray reconstruction"), (@"DLSS 310.2\nvngx_dlssd.dll", "DLSS ray reconstruction (network Light)"),
            ("nvngx_dlssg.dll", "DLSS frame generation"), ("amd_fidelityfx_upscaler_dx12.dll", "FSR 4"), ("amd_fidelityfx_loader_dx12.dll", "FSR 4 (loader)")
        };

        internal static void Write(ManualLogSource log)
        {
            void Try(Action a) { try { a(); } catch (Exception e) { log.LogWarning("could not be read: " + e.Message); } } // none of this may keep the game from starting
            Try(() => log.LogInfo(Windows())); Try(() => log.LogInfo(Machine())); Try(() => { foreach (string card in Cards()) log.LogInfo(card); });
            Try(() => { foreach (var (level, line) in Files(BepInEx.Paths.GameRootPath, BepInEx.Paths.BepInExRootPath)) log.Log(level, line); });
            Flush();
        }
        /// BepInEx writes its file every two seconds. After a crash the last lines would be missing.
        internal static void Flush() { foreach (var l in Logger.Listeners) if (l is DiskLogListener d) d.LogWriter?.Flush(); }

        // ---- The files ----
        /// What to say about the files in a game folder. The folders are given, so that it can be tried out on others.
        internal static List<(LogLevel Level, string Line)> Files(string game, string bepinex)
        {
            var said = new List<(LogLevel, string)>(); string plugins = Path.Combine(bepinex, "plugins");
            string Short(string path) => path.StartsWith(game, StringComparison.OrdinalIgnoreCase) ? path.Substring(game.Length).TrimStart('\\', '/') : path;
            var known = new HashSet<string>(Own.Concat(Extra.Select(e => Path.GetFileName(e.File))), StringComparer.OrdinalIgnoreCase); var there = Look(bepinex, known);
            if (Own.Any(o => !there.Any(p => Is(p, o)))) foreach (string d in Directory.GetDirectories(game)) // also where a zip may have been unpacked by mistake
            {
                string n = Path.GetFileName(d); if (d.Equals(bepinex.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) || n.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) || n == "SNAppData" || n == "MonoBleedingEdge") continue; there.AddRange(Look(d, known));
            }
            there.AddRange(Directory.GetFiles(game).Where(p => known.Contains(Path.GetFileName(p))));

            string mod = there.FirstOrDefault(p => Is(p, "Photic.dll")); if (mod != null) said.Add((LogLevel.Info, "Photic " + (VersionOf(mod) ?? "of unknown version")));
            var missing = Own.Where(o => !there.Any(p => Is(p, o))).ToList(); var astray = Own.Where(o => !missing.Contains(o) && !there.Any(p => p.Equals(Path.Combine(plugins, o), StringComparison.OrdinalIgnoreCase))).ToList();
            if (missing.Count == 0 && astray.Count == 0) said.Add((LogLevel.Info, $"Photic's files: all {Own.Length} are in {Short(plugins)}"));
            foreach (string o in missing) said.Add((LogLevel.Error, $"MISSING: {o}.{(o == "Photic.dll" ? " Without it the mod does nothing." : "")} It belongs in {Short(plugins)}. If it was there before, look whether your antivirus program has taken it away."));
            foreach (var g in astray.GroupBy(o => string.Join(" and in ", there.Where(p => Is(p, o)).Select(p => Short(Path.GetDirectoryName(p))).Select(p => p == "" ? "the game folder" : p))))
                said.Add((LogLevel.Warning, $"WRONG FOLDER: {string.Join(", ", g)} found in {g.Key}, but belongs directly in {Short(plugins)}.{(g.Contains("Photic.dll") && !there.Any(p => Is(p, "Photic.dll") && p.StartsWith(plugins + "\\", StringComparison.OrdinalIgnoreCase)) ? " The mod does nothing there." : "")}"));
            foreach (string o in Own) { var all = there.Where(p => Is(p, o)).ToList(); if (all.Count > 1) said.Add((LogLevel.Warning, $"TWICE: {string.Join(" and ", all.Select(p => $"{Short(p)} of {File.GetLastWriteTime(p):yyyy-MM-dd}"))}. Only one may be there, best the one directly in {Short(plugins)}.")); }
            foreach (string o in Own.Where(o => !missing.Contains(o))) { var f = new FileInfo(there.First(p => Is(p, o))); if (f.Length == 0) said.Add((LogLevel.Error, $"EMPTY: {Short(f.FullName)}. Unpack Photic again.")); }

            var got = Extra.Where(e => File.Exists(Path.Combine(plugins, e.File))).ToList(); var none = Extra.Except(got).ToList();
            said.Add((LogLevel.Info, $"Extra files, not needed: {(got.Count == 0 ? "none" : "there: " + string.Join("; ", got.Select(e => e.What)))}{(none.Count == 0 ? "" : " | not there: " + string.Join("; ", none.Select(e => e.What)))}"));
            foreach (var e in none) { string at = there.FirstOrDefault(p => Is(p, Path.GetFileName(e.File)) && !got.Any(g => p.EndsWith(g.File, StringComparison.OrdinalIgnoreCase))); if (at != null) said.Add((LogLevel.Warning, $"WRONG FOLDER: {Path.GetFileName(e.File)} for {e.What} is in {Short(Path.GetDirectoryName(at))}. It belongs in {Short(Path.GetDirectoryName(Path.Combine(plugins, e.File)))}.")); }
            return said;
        }
        private static bool Is(string path, string name) => Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase);
        private static List<string> Look(string folder, HashSet<string> names)
        {
            var all = new List<string>();
            try { all.AddRange(Directory.GetFiles(folder).Where(p => names.Contains(Path.GetFileName(p)))); foreach (string d in Directory.GetDirectories(folder)) all.AddRange(Look(d, names)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return all;
        }
        // The version as BepInEx reads it: from the mark on the plugin's class.
        private static string VersionOf(string dll)
        {
            try { using (var m = ModuleDefinition.ReadModule(dll)) return m.Types.SelectMany(t => t.CustomAttributes).Where(a => a.AttributeType.Name == "BepInPlugin").Select(a => a.ConstructorArguments[2].Value as string).FirstOrDefault(); }
            catch (Exception) { return null; }
        }

        // ---- The PC ----
        [StructLayout(LayoutKind.Sequential)] private struct MemoryState { public uint Size, Load; public ulong Total, Free, CommitTotal, CommitFree, A, B, C; }
        [DllImport("kernel32")] private static extern bool GlobalMemoryStatusEx(ref MemoryState m);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        private static string Text(RegistryKey k, string name) => k?.GetValue(name)?.ToString().Trim() ?? "";
        private static string Windows()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                int.TryParse(Text(k, "CurrentBuildNumber"), out int build); bool wine = GetProcAddress(GetModuleHandleW("ntdll.dll"), "wine_get_version") != IntPtr.Zero;
                return $"Windows {(build >= 22000 ? "11" : build >= 10240 ? "10" : "older than 10")} {Text(k, "DisplayVersion")}, build {build}.{Text(k, "UBR")}{(wine ? ", played by Wine or Proton" : "")}";
            }
        }
        private static string Machine()
        {
            var m = new MemoryState { Size = 64 }; GlobalMemoryStatusEx(ref m); string G(ulong b) => (b / 1073741824.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB"; string cpu; using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) cpu = Text(k, "ProcessorNameString");
            return $"Processor {cpu}; memory {G(m.Total)}, {G(m.Free)} of it free, {G(m.CommitFree)} left together with the page file";
        }
        // What Windows knows, because the game has not chosen a card yet. Photic.dll says later which one is in use.
        private static IEnumerable<string> Cards()
        {
            using (var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                for (int i = 0; all != null && i < 10; i++)
                    using (var k = all.OpenSubKey(i.ToString("0000")))
                    {
                        string name = Text(k, "DriverDesc"), driver = Text(k, "DriverVersion"); if (name == "" || driver == "") continue;
                        string digits = driver.Replace(".", ""), short_ = name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 && digits.Length > 5 ? digits.Substring(digits.Length - 5).Insert(3, ".") + " = " : Text(k, "RadeonSoftwareVersion") is string amd && amd != "" ? "Adrenalin " + amd + " = " : "";
                        ulong size = 0; try { object v = k.GetValue("HardwareInformation.qwMemorySize"); size = v is byte[] b && b.Length >= 8 ? BitConverter.ToUInt64(b, 0) : v == null ? 0 : Convert.ToUInt64(v); } catch (Exception) { }
                        yield return $"Graphics card in Windows: {name}{(size > 0 ? $", {size / 1073741824.0:0.#} GB" : "")}, driver {short_}{driver} of {Text(k, "DriverDate")}";
                    }
        }

        // ---- Did the last start end as it should? ----
        /// A note in the settings folder that is there as long as the game runs, with what it is doing. Photic.dll keeps it up to date and takes it away when the game is closed (Running.cs). If one is still there now, the game crashed or was cut off.
        internal static void Mark(string folder, ManualLogSource log)
        {
            try
            {
                if (Look(BepInEx.Paths.PluginPath, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Photic.dll" }).Count == 0) return; // nobody would take the note away again
                string now = Path.Combine(folder, "running.txt"), last = Path.Combine(folder, "ended-early.txt"); Directory.CreateDirectory(folder);
                if (File.Exists(now)) { File.Copy(now, last, true); log.LogWarning("The last time the game crashed or was cut off while " + File.ReadAllText(now).Trim() + ". The lines of that time are in Player-prev.log."); }
                File.WriteAllText(now, "starting");
            }
            catch (Exception e) { log.LogWarning(e.Message); }
        }
    }
}
